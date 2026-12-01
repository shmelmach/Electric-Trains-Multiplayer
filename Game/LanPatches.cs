using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ElectricTrainsLan.Game
{
    /// <summary>
    /// Harmony patches for LAN multiplayer quality-of-life, collision propagation,
    /// switch synchronization, AI train authority, and remote train switching.
    /// </summary>
    [HarmonyPatch]
    internal static class LanPatches
    {
        private static readonly FieldInfo PauseField =
            AccessTools.Field(typeof(controls), "pause");
        private static readonly FieldInfo HitField =
            AccessTools.Field(typeof(controls), "hit");
        private static readonly FieldInfo DummyCurMultField =
            AccessTools.Field(typeof(DummyTrain), "curMult");
        private static readonly FieldInfo DummyDeltaTimeField =
            AccessTools.Field(typeof(DummyTrain), "deltaTime");
        private static readonly FieldInfo DummyDistToMainField =
            AccessTools.Field(typeof(DummyTrain), "dist_to_main_for_refresh");
        private static readonly FieldInfo TcRbField =
            AccessTools.Field(typeof(TrainCollisionMain), "rb");
        private static readonly FieldInfo HornedField =
            AccessTools.Field(typeof(controls), "horned");
        private static readonly FieldInfo HornLastTimeField =
            AccessTools.Field(typeof(controls), "horn_last_time");
        private static readonly FieldInfo MtPointsField =
            AccessTools.Field(typeof(MainTrain), "points");
        private static readonly FieldInfo MtPointsBlockField =
            AccessTools.Field(typeof(MainTrain), "points_block");
        private static readonly FieldInfo MtSemaphoreField =
            AccessTools.Field(typeof(MainTrain), "semaphore");
        private static readonly FieldInfo MtStationSideField =
            AccessTools.Field(typeof(MainTrain), "station_side");
        private static readonly FieldInfo MtStationBorderField =
            AccessTools.Field(typeof(MainTrain), "station_border");
        private static readonly FieldInfo MtStationNumberField =
            AccessTools.Field(typeof(MainTrain), "station_number");
        private static readonly FieldInfo MtStationPathNumberField =
            AccessTools.Field(typeof(MainTrain), "station_path_number");
        private static readonly FieldInfo MtStationTypeField =
            AccessTools.Field(typeof(MainTrain), "station_type");
        private static readonly FieldInfo MtSpeedLimitField =
            AccessTools.Field(typeof(MainTrain), "speed_limit_in_block");
        private static readonly FieldInfo MtPathAnalizerField =
            AccessTools.Field(typeof(MainTrain), "pathanalizer");
        private static readonly FieldInfo MtFirstAxisField =
            AccessTools.Field(typeof(MainTrain), "first_axis");
        private static readonly MethodInfo MtFirstAxisPosMethod =
            AccessTools.Method(typeof(MainTrain), "first_axis_pos");
        private static readonly FieldInfo CtrlRepairModeField =
            AccessTools.Field(typeof(controls), "repair_mode");
        private static readonly HashSet<MainTrain> ActivatedBeforeStart = new HashSet<MainTrain>();

        internal static void ClearSwitchTracking()
        {
            ActivatedBeforeStart.Clear();
        }

        internal static void EnsureMainTrainRuntimeRefs(MainTrain mt)
        {
            if (mt == null) return;
            PathAnalizer pa = PathAnalizer.PA;
            if (pa != null)
            {
                if (MtPathAnalizerField != null && MtPathAnalizerField.GetValue(mt) == null) MtPathAnalizerField.SetValue(mt, pa);
                if (MtPointsField != null && MtPointsField.GetValue(mt) == null) MtPointsField.SetValue(mt, pa.points);
                if (MtPointsBlockField != null && MtPointsBlockField.GetValue(mt) == null) MtPointsBlockField.SetValue(mt, pa.points_block);
                if (MtSemaphoreField != null && MtSemaphoreField.GetValue(mt) == null) MtSemaphoreField.SetValue(mt, pa.semaphore);
                if (MtStationSideField != null && MtStationSideField.GetValue(mt) == null) MtStationSideField.SetValue(mt, pa.station_side);
                if (MtStationBorderField != null && MtStationBorderField.GetValue(mt) == null) MtStationBorderField.SetValue(mt, pa.station_border);
                if (MtStationNumberField != null && MtStationNumberField.GetValue(mt) == null) MtStationNumberField.SetValue(mt, pa.station_number);
                if (MtStationPathNumberField != null && MtStationPathNumberField.GetValue(mt) == null) MtStationPathNumberField.SetValue(mt, pa.station_path_number);
                if (MtStationTypeField != null && MtStationTypeField.GetValue(mt) == null) MtStationTypeField.SetValue(mt, pa.station_type);
                if (MtSpeedLimitField != null && MtSpeedLimitField.GetValue(mt) == null) MtSpeedLimitField.SetValue(mt, pa.speed_limit_in_block);
            }
            if (mt.ctrl == null && controls.CTRL != null) mt.ctrl = controls.CTRL;
            if (MtFirstAxisField != null && MtFirstAxisPosMethod != null && MtFirstAxisField.GetValue(mt) == null)
            {
                try
                {
                    MtFirstAxisField.SetValue(mt, System.Delegate.CreateDelegate(MtFirstAxisField.FieldType, mt, MtFirstAxisPosMethod));
                }
                catch { }
            }
            if (mt.max_speed > 0f && mt.max_speed_invert <= 0f) mt.max_speed_invert = 1f / mt.max_speed;
            if (mt.brake_force <= 0f && mt.brake_force_start > 0f) mt.brake_force = mt.brake_force_start;
            if (mt.engine_force_cur <= 0f && mt.engine_force > 0f) mt.engine_force_cur = mt.engine_force;
            if (!mt.is_electric && mt.fuel <= 0f)
            {
                mt.fuel = mt.fuel_set_at_start > -1f ? mt.fuel_set_at_start : (mt.fuel_start > 0f ? mt.fuel_start : 300f);
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(MainTrain), "MaintrainToFreetrain")]
        private static void MaintrainToFreetrainPrefix(MainTrain __instance, bool to_freetrainMirror)
        {
            if (__instance == null) return;
            bool activating = !to_freetrainMirror || !__instance.enabled;
            if (!activating) return;

            bool unstarted = MtSpeedLimitField != null && MtSpeedLimitField.GetValue(__instance) == null;
            if (unstarted)
            {
                ActivatedBeforeStart.Add(__instance);
            }
            EnsureMainTrainRuntimeRefs(__instance);
            if (!__instance.train_collided)
            {
                __instance.crash_brake_force = 0f;
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(MainTrain), "Start")]
        private static bool MainTrainStartPrefix(MainTrain __instance)
        {
            if (__instance == null) return true;
            if (ActivatedBeforeStart.Remove(__instance))
            {
                EnsureMainTrainRuntimeRefs(__instance);
                return false;
            }
            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(MainTrain), "SetParamsAtSwitch")]
        private static bool MainTrainSetParamsAtSwitchPrefix(MainTrain __instance)
        {
            if (__instance == null) return true;
            EnsureMainTrainRuntimeRefs(__instance);
            int[][] limits = MtSpeedLimitField != null ? (MtSpeedLimitField.GetValue(__instance) as int[][]) : null;
            if (limits == null || __instance.block_point_to_check < 0 || __instance.block_point_to_check >= limits.Length ||
                limits[__instance.block_point_to_check] == null || limits[__instance.block_point_to_check].Length == 0)
            {
                __instance.speed_limit_in_block_cur = -1;
                return false;
            }
            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(MainTrain), "switch_train")]
        private static void SwitchTrainPrefix(MainTrain __instance, out MainTrain __state)
        {
            __state = __instance;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(MainTrain), "switch_train")]
        private static void SwitchTrainPostfix(MainTrain __state, bool __result)
        {
            if (!__result) return;
            controls ctrl = controls.CTRL;
            MainTrain newTrain = ctrl != null ? ctrl.train : null;
            if (newTrain != null && newTrain != __state)
            {
                EnsureMainTrainRuntimeRefs(newTrain);
            }
            LanManager manager = LanManager.Instance;
            if (manager != null && manager.IsConnected)
            {
                manager.NotifyLocalTrainSwitched(__state, newTrain);
            }
        }

        // ------------------------------------------------------------------ Unpause in LAN

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "minimap")]
        private static void MinimapPostfix(controls __instance)
        {
            KeepUnpausedIfConnected(__instance, __instance != null && __instance.minimap_enabled);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "AddTrainPanel")]
        private static void AddTrainPanelPostfix(controls __instance)
        {
            KeepUnpausedIfConnected(__instance, __instance != null && __instance.AddTrainPanelActiveSelf());
        }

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

        // ------------------------------------------------------------------ Switch sync

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "Switch_switch")]
        private static void SwitchSwitchPostfix()
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected) return;
            PathAnalizer pa = PathAnalizer.PA;
            if (pa != null)
            {
                manager.NotifyLocalSwitchChanged(pa.switch_num);
            }
        }

        // ------------------------------------------------------------------ Remote train switching

        [HarmonyPrefix]
        [HarmonyPatch(typeof(controls), "click_train")]
        private static bool ClickTrainPrefix(controls __instance)
        {
            return HandleGhostClick(__instance, true);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(controls), "click_train_long")]
        private static bool ClickTrainLongPrefix(controls __instance)
        {
            return HandleGhostClick(__instance, false);
        }

        private static bool HandleGhostClick(controls instance, bool allowSwitch)
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected || instance == null || HitField == null) return true;

            RaycastHit hit = (RaycastHit)HitField.GetValue(instance);
            if (hit.rigidbody == null) return true;

            GhostWagonRef ghostRef = hit.rigidbody.GetComponent<GhostWagonRef>();
            if (ghostRef == null) return true;

            if (ghostRef.Owner != null && ghostRef.Owner.Collided &&
                instance.train != null && !instance.train.train_collided && !instance.minimap_enabled &&
                !instance.track_repair_in_progress && !instance.recovery_in_progress())
            {
                float repairMode = CtrlRepairModeField != null ? (float)CtrlRepairModeField.GetValue(instance) : 0f;
                if (repairMode > 0.999f)
                {
                    manager.TryRecoverGhostWithCrane(ghostRef.PlayerId, ghostRef.TrainSlot);
                    return false;
                }
            }

            if (allowSwitch && ghostRef.TrainSlot >= 1)
            {
                manager.TryRequestSwitchToGhost(ghostRef.PlayerId, ghostRef.TrainSlot);
            }
            return false;
        }

        // ------------------------------------------------------------------ AI Train Authority

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DummyTrain), "Awake")]
        private static bool DummyAwakePrefix(DummyTrain __instance)
        {
            return __instance == null || __instance.GetComponent<LanAiPuppet>() == null;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DummyTrain), "Start")]
        private static bool DummyStartPrefix(DummyTrain __instance)
        {
            return __instance == null || __instance.GetComponent<LanAiPuppet>() == null;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(controls), "ConvertToAI")]
        private static bool ConvertToAIPrefix(controls __instance, int station_type)
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected) return true;
            if (manager.Mode == LanManager.LanMode.Client)
            {
                manager.HandleClientConvertToAi(__instance, station_type);
                return false;
            }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "ConvertToAI")]
        private static void ConvertToAIPostfix()
        {
            LanManager manager = LanManager.Instance;
            if (manager != null && manager.IsConnected && manager.Mode == LanManager.LanMode.Host)
            {
                manager.NotifyHostAiChanged();
            }
        }

        // ------------------------------------------------------------------ Horn sync

        [HarmonyPrefix]
        [HarmonyPatch(typeof(controls), "horn")]
        private static void HornPrefix(controls __instance, int type, out bool __state)
        {
            __state = false;
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected || __instance == null || __instance.train == null) return;
            if (__instance.train.train_collided) return;

            if (type == 1)
            {
                __state = HornedField != null && (bool)HornedField.GetValue(__instance);
            }
            else if (type == 2)
            {
                float lastTime = HornLastTimeField != null ? (float)HornLastTimeField.GetValue(__instance) : -10f;
                __state = (__instance.timer < lastTime + 0.2f) && __instance.train.GetFirstMainTrainWagon() != -1;
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "horn")]
        private static void HornPostfix(controls __instance, int type, bool __state)
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected || __instance == null || __instance.train == null) return;

            if (type == 1)
            {
                bool nowHorned = HornedField != null && (bool)HornedField.GetValue(__instance);
                if (!__state && nowHorned)
                {
                    manager.NotifyLocalHorn(1);
                }
            }
            else if (type == 2 && __state)
            {
                manager.NotifyLocalHorn(2);
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(AudioManager), "Play_Positional_Sound", new System.Type[] { typeof(int), typeof(Vector3), typeof(float), typeof(float) })]
        private static void AudioPlayPositionalPostfix(int num, Vector3 pos, float volume)
        {
            LanManager manager = LanManager.Instance;
            if (manager != null && manager.IsConnected && manager.Mode == LanManager.LanMode.Host)
            {
                manager.NotifyHostPositionalSound(num, pos, volume);
            }
        }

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

            bool nearAny = __instance.near_main_status;
            if (!nearAny && manager.Ghosts != null)
            {
                float limit = 1440000f;
                if (DummyDistToMainField != null)
                {
                    object val = DummyDistToMainField.GetValue(__instance);
                    if (val is float) limit = (float)val;
                }
                nearAny = manager.Ghosts.HasAnyPlayerNear(__instance.pos, limit);
            }

            if (nearAny)
            {
                if (DummyCurMultField != null) DummyCurMultField.SetValue(__instance, 1);
                if (DummyDeltaTimeField != null) DummyDeltaTimeField.SetValue(__instance, Time.fixedDeltaTime);
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DummyTrain), "Hide_Train")]
        private static bool DummyHideTrainPrefix()
        {
            LanManager manager = LanManager.Instance;
            return manager == null || manager.Mode != LanManager.LanMode.Client;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DummyTrain), "OnTriggerStay")]
        private static bool DummyTriggerStayPrefix()
        {
            LanManager manager = LanManager.Instance;
            return manager == null || manager.Mode != LanManager.LanMode.Client;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DummyTrain), "OnTurnOnOffHeadLightsEvent")]
        private static bool DummyHeadLightsEventPrefix()
        {
            LanManager manager = LanManager.Instance;
            return manager == null || manager.Mode != LanManager.LanMode.Client;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DummyTrain), "OnTurnOnOffInsideLightsEvent")]
        private static bool DummyInsideLightsEventPrefix()
        {
            LanManager manager = LanManager.Instance;
            return manager == null || manager.Mode != LanManager.LanMode.Client;
        }

        // ------------------------------------------------------------------ Collision propagation

        [HarmonyPrefix]
        [HarmonyPatch(typeof(TrainCollisionMain), "OnCollisionEnter")]
        private static bool CollisionEnterPrefix(TrainCollisionMain __instance, Collision col, out bool __state)
        {
            return HandleCollisionPre(__instance, col, out __state);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TrainCollisionMain), "OnCollisionEnter")]
        private static void CollisionEnterPostfix(TrainCollisionMain __instance, Collision col, bool __state)
        {
            HandleCollisionPost(__instance, col, __state);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(TrainCollisionMain), "OnCollisionStay")]
        private static bool CollisionStayPrefix(TrainCollisionMain __instance, Collision col, out bool __state)
        {
            return HandleCollisionPre(__instance, col, out __state);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TrainCollisionMain), "OnCollisionStay")]
        private static void CollisionStayPostfix(TrainCollisionMain __instance, Collision col, bool __state)
        {
            HandleCollisionPost(__instance, col, __state);
        }

        private static bool HandleCollisionPre(TrainCollisionMain tc, Collision col, out bool wasCollided)
        {
            wasCollided = tc != null && tc.collided;
            if (wasCollided || tc == null || col == null || col.gameObject == null) return true;

            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected) return true;

            GhostWagonRef ghostRef = col.gameObject.GetComponent<GhostWagonRef>();
            if (ghostRef != null && ghostRef.Owner != null)
            {
                Rigidbody localRb = TcRbField != null ? (TcRbField.GetValue(tc) as Rigidbody) : tc.GetComponent<Rigidbody>();
                Vector3 localVel = localRb != null ? localRb.velocity : Vector3.zero;
                Vector3 ghostVel = ghostRef.Owner.GetWagonVelocity(ghostRef.WagonIndex);
                Vector3 normal = col.contactCount > 0 ? col.GetContact(0).normal : (tc.transform.position - col.transform.position).normalized;
                float relApproach = Mathf.Abs(Vector3.Dot(ghostVel - localVel, normal));

                float localSpeed = localVel.magnitude;
                if (tc.collision_type == 0 && tc.mtcur != null) localSpeed = Mathf.Max(localSpeed, tc.mtcur.speed);
                else if (tc.collision_type == 1 && tc.ftcur != null) localSpeed = Mathf.Max(localSpeed, tc.ftcur.speed);

                if (tc.collision_type == 0 || tc.collision_type == 1)
                {
                    // Ignore low-speed / spawn overlap impulses against ghost BoxColliders so added wagons & switched trains don't derail.
                    if (ghostRef.Owner.CurrentSpeed <= 4.5f && localSpeed <= 4.5f)
                    {
                        return false;
                    }
                    if (ghostRef.Owner.CurrentSpeed > 4.5f && relApproach > 4.5f)
                    {
                        ForceDerailLocalWagon(tc, col);
                    }
                }
                else if (tc.collision_type == 2 && tc.dt != null && manager.Mode == LanManager.LanMode.Host)
                {
                    if ((ghostRef.Owner.CurrentSpeed > 4.5f || tc.dt.speed > 4.5f) &&
                        (relApproach > 4.5f || (ghostVel - localVel).sqrMagnitude > 25f))
                    {
                        tc.ForceCollideDummy();
                    }
                }
                return true;
            }

            if (manager.Mode == LanManager.LanMode.Client && (tc.collision_type == 0 || tc.collision_type == 1))
            {
                TrainCollisionMain otherTc = col.gameObject.GetComponent<TrainCollisionMain>();
                if (otherTc != null && otherTc.dt != null && otherTc.dt.speed > 4.5f)
                {
                    Rigidbody localRb = TcRbField != null ? (TcRbField.GetValue(tc) as Rigidbody) : tc.GetComponent<Rigidbody>();
                    Vector3 localVel = localRb != null ? localRb.velocity : Vector3.zero;
                    Vector3 aiVel = (otherTc.dt.wagon_vel != null && otherTc.index >= 0 && otherTc.index < otherTc.dt.wagon_vel.Length)
                        ? otherTc.dt.wagon_vel[otherTc.index]
                        : Vector3.zero;
                    Vector3 normal = col.contactCount > 0 ? col.GetContact(0).normal : (tc.transform.position - col.transform.position).normalized;
                    if (Mathf.Abs(Vector3.Dot(aiVel - localVel, normal)) > 4.5f)
                    {
                        ForceDerailLocalWagon(tc, col);
                    }
                }
            }
            return true;
        }

        private static void HandleCollisionPost(TrainCollisionMain tc, Collision col, bool wasCollided)
        {
            if (wasCollided || tc == null || !tc.collided || col == null || col.gameObject == null) return;

            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected) return;

            Vector3 point = col.contactCount > 0 ? col.GetContact(0).point : tc.transform.position;

            GhostWagonRef ghostRef = col.gameObject.GetComponent<GhostWagonRef>();
            if (ghostRef != null)
            {
                manager.ReportGhostCollision(ghostRef.PlayerId, ghostRef.TrainSlot, (ushort)ghostRef.WagonIndex, point);
                return;
            }

            if (tc.collision_type == 0 || tc.collision_type == 1)
            {
                TrainCollisionMain otherTc = col.gameObject.GetComponent<TrainCollisionMain>();
                if (otherTc != null && otherTc.dt != null)
                {
                    manager.ReportAiCollision(otherTc);
                }
            }
        }

        internal static void ForceDerailLocalWagon(TrainCollisionMain tc, Collision col)
        {
            if (tc == null || tc.collided) return;
            Vector3 point = (col != null && col.contactCount > 0) ? col.GetContact(0).point : tc.transform.position;
            ForceDerailLocalWagonAtPoint(tc, point);
        }

        internal static void ForceDerailLocalWagonAtPoint(TrainCollisionMain tc, Vector3 point)
        {
            if (tc == null || tc.collided) return;

            Rigidbody rb = TcRbField != null ? (TcRbField.GetValue(tc) as Rigidbody) : tc.GetComponent<Rigidbody>();
            if (tc.collision_type == 0 && tc.mtcur != null)
            {
                if (tc.mtcur.wagon_collided != null && tc.index >= 0 && tc.index < tc.mtcur.wagon_collided.Length &&
                    tc.mtcur.wagon_collided[tc.index])
                {
                    return;
                }
                if (rb != null)
                {
                    rb.velocity *= 0.1f;
                    rb.useGravity = true;
                }
                tc.mtcur.crash_wagon(tc.index);
                if (Crash_FX.FX != null)
                {
                    try { Crash_FX.FX.set_to_gamobject(tc.gameObject, point, tc.explosiable); } catch { }
                }
            }
            else if (tc.collision_type == 1 && tc.ftcur != null)
            {
                if (tc.ftcur.wagon_collided != null && tc.index >= 0 && tc.index < tc.ftcur.wagon_collided.Length &&
                    tc.ftcur.wagon_collided[tc.index])
                {
                    return;
                }
                if (rb != null)
                {
                    rb.velocity *= 0.1f;
                    rb.useGravity = true;
                }
                if (tc.ftcur.wagon_collided != null && tc.index >= 0 && tc.index < tc.ftcur.wagon_collided.Length)
                {
                    tc.ftcur.wagon_collided[tc.index] = true;
                }
                tc.ftcur.train_collided = true;
                tc.collided = true;
                tc.ftcur.collision_crash(tc.index);
                if (tc.is_mt_train && tc.mt_this_train != null)
                {
                    tc.mt_this_train.train_collided = true;
                }
                if (Crash_FX.FX != null)
                {
                    try { Crash_FX.FX.set_to_gamobject(tc.gameObject, point, tc.explosiable); } catch { }
                }
            }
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
