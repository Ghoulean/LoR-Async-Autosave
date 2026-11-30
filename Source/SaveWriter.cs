using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Formatters.Binary;
using System.Threading;
using AsyncAutosave.Model;
using GameSave;
using Microsoft.Win32.SafeHandles;
using Debug = UnityEngine.Debug;

namespace AsyncAutosave
{
    internal static class SaveWriter
    {
        public const string LogPrefix = "[AsyncAutosave] ";

        private const string TempSuffix = ".asyncsave.tmp";
        private const int BufferSize = 1 << 16;

        private const uint MOVEFILE_REPLACE_EXISTING = 0x1;
        private const uint MOVEFILE_WRITE_THROUGH = 0x8;

        private static readonly object NewJobQueueLock = new object();
        private static WriterJobTracker _state = WriterJobTracker.Empty; // guarded by NewJobQueueLock
        private static Thread _worker; // guarded by NewJobQueueLock

        private static readonly object CompletedJobQueueLock = new object();
        private static IReadOnlyList<Action> _mainQueue = Array.Empty<Action>(); // guarded by CompletedJobQueueLock

        private static MainThreadPump _pump; // main thread only

        private sealed class MainThreadPump : UnityEngine.MonoBehaviour
        {
            private void Update()
            {
                DrainMainThreadQueue();
            }
        }

        public static bool IsBusy
        {
            get
            {
                lock (NewJobQueueLock)
                {
                    return _state.IsBusy;
                }
            }
        }

        public static void Enqueue(int slot, object snapshot, Action<bool> callback, double snapshotMs)
        {
            // Unity APIs (Application.persistentDataPath) are main-thread only
            string finalPath = SaveManager.GetSaveFileFullPath(slot);
            EnsurePump();
            SaveJob job = SaveJob.Create(slot, finalPath, TempPathFor(finalPath), snapshot, snapshotMs, callback);
            SaveStatusOverlay.OnSaveStarted();

            lock (NewJobQueueLock)
            {
                _state = WriterJobTracker.Enqueue(_state, job);
                _worker = _worker ?? StartWorker();
                Monitor.PulseAll(NewJobQueueLock);
            }
        }

        public static void WaitForIdle(TimeSpan timeout)
        {
            var sw = Stopwatch.StartNew();
            IdleWait outcome = AwaitIdle(timeout, sw);
            if (outcome == IdleWait.TimedOut)
            {
                Debug.LogError(LogPrefix + "Timed out after " + timeout.TotalSeconds +
                               "s waiting for a background save to finish.");
            }
            if (outcome != IdleWait.AlreadyIdle)
            {
                Debug.Log(LogPrefix + "Waited " + sw.Elapsed.TotalMilliseconds.ToString("F0") +
                          " ms for pending saves before continuing.");
            }
            DrainMainThreadQueue();
        }

        public static void ReportSnapshotFailure(Exception e)
        {
            Debug.LogError(LogPrefix + "Game save failed! Could not snapshot save data.");
            Debug.LogException(e);
            SaveStatusOverlay.OnSaveFinished(false, IsBusy);
        }

        public static void CleanupStaleTempFiles()
        {
            DeleteStaleTempFiles(SaveManager.savePath)
                .Inspect(deletions =>
                {
                    foreach ((string path, Result<Unit> outcome) in deletions)
                    {
                        outcome
                            .Inspect(_ => Debug.Log(LogPrefix + "Removed leftover temp file from an interrupted save: " +
                                                    path))
                            .InspectErr(e => Debug.LogWarning(LogPrefix + "Could not remove leftover temp file " + path +
                                                              ": " + e.Message));
                    }
                })
                .InspectErr(e => Debug.LogWarning(LogPrefix + "Could not scan for leftover temp files: " + e.Message));
        }

        private static string TempPathFor(string finalPath)
        {
            return finalPath + TempSuffix;
        }

        private static Result<Unit> WriteAtomically(SaveJob job)
        {
            return Result.Try(() => SerializeDurably(job.TempPath, job.Snapshot))
                .AndThen(_ => Result.Try(() => ReadBack(job.TempPath)))
                .AndThen(readBack => Result.Ensure(readBack != null,
                    () => new InvalidDataException("Save verification read back null.")))
                .AndThen(_ => Result.Try(() => AtomicReplace(job.TempPath, job.FinalPath)));
        }

        private static Result<Unit> DeleteIfExists(string path)
        {
            return Result.Try(() =>
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            });
        }

        private static Result<IReadOnlyList<(string Path, Result<Unit> Outcome)>> DeleteStaleTempFiles(string saveDir)
        {
            return Result.Try(() => Directory.GetFiles(saveDir, "*" + TempSuffix))
                .Map(paths => (IReadOnlyList<(string, Result<Unit>)>)paths
                    .Select(path => (path, Result.Try(() => File.Delete(path))))
                    .ToArray());
        }

