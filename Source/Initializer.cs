using System;
using HarmonyLib;
using UnityEngine;

namespace AsyncAutosave
{
    public class Initializer : ModInitializer
    {
        public const string HarmonyId = "ghoulean.asyncautosave";

        private static readonly TimeSpan QuitGameWaitTimeout = TimeSpan.FromSeconds(30);

        public override void OnInitializeMod()
        {
            Result.Try(Initialize)
                .Inspect(_ => Debug.Log(SaveWriter.LogPrefix + "Loaded. Autosaves are written on a background thread."))
                .InspectErr(e => Debug.LogError(SaveWriter.LogPrefix + "Failed to initialize; saves stay synchronous (vanilla). " + e));
        }

        private static void Initialize()
        {
            SaveWriter.CleanupStaleTempFiles();
            new Harmony(HarmonyId).PatchAll(typeof(Initializer).Assembly);
            SaveStatusOverlay.EnsureCreated();
            Application.quitting += OnQuitting;
        }

        private static void OnQuitting()
        {
            SaveWriter.WaitForIdle(QuitGameWaitTimeout);
        }
    }
}
