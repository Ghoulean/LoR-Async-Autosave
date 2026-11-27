using System;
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
        private static bool Steam_SavePlayData(int slot, SaveData savedata, Action<bool> callback)
        {
            return Enqueue(slot, savedata, callback);
        }

        [HarmonyPatch(typeof(PlatformCore_default), nameof(PlatformCore_default.SavePlayData))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        private static bool Default_SavePlayData(int slot, SaveData savedata, Action<bool> callback)
        {
            return Enqueue(slot, savedata, callback);
        }

        private static bool Enqueue(int slot, SaveData savedata, Action<bool> callback)
        {
            object snapshot;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                snapshot = savedata.GetSerializedData();
            }
            catch (Exception e)
            {
                // Same contract as vanilla: report failure, do not touch the existing file.
                SaveWriter.ReportSnapshotFailure(e);
                callback?.Invoke(false);
                return false;
            }

            SaveWriter.Enqueue(slot, snapshot, callback, sw.Elapsed.TotalMilliseconds);
            return false;
        }
    }

    [HarmonyPatch]
    internal static class LoadPlayDataPatches
    {
        [HarmonyPatch(typeof(PlatformCore_steam), nameof(PlatformCore_steam.LoadPlayData))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static void Steam_LoadPlayData()
        {
            SaveWriter.WaitForIdle(TimeSpan.FromMinutes(2));
        }

        [HarmonyPatch(typeof(PlatformCore_default), nameof(PlatformCore_default.LoadPlayData))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static void Default_LoadPlayData()
        {
            SaveWriter.WaitForIdle(TimeSpan.FromMinutes(2));
        }
    }
}