        private static void SerializeDurably(string path, object snapshot)
        {
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize))
            {
                new BinaryFormatter().Serialize(fs, snapshot);
                fs.Flush();
                FlushToDisk(fs);
            }
        }

        private static object ReadBack(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize))
            {
                return new BinaryFormatter().Deserialize(fs);
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string existingFileName, string newFileName, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushFileBuffers(SafeFileHandle handle);

        private static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        private static void FlushToDisk(FileStream fs)
        {
            if (!IsWindows)
            {
                fs.Flush(true);
            }
            else if (!FlushFileBuffers(fs.SafeFileHandle))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "FlushFileBuffers failed for " + fs.Name);
            }
        }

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

        private static void DrainMainThreadQueue()
        {
            IReadOnlyList<Action> batch = TakeMainThreadBatch();
            if (batch.Count == 0)
            {
                return;
            }

            foreach (Action action in batch)
            {
                Result.Try(action).InspectErr(
                    e => Debug.LogError(LogPrefix + "Save completion callback threw: " + e));
            }
            // Completions may have posted more work; keep going until the queue is empty.
            DrainMainThreadQueue();
        }

        private static void EnsurePump()
        {
            if (_pump != null)
            {
                return;
            }

            var go = new UnityEngine.GameObject("AsyncAutosaveMainThreadPump");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = UnityEngine.HideFlags.HideAndDontSave;
            _pump = go.AddComponent<MainThreadPump>();
        }

        private static Thread StartWorker()
        {
            var worker = new Thread(WorkerLoop) { IsBackground = true, Name = "AsyncAutosave writer" };
            worker.Start();
            return worker;
        }

        private static IdleWait AwaitIdle(TimeSpan timeout, Stopwatch sw)
        {
            lock (NewJobQueueLock)
            {
                IdleWait outcome = IdleWait.AlreadyIdle;
                while (_state.IsBusy)
                {
                    TimeSpan left = timeout - sw.Elapsed;
                    if (left <= TimeSpan.Zero)
                    {
                        return IdleWait.TimedOut;
                    }
                    outcome = IdleWait.BecameIdle;
                    Monitor.Wait(NewJobQueueLock, left);
                }
                return outcome;
            }
        }

        private static void WorkerLoop()
        {
            while (true)
            {
                // No local holds the job between iterations, so its snapshot can be collected while the worker waits.
                ProcessJob(TakeNextJob());
            }
        }

        private static SaveJob TakeNextJob()
        {
            lock (NewJobQueueLock)
            {
                while (!_state.HasPendingJobs)
                {
                    Monitor.Wait(NewJobQueueLock);
                }

                (WriterJobTracker next, SaveJob job) = WriterJobTracker.TakeNext(_state);
                _state = next;
                return job;
            }
        }

        private static void ProcessJob(SaveJob job)
        {
            var sw = Stopwatch.StartNew();
            bool success = WriteAtomically(job)
                .Inspect(_ => Debug.Log(LogPrefix + "Saved slot " + job.Slot + " (snapshot " +
                                        job.SnapshotMs.ToString("F0") + " ms on main thread, write " +
                                        sw.Elapsed.TotalMilliseconds.ToString("F0") + " ms in background)."))
                .InspectErr(e =>
                {
                    Debug.LogError(LogPrefix + "--game save failed-- Slot " + job.Slot +
                                   " was not written; the previous save file is intact.");
                    Debug.LogException(e);
                    DeleteIfExists(job.TempPath).InspectErr(
                        de => Debug.LogWarning(LogPrefix + "Could not delete temp file " + job.TempPath + ": " +
                                               de.Message));
                })
                .IsOk;
            FinishJob(job.Callbacks, success);
        }

        private static void FinishJob(IReadOnlyList<Action<bool>> callbacks, bool success)
        {
            lock (NewJobQueueLock)
            {
                // Post before marking idle, so WaitForIdle's drain is guaranteed to see this completion.
                PostToMainThread(() => CompleteOnMainThread(callbacks, success));
                _state = WriterJobTracker.Finish(_state);
                Monitor.PulseAll(NewJobQueueLock);
            }
        }

        private static void CompleteOnMainThread(IReadOnlyList<Action<bool>> callbacks, bool success)
        {
            foreach (Action<bool> callback in callbacks)
            {
                Result.Try(() => callback(success)).InspectErr(
                    e => Debug.LogError(LogPrefix + "Save callback threw: " + e));
            }
            SaveStatusOverlay.OnSaveFinished(success, IsBusy);
        }

        private static void PostToMainThread(Action action)
        {
            lock (CompletedJobQueueLock)
            {
                _mainQueue = _mainQueue.Concat(new[] { action }).ToArray();
            }
        }

        private static IReadOnlyList<Action> TakeMainThreadBatch()
        {
            lock (CompletedJobQueueLock)
            {
                IReadOnlyList<Action> batch = _mainQueue;
                _mainQueue = Array.Empty<Action>();
                return batch;
            }
        }
    }
}
