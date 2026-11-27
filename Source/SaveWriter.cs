using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Formatters.Binary;
using System.Threading;
using GameSave;
using Microsoft.Win32.SafeHandles;
using Debug = UnityEngine.Debug;

namespace AsyncAutosave
{
    /// <summary>
    /// Background writer for save slots.
    ///
    /// Crash safety: the live save file is never opened for writing. Each save is written to a sibling temp
    /// file, flushed to the physical disk, read back (vanilla performs the same check), and only
    /// then swapped over the live file with a single atomic rename (MoveFileEx with MOVEFILE_REPLACE_EXISTING |
    /// MOVEFILE_WRITE_THROUGH). Whenever the process dies, the slot file therefore holds either the complete
    /// previous save or the complete new one. A leftover temp file is harmless and is deleted on the next launch.
    ///
    /// Ordering: one worker thread, and for each slot only the newest queued snapshot is kept. If the game
    /// requests several saves while one is being written, the stale ones are skipped (their callbacks complete
    /// with the newest one's result, since it contains everything they would have written).
    /// </summary>
    internal static class SaveWriter
    {
        public const string LogPrefix = "[AsyncAutosave] ";
        private const string TempSuffix = ".asyncsave.tmp";

        private sealed class Job
        {
            public int Slot;
            public string FinalPath;
            public string TempPath;
            public object Snapshot;
            public double SnapshotMs;
            public readonly List<Action<bool>> Callbacks = new List<Action<bool>>();
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<int, Job> Pending = new Dictionary<int, Job>();
        private static readonly List<int> PendingOrder = new List<int>();
        private static int _writing;
        private static Thread _worker;

        private static readonly object MainQueueGate = new object();
        private static readonly Queue<Action> MainQueue = new Queue<Action>();

        /// <summary>True while any save is queued or being written.</summary>
        public static bool Busy
        {
            get
            {
                lock (Gate)
                {
                    return PendingOrder.Count > 0 || _writing > 0;
                }
            }
        }

        public static void Enqueue(int slot, object snapshot, Action<bool> callback, double snapshotMs)
        {
            // Unity APIs (Application.persistentDataPath) are main-thread only, so must resolve paths here
            string finalPath = SaveManager.GetSaveFileFullPath(slot);
            SaveStatusOverlay.EnsureCreated();
            SaveStatusOverlay.OnSaveStarted();

            lock (Gate)
            {
                if (Pending.TryGetValue(slot, out Job existing))
                {
                    // Superseded before the worker picked it up: keep the newer snapshot, keep every callback.
                    existing.Snapshot = snapshot;
                    existing.SnapshotMs = snapshotMs;
                    if (callback != null)
                    {
                        existing.Callbacks.Add(callback);
                    }
                }
                else
                {
                    var job = new Job
                    {
                        Slot = slot,
                        FinalPath = finalPath,
                        TempPath = finalPath + TempSuffix,
                        Snapshot = snapshot,
                        SnapshotMs = snapshotMs,
                    };
                    if (callback != null)
                    {
                        job.Callbacks.Add(callback);
                    }

                    Pending[slot] = job;
                    PendingOrder.Add(slot);
                }

                if (_worker == null)
                {
                    _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "AsyncAutosave writer" };
                    _worker.Start();
                }
                Monitor.PulseAll(Gate);
            }
        }

        public static void WaitForIdle(TimeSpan timeout)
        {
            bool waited = false;
            var sw = Stopwatch.StartNew();
            lock (Gate)
            {
                while (PendingOrder.Count > 0 || _writing > 0)
                {
                    waited = true;
                    TimeSpan left = timeout - sw.Elapsed;
                    if (left <= TimeSpan.Zero)
                    {
                        Debug.LogError(LogPrefix + "Timed out after " + timeout.TotalSeconds +
                                       "s waiting for a background save to finish.");
                        break;
                    }
                    Monitor.Wait(Gate, left);
                }
            }
            if (waited)
            {
                Debug.Log(LogPrefix + "Waited " + sw.Elapsed.TotalMilliseconds.ToString("F0") +
                          " ms for pending saves before continuing.");
            }
            DrainMainThreadQueue();
        }

        public static void DrainMainThreadQueue()
        {
            while (true)
            {
                Action action;
                lock (MainQueueGate)
                {
                    if (MainQueue.Count == 0)
                    {
                        return;
                    }

                    action = MainQueue.Dequeue();
                }
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    Debug.LogError(LogPrefix + "Save completion callback threw: " + e);
                }
            }
        }

