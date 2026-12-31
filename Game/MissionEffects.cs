using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Dispatch = ElectricTrainsLan.LanManager.Dispatch;

namespace ElectricTrainsLan.Game
{
    [HarmonyPatch]
    internal static class MissionEffects
    {
        [HarmonyPostfix, HarmonyPatch(typeof(DummyTrain), "station_check_simple")]
        private static void SkipSimple(DummyTrain __instance, int ___station_num_cur, ref bool __result) =>
            SkipPassenger(__instance, ___station_num_cur, ref __result);

        [HarmonyPostfix, HarmonyPatch(typeof(DummyTrain), "station_check_all_passenger_stations")]
        private static void SkipPassenger(DummyTrain __instance, int ___station_num_cur, ref bool __result)
        {
            if (__result && __instance.station_type_to_use <= 2 &&
                LanManager.Instance?.Jobs.SkipStop(___station_num_cur) == true) __result = false;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(DummyTrain), "station_check_passenger_stations_by_list")]
        private static void SkipRoute(DummyTrain __instance, int ___station_num_cur, ref bool __result) =>
            SkipPassenger(__instance, ___station_num_cur, ref __result);

        private static bool Locked(MainTrain train) => train != null &&
            LanManager.Instance?.Jobs.Effect(train) == Dispatch.Lock;

        [HarmonyPrefix, HarmonyPatch(typeof(MainTrain), "open_door")]
        private static bool Door(MainTrain __instance) => !__instance.doors_status || !Locked(__instance);

        [HarmonyPostfix, HarmonyPatch(typeof(controls), "Passenger_Load_Progress")]
        private static void Boarding(controls __instance, ref IEnumerator __result)
        {
            if (LanManager.Instance?.IsConnected == true) __result = HoldProgress(__instance.train, __result);
        }

