using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ElectricTrainsLan.Game
{
    /// <summary>
    /// Harmony patches for LAN multiplayer quality-of-life.
    /// </summary>
    [HarmonyPatch]
    internal static class LanPatches
    {
        private static readonly FieldInfo PauseField =
            AccessTools.Field(typeof(controls), "pause");
        private static readonly FieldInfo DummyCurMultField =
            AccessTools.Field(typeof(DummyTrain), "curMult");
        private static readonly FieldInfo DummyDeltaTimeField =
            AccessTools.Field(typeof(DummyTrain), "deltaTime");

        /// <summary>
        /// Keeps the simulation running when opening the map (B) during a LAN session.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "minimap")]
        private static void MinimapPostfix(controls __instance)
        {
            KeepUnpausedIfConnected(__instance, __instance != null && __instance.minimap_enabled);
        }

        /// <summary>
        /// Keeps the simulation running when opening the train spawner (M) during a LAN session.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "AddTrainPanel")]
        private static void AddTrainPanelPostfix(controls __instance)
        {
            KeepUnpausedIfConnected(__instance, __instance != null && __instance.AddTrainPanelActiveSelf());
        }

        /// <summary>
        /// Keeps the simulation running when pressing Pause (P) during a LAN session.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "Pause")]
        private static void PausePostfix(controls __instance)
        {
            if (__instance == null) return;
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected) return;

            bool paused = PauseField != null && (bool)PauseField.GetValue(__instance);
            if (!paused) return;

            Time.timeScale = 1f;
            AudioListener.pause = false;
        }

        /// <summary>
        /// Disables local DummyTrain autonomous physics/hiding on clients so Host remains authoritative.
        /// Keeps active Host AI trains updating at full physics rate so Clients receive smooth motion.
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPatch(typeof(DummyTrain), "FixedUpdate")]
        private static bool DummyFixedUpdatePrefix()
        {
            LanManager manager = LanManager.Instance;
            return manager == null || manager.Mode != LanManager.LanMode.Client;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(DummyTrain), "FixedUpdate")]
        private static void DummyFixedUpdatePostfix(DummyTrain __instance)
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || manager.Mode != LanManager.LanMode.Host) return;
            if (__instance == null || !__instance.enabled || __instance.train_hidden) return;
            if (DummyCurMultField != null) DummyCurMultField.SetValue(__instance, 1);
            if (DummyDeltaTimeField != null) DummyDeltaTimeField.SetValue(__instance, Time.fixedDeltaTime);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DummyTrain), "Hide_Train")]
        private static bool DummyHideTrainPrefix()
        {
            LanManager manager = LanManager.Instance;
            return manager == null || manager.Mode != LanManager.LanMode.Client;
        }

        private static void KeepUnpausedIfConnected(controls instance, bool panelOpen)
        {
            if (instance == null || !panelOpen) return;
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected) return;

            bool paused = PauseField != null && (bool)PauseField.GetValue(instance);
            if (paused) return;

            Time.timeScale = 1f;
            AudioListener.pause = false;
        }
    }
}