        public static void ReportSnapshotFailure(Exception e)
        {
            Debug.LogError(LogPrefix + "--game save failed-- Could not snapshot save data; the previous save is untouched.");
            Debug.LogException(e);
            SaveStatusOverlay.EnsureCreated();
            SaveStatusOverlay.OnSaveFinished(false, Busy);
        }

        public static void CleanupStaleTempFiles()
        {
            try
            {
                foreach (string path in Directory.GetFiles(SaveManager.savePath, "*" + TempSuffix))
                {
                    try
                    {
                        File.Delete(path);
                        Debug.Log(LogPrefix + "Removed leftover temp file from an interrupted save: " + path);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(LogPrefix + "Could not remove leftover temp file " + path + ": " + e.Message);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogPrefix + "Could not scan for leftover temp files: " + e.Message);
            }
        }

        private static void WorkerLoop()
        {
            while (true)
            {
                Job job;
                lock (Gate)
                {
                    while (PendingOrder.Count == 0)
                    {
                        Monitor.Wait(Gate);
                    }

                    int slot = PendingOrder[0];
                    PendingOrder.RemoveAt(0);
                    job = Pending[slot];
                    Pending.Remove(slot);
                    _writing++;
                }

                bool success = false;
                try
                {
                    var sw = Stopwatch.StartNew();
                    WriteAtomically(job);
                    success = true;
                    Debug.Log(LogPrefix + "Saved slot " + job.Slot + " (snapshot " + job.SnapshotMs.ToString("F0") +
                              " ms on main thread, write " + sw.Elapsed.TotalMilliseconds.ToString("F0") +
                              " ms in background).");
                }
                catch (Exception e)
                {
                    Debug.LogError(LogPrefix + "--game save failed-- Slot " + job.Slot +
                                   " was not written; the previous save file is intact.");
                    Debug.LogException(e);
                    TryDelete(job.TempPath);
                }

                job.Snapshot = null;
                List<Action<bool>> callbacks = job.Callbacks;

                lock (Gate)
                {
                    PostToMainThread(() =>
                    {
                        foreach (Action<bool> cb in callbacks)
                        {
                            try { cb(success); }
                            catch (Exception e) { Debug.LogError(LogPrefix + "Save callback threw: " + e); }
                        }
                        SaveStatusOverlay.OnSaveFinished(success, Busy);
                    });
                    _writing--;
                    Monitor.PulseAll(Gate);
                }
            }
        }

        private static void WriteAtomically(Job job)
        {
            // 1. Serialize to the temp file and force it onto the physical disk.
            using (var fs = new FileStream(job.TempPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                new BinaryFormatter().Serialize(fs, job.Snapshot);
                fs.Flush();
                FlushToDisk(fs);
            }

            // 2. Verify correctness by reading back
            using (var fs = new FileStream(job.TempPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            {
                if (new BinaryFormatter().Deserialize(fs) == null)
                {
                    throw new InvalidDataException("Save verification read back null.");
                }
            }

            // 3. Atomically swap it over the live save.
            AtomicReplace(job.TempPath, job.FinalPath);
        }

        private static void PostToMainThread(Action action)
        {
            lock (MainQueueGate)
            {
                MainQueue.Enqueue(action);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogPrefix + "Could not delete temp file " + path + ": " + e.Message);
            }
        }

        private const uint MOVEFILE_REPLACE_EXISTING = 0x1;
        private const uint MOVEFILE_WRITE_THROUGH = 0x8;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string existingFileName, string newFileName, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushFileBuffers(SafeFileHandle handle);

        private static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        private static void FlushToDisk(FileStream fs)
        {
            if (IsWindows)
            {
                if (!FlushFileBuffers(fs.SafeFileHandle))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "FlushFileBuffers failed for " + fs.Name);
                }
            }
            else
            {
                fs.Flush(true);
            }
        }

        /// <summary>
        /// Replaces <paramref name="dest"/> with <paramref name="source"/> in one rename. Compatible
        /// with both Windows and Linux -- On NTFS filesystems and under Proton/Wine, this maps to rename(2)
        /// </summary>
        private static void AtomicReplace(string source, string dest)
        {
            if (IsWindows)
            {
                if (!MoveFileEx(source, dest, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(),
                        "MoveFileEx failed replacing " + dest + " with " + source);
                }
            }
            else if (File.Exists(dest))
            {
                File.Replace(source, dest, null);
            }
            else
            {
                File.Move(source, dest);
            }
        }
    }
}