        private static IEnumerator HoldProgress(MainTrain train, IEnumerator original)
        {
            try
            {
                while (train != null)
                {
                    if (Locked(train)) { yield return null; continue; }
                    if (!original.MoveNext()) yield break;
                    yield return original.Current;
                }
            }
            finally { (original as System.IDisposable)?.Dispose(); }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(MainTrain), "Force_Calculate_Electric")]
        private static void Electric(MainTrain __instance, ref float ___R_force)
        {
            var jobs = LanManager.Instance?.Jobs;
            if (jobs == null || jobs.Current == Dispatch.Event.None) return;
            if (jobs.NoPower(__instance.pos))
            {
                __instance.power_mult = 0;
                // Inactive engines coupled to a diesel must not brake the rescue locomotive.
                ___R_force = __instance.isActiveAndEnabled ? -Mathf.Min(Mathf.Abs(__instance.brake_force),
                    Mathf.Max(0, __instance.speed * __instance.mass)) : 0f;
                return;
            }
            Limit(__instance, jobs, ref ___R_force);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(MainTrain), "Force_Calculate_Diesel")]
        private static void Diesel(MainTrain __instance, ref float ___R_force)
        {
            var jobs = LanManager.Instance?.Jobs;
            if (jobs != null && jobs.Current != Dispatch.Event.None) Limit(__instance, jobs, ref ___R_force);
        }

        private static void Limit(MainTrain t, Dispatch jobs, ref float force)
        {
            byte effect = jobs.Effect(t);
            if ((effect & (Dispatch.Lock | Dispatch.Hold)) != 0)
                force = -Mathf.Min(Mathf.Abs(t.brake_force), Mathf.Max(0, t.speed * t.mass));
            else if ((effect & Dispatch.Weak) != 0 && force > 0) force *= .5f;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(DummyTrain), "Force_Calculate_Electric")]
        private static bool AiTraction(DummyTrain __instance)
        {
            if (LanManager.Instance?.Jobs.NoPower(__instance.pos) != true) return true;
            __instance.power_mult = 0;
            __instance.Force_Calculate_No_Engines();
            return false;
        }
    }

    // Only artificial illumination is cut. Preserve the sun, sky, HUD and clock.
    internal sealed class MissionLighting
    {
        private static readonly System.Reflection.MethodInfo RefreshLights =
            AccessTools.Method(typeof(controls), "SetMaterialsByTimeOfDay");
        private static readonly System.Reflection.FieldInfo Clock = AccessTools.Field(typeof(controls), "timeOfDay");
        private controls sceneController;
        private readonly Dictionary<Light, float> lamps = new Dictionary<Light, float>();
        private readonly Dictionary<Material, Color> colors = new Dictionary<Material, Color>();
        private readonly Dictionary<Material, float> opacity = new Dictionary<Material, float>();
        private float scanAt;
        private Sediment weather;
        private bool wasEnabled;
        private float oldOpacity;
        private bool dark;

        internal void Apply(controls ctrl, bool blackout, bool storm, Dispatch jobs)
        {
            if (ctrl == null || (!blackout && !storm)) { Restore(); return; }
            if (dark && !blackout) Restore();
            if (storm && weather == null)
            {
                weather = ctrl.GetComponent<Sediment>();
                if (weather == null && jobs.Current == Dispatch.Event.Blizzard)
                {
                    weather = ctrl.gameObject.AddComponent<Sediment>();
                    weather.isWinter = true;
                }
                if (weather != null)
                {
                    wasEnabled = weather.sedimentEnabled;
                    oldOpacity = weather.opacityMult;
                }
            }
            if (storm && weather != null)
            {
                weather.opacityMult = jobs.Current == Dispatch.Event.Blizzard ? 3f : 1f;
                if (!weather.sedimentEnabled) weather.enableSediment();
            }
            if (!blackout) return;
            dark = true;
            sceneController = ctrl;
            if (Time.realtimeSinceStartup >= scanAt)
            {
                scanAt = Time.realtimeSinceStartup + 1;
                foreach (var light in Object.FindObjectsOfType<Light>())
                    if (light.type != LightType.Directional && !lamps.ContainsKey(light))
                        lamps.Add(light, light.intensity);
            }
            foreach (var pair in lamps)
                if (pair.Key != null) pair.Key.intensity = jobs.NightFlicker || jobs.NoPower(pair.Key.transform.position) ? 0 : pair.Value;
            if (ctrl.MaterialChangedByTimeofDay == null) return;
            foreach (var entry in ctrl.MaterialChangedByTimeofDay)
            {
                var m = entry?.material;
                if (m == null) continue;
                if (entry.paramToChangeType == 0 && m.HasProperty("_Opacity"))
                {
                    if (!opacity.ContainsKey(m)) opacity.Add(m, m.GetFloat("_Opacity"));
                    m.SetFloat("_Opacity", 0);
                }
                else if (entry.paramToChangeType != 0 && m.HasProperty("_Emission"))
                {
                    if (!colors.ContainsKey(m)) colors.Add(m, m.GetColor("_Emission"));
                    m.SetColor("_Emission", Color.black);
                }
            }
        }

        internal void Restore()
        {
            if (weather != null)
            {
                weather.opacityMult = oldOpacity;
                if (!wasEnabled && weather.sedimentEnabled) weather.disableSediment();
                weather = null;
            }
            if (!dark) return;
            foreach (var pair in lamps) if (pair.Key != null) pair.Key.intensity = pair.Value;
            foreach (var pair in colors) if (pair.Key != null) pair.Key.SetColor("_Emission", pair.Value);
            foreach (var pair in opacity) if (pair.Key != null) pair.Key.SetFloat("_Opacity", pair.Value);
            lamps.Clear();
            colors.Clear();
            opacity.Clear();
            scanAt = 0;
            dark = false;
            // Day may have turned into night (or vice versa) during repairs.
            if (sceneController != null && sceneController == controls.CTRL && sceneController.isActiveAndEnabled &&
                Clock?.GetValue(sceneController) is float time && time >= 0 && time < 4)
            {
                try { RefreshLights?.Invoke(sceneController, new object[] { time, true }); }
                catch (System.Reflection.TargetInvocationException e) { LanManager.LogAction?.Invoke(e.GetBaseException().Message); }
            }
            sceneController = null;
        }
    }
}

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        internal sealed partial class Dispatch
        {
            internal readonly Game.MissionLighting lighting = new Game.MissionLighting();
        }

        private void LateUpdate()
        {
            if (IsLevelReady) Jobs.PrepareSnow();
            Jobs.lighting.Apply(controls.CTRL, Jobs.Dark || Jobs.NightFlicker, IsLevelReady && !Jobs.Preparing &&
                (Jobs.Current == Dispatch.Event.Snow || Jobs.Current == Dispatch.Event.Blizzard ||
                 Jobs.Current == Dispatch.Event.Blackout), Jobs);
            Jobs.SceneEffects();
        }
    }
}
