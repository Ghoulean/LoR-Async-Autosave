using System;
using System.Diagnostics;
using GameSave;
using HarmonyLib;

namespace AsyncAutosave
{
    [HarmonyPatch]
    internal static class SavePlayDataPatches
    {
        [HarmonyPatch(typeof(PlatformCore_steam), nameof(PlatformCore_steam.SavePlayData))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        private static bool Steam_SavePlayData(int slot, SaveData savedata, Action<bool> callback, bool __runOriginal)
        {
            if (__runOriginal)
            {
                SnapshotAndEnqueue(slot, savedata, callback);
            }
            return false;
        }

        [HarmonyPatch(typeof(PlatformCore_default), nameof(PlatformCore_default.SavePlayData))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        private static bool Default_SavePlayData(int slot, SaveData savedata, Action<bool> callback, bool __runOriginal)
        {
            if (__runOriginal)
            {
                SnapshotAndEnqueue(slot, savedata, callback);
            }
            return false;
        }

        private static void SnapshotAndEnqueue(int slot, SaveData savedata, Action<bool> callback)
        {
            var sw = Stopwatch.StartNew();
            Result.Try(() => savedata.GetSerializedData())
                .Inspect(snapshot => SaveWriter.Enqueue(slot, snapshot, callback, sw.Elapsed.TotalMilliseconds))
                .InspectErr(e =>
                {
                    // Same contract as vanilla: report failure, do not touch the existing file.
                    SaveWriter.ReportSnapshotFailure(e);
                    callback?.Invoke(false);
                });
        }
    }

    [HarmonyPatch]
    internal static class LoadPlayDataPatches
    {
        private static readonly TimeSpan LoadWaitTimeout = TimeSpan.FromMinutes(2);

        [HarmonyPatch(typeof(PlatformCore_steam), nameof(PlatformCore_steam.LoadPlayData))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static void Steam_LoadPlayData()
        {
            SaveWriter.WaitForIdle(LoadWaitTimeout);
        }

        [HarmonyPatch(typeof(PlatformCore_default), nameof(PlatformCore_default.LoadPlayData))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static void Default_LoadPlayData()
        {
            SaveWriter.WaitForIdle(LoadWaitTimeout);
        }
    }
}
