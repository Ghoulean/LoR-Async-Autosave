using System;
using HarmonyLib;
using UnityEngine;

namespace AsyncAutosave
{
    public class Initializer : ModInitializer
    {
        public const string HarmonyId = "ghoulean.asyncautosave";

        public override void OnInitializeMod()
        {
            try
            {
                SaveWriter.CleanupStaleTempFiles();
                new Harmony(HarmonyId).PatchAll(typeof(Initializer).Assembly);
                SaveStatusOverlay.EnsureCreated();
                Application.quitting += OnQuitting;
                Debug.Log(SaveWriter.LogPrefix + "Loaded. Autosaves are written on a background thread.");
            }
            catch (Exception e)
            {
                Debug.LogError(SaveWriter.LogPrefix + "Failed to initialize; saves stay synchronous (vanilla). " + e);
            }
        }

        // Any in-progress autosaves get 30 seconds before it's aborted
        private static void OnQuitting()
        {
            SaveWriter.WaitForIdle(TimeSpan.FromSeconds(30));
        }
    }
}
