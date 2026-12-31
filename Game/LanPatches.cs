using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Incident = ElectricTrainsLan.LanManager.Dispatch.Incident;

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
        private static readonly FieldInfo DummyColliderField =
            AccessTools.Field(typeof(DummyTrain), "collider");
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
        internal static readonly FieldInfo MtFirstAxisField =
            AccessTools.Field(typeof(MainTrain), "first_axis");
        internal static readonly MethodInfo MtFirstAxisPosMethod =
            AccessTools.Method(typeof(MainTrain), "first_axis_pos");
        private static readonly FieldInfo CtrlRepairModeField =
            AccessTools.Field(typeof(controls), "repair_mode");
        private static readonly FieldInfo CtrlFreeTrainTempField =
            AccessTools.Field(typeof(controls), "freetrain_temp");
        private static readonly FieldInfo CtrlMinimapBtn3Field =
            AccessTools.Field(typeof(controls), "minimap_button_btn_3");
        private static readonly FieldInfo CtrlMinimapTxt3Field =
            AccessTools.Field(typeof(controls), "minimap_button_text_3");
        private static readonly FieldInfo CtrlClickedWagonField =
            AccessTools.Field(typeof(controls), "clicked_wagon");
        private static readonly MethodInfo CtrlShowWagonTargetMethod =
            AccessTools.Method(typeof(controls), "show_wagon_target");
        private static readonly FieldInfo DtRepairRunningField =
            AccessTools.Field(typeof(DummyTrain), "repair_train_running");
        private static readonly FieldInfo CtrlFreeplayField =
            AccessTools.Field(typeof(controls), "freeplay");
        private static readonly FieldInfo CtrlMinimapCameraField =
            AccessTools.Field(typeof(controls), "minimapCamera");
        private static readonly FieldInfo CtrlMinimapBgField =
            AccessTools.Field(typeof(controls), "minimapBackground");
        private static readonly FieldInfo CtrlMinimapMapField =
            AccessTools.Field(typeof(controls), "minimapMap");
        private static readonly FieldInfo CtrlMinimapMainTrainField =
            AccessTools.Field(typeof(controls), "minimapMainTrain");
        internal static GameObject LocalMapMarker(controls ctrl) =>
            CtrlMinimapMainTrainField?.GetValue(ctrl) as GameObject;
        private static readonly FieldInfo CtrlTargetsField =
            AccessTools.Field(typeof(controls), "targets");
        private static readonly FieldInfo CtrlCurrentTargetField =
            AccessTools.Field(typeof(controls), "currentTarget");
        private static readonly MethodInfo CtrlSetTargetToNoneMethod =
            AccessTools.Method(typeof(controls), "set_target_to_none");
        private static readonly FieldInfo CtrlFreeDistanceField =
            AccessTools.Field(typeof(controls), "freeDistance");
        private static readonly FieldInfo CtrlAddedTrainGoField =
            AccessTools.Field(typeof(controls), "addedTrainFromJSONGameobject");
        private static readonly FieldInfo CtrlAddTrainBtnField =
            AccessTools.Field(typeof(controls), "add_train_btn");
        private static readonly Dictionary<DummyTrain, float> RecentReversals = new Dictionary<DummyTrain, float>();
        private static readonly HashSet<MainTrain> ActivatedBeforeStart = new HashSet<MainTrain>();

        internal static bool IsGamePaused(controls instance)
        {
            if (instance == null || PauseField == null) return false;
            try { return (bool)PauseField.GetValue(instance); } catch { return false; }
        }

        private static System.Collections.IEnumerator EmptyCoroutine()
        {
            yield break;
        }

        internal static void ClearSwitchTracking()
        {
            ActivatedBeforeStart.Clear();
            RecentReversals.Clear();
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

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "Switch_main_train_everywhere")]
        private static void SwitchMainTrainEverywherePostfix(controls __instance)
        {
            if (__instance == null || __instance.train == null) return;
            EnsureMainTrainRuntimeRefs(__instance.train);
            LanManager manager = LanManager.Instance;
            if (manager != null && manager.IsConnected)
            {
                manager.NotifyLocalTrainSwitched(manager.LastActiveTrain, __instance.train);
            }
        }

        // ------------------------------------------------------------------ Unpause in LAN

        [HarmonyPrefix]
        [HarmonyPatch(typeof(controls), "minimap")]
        private static bool MinimapPrefix(controls __instance, out bool __state)
        {
            __state = __instance != null && __instance.minimap_enabled;
            if (__instance == null) return true;

            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected) return true;

            try
            {
                if (__instance.train != null)
                {
                    if (ObjectsGenerator.OG != null) ObjectsGenerator.OG.maintrain = __instance.train;
                    if (PathAnalizer.PA != null) PathAnalizer.PA.train = __instance.train;
                }

                if (CtrlTargetsField != null && CtrlCurrentTargetField != null)
                {
                    int curIdx = (int)CtrlCurrentTargetField.GetValue(__instance);
                    Targets[] targets = CtrlTargetsField.GetValue(__instance) as Targets[];
                    if (targets != null && curIdx >= 0 && curIdx < targets.Length)
                    {
                        Targets t = targets[curIdx];
                        bool brokenTarget = t == null ||
                            (t.type == 8 && (t.wagons_tc == null || t.wagons_tc.Length == 0 || t.wagons_tc[0] == null)) ||
                            (t.type == 12 && TrackDamage.TD == null) ||
                            (t.type == 14 && TrackRoughness.TR == null);
                        if (brokenTarget)
                        {
                            if (CtrlSetTargetToNoneMethod != null)
                            {
                                CtrlSetTargetToNoneMethod.Invoke(__instance, null);
                            }
                            else
                            {
                                CtrlCurrentTargetField.SetValue(__instance, -1);
                            }
                        }
                    }
                }
            }
            catch { }
            return true;
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(controls), "minimap")]
        private static System.Exception MinimapFinalizer(controls __instance, System.Exception __exception, bool __state)
        {
            LanManager manager = LanManager.Instance;
            if (__exception != null && __instance != null)
            {
                if (LanManager.LogAction != null)
                {
                    LanManager.LogAction("[Minimap] recovered from exception: " + __exception.GetType().Name + ": " + __exception.Message);
                }
                bool wantOpen = !__state;
                try
                {
                    __instance.minimap_enabled = wantOpen;
                    GameObject camGo = CtrlMinimapCameraField != null ? CtrlMinimapCameraField.GetValue(__instance) as GameObject : null;
                    GameObject bgGo = CtrlMinimapBgField != null ? CtrlMinimapBgField.GetValue(__instance) as GameObject : null;
                    GameObject mapGo = CtrlMinimapMapField != null ? CtrlMinimapMapField.GetValue(__instance) as GameObject : null;
                    GameObject mtGo = CtrlMinimapMainTrainField != null ? CtrlMinimapMainTrainField.GetValue(__instance) as GameObject : null;
                    if (camGo != null) camGo.SetActive(wantOpen);
                    if (bgGo != null) bgGo.SetActive(wantOpen);
                    if (mapGo != null) mapGo.SetActive(wantOpen);
                    if (mtGo != null) mtGo.SetActive(wantOpen);
                }
                catch { }
            }

            if (manager != null && manager.IsConnected && !manager.Reconnecting && !IsGamePaused(__instance))
            {
                Time.timeScale = 1f;
                AudioListener.pause = false;
            }
            return null;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "minimap")]
        private static void MinimapPostfix(controls __instance)
        {
            KeepUnpausedIfConnected(__instance, __instance != null && __instance.minimap_enabled);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "messages")]
        private static void MessagesPostfix(controls __instance)
        {
            KeepUnpausedIfConnected(__instance, true);
        }

        private static float RefreshAddTrainFreeDistance(controls ctrl)
        {
            MainTrain train = ctrl != null ? ctrl.train : null;
            PathAnalizer pa = PathAnalizer.PA;
            if (train == null || pa == null || pa.points == null || CtrlFreeDistanceField == null) return 0f;
            GameObject preview = CtrlAddedTrainGoField?.GetValue(ctrl) as GameObject;
            float limit = LanManager.Instance.GetNearestGhostTrackDistance(train);
            Vector3 origin = train.pos;
            int cur = train.cur, inc = train.increment;
            float distance = 0f;
            // The game places the new train along these same segments, two metres ahead.
            for (int step = 0; step < 400 && distance < limit; step++)
            {
                if (cur < 0 || cur >= pa.points.Length) break;
                Vector3 segment = pa.points[cur] - origin;
                float length = segment.magnitude;
                if (length > 0.001f)
                {
                    foreach (float height in SpawnRayHeights)
                    {
                        var hits = Physics.RaycastAll(origin + Vector3.up * height, segment / length,
                            length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                        foreach (var hit in hits)
                        {
                            Rigidbody body = hit.rigidbody;
                            if (body == null || (preview != null && body.transform.IsChildOf(preview.transform))) continue;
                            TrainCollisionMain tc = body.GetComponent<TrainCollisionMain>();
                            if (tc == null || (tc.mtcur == train && tc.collision_type == 0)) continue;
                            if (train.wagon != null && System.Array.IndexOf(train.wagon, body, 0,
                                Mathf.Min(train.Real_wagon_count, train.wagon.Length)) >= 0) continue;
                            limit = Mathf.Min(limit, distance + hit.distance);
                        }
                    }
                    distance += length;
                }
                if (cur == train.next_block_point && distance > 0.01f ||
                    pa.station_border != null && cur < pa.station_border.Length && pa.station_border[cur] == -10) break;
                origin = pa.points[cur];
                pa.get_next_point(cur, inc, out int next, out int nextInc);
                if (next == cur) break;
                cur = next;
                inc = nextInc;
            }
            float free = Mathf.Max(0f, Mathf.Min(distance, limit) - 3.5f);
            CtrlFreeDistanceField.SetValue(ctrl, free);
            return free;
        }

        private static readonly float[] SpawnRayHeights = { 0.5f, 3f };

        private static bool DoesPreviewFit(controls ctrl, GameObject previewGo)
        {
            if (ctrl == null || previewGo == null) return false;
            FreeTrain ft = previewGo.GetComponent<FreeTrain>();
            if (ft == null || ft.Real_wagon_count <= 0) return false;
            float freeDist = RefreshAddTrainFreeDistance(ctrl);
            float trainLen = 0f;
            try { trainLen = ft.calculate_train_length(); } catch { }
            return trainLen > 0.1f && freeDist > trainLen;
        }

        private static void SetAddTrainButtonInteractable(controls ctrl, bool interactable)
        {
            if (ctrl == null || CtrlAddTrainBtnField == null) return;
            object btn = CtrlAddTrainBtnField.GetValue(ctrl);
            if (btn == null) return;
            PropertyInfo prop = btn.GetType().GetProperty("interactable");
            if (prop != null) prop.SetValue(btn, interactable, null);
        }

        private static void SetPreviewTrainCollisionState(GameObject previewGo, bool solid)
        {
            if (previewGo == null) return;
            FreeTrain ft = previewGo.GetComponent<FreeTrain>();
            HashSet<Collider> badColliders = null;
            if (solid && ft != null && ft.wagon_tc != null)
            {
                int tcCount = Mathf.Min(ft.Real_wagon_count, ft.wagon_tc.Length);
                for (int i = 0; i < tcCount; i++)
                {
                    TrainCollisionMain tc = ft.wagon_tc[i];
                    if (tc != null && tc.Bad_colliders != null)
                    {
                        if (badColliders == null) badColliders = new HashSet<Collider>();
                        for (int b = 0; b < tc.Bad_colliders.Length; b++)
                        {
                            if (tc.Bad_colliders[b] != null) badColliders.Add(tc.Bad_colliders[b]);
                        }
                    }
                }
            }

            Rigidbody[] bodies = previewGo.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < bodies.Length; i++)
            {
                if (bodies[i] == null) continue;
                bodies[i].detectCollisions = solid;
                if (!solid)
                {
                    bodies[i].velocity = Vector3.zero;
                    bodies[i].angularVelocity = Vector3.zero;
                }
            }

            Collider[] cols = previewGo.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] == null || cols[i].isTrigger) continue;
                bool keepDisabled = !solid || (badColliders != null && badColliders.Contains(cols[i]));
                cols[i].enabled = !keepDisabled;
            }
        }

        private static System.Collections.IEnumerator WrapAddTrainCoroutine(controls ctrl, System.Collections.IEnumerator inner)
        {
            if (inner == null) yield break;
            RefreshAddTrainFreeDistance(ctrl);

            bool firstStep = true;
            while (true)
            {
                if (!firstStep && ctrl != null)
                {
                    RefreshAddTrainFreeDistance(ctrl);
                }
                if (!inner.MoveNext()) break;

                GameObject preview = (ctrl != null && CtrlAddedTrainGoField != null)
                    ? (CtrlAddedTrainGoField.GetValue(ctrl) as GameObject)
                    : null;
                if (preview != null)
                {
                    SetPreviewTrainCollisionState(preview, false);
                }
                firstStep = false;
                yield return inner.Current;
            }

            if (ctrl != null && ctrl.AddTrainPanelActiveSelf() && CtrlAddedTrainGoField != null)
            {
                GameObject preview = CtrlAddedTrainGoField.GetValue(ctrl) as GameObject;
                if (preview != null)
                {
                    SetPreviewTrainCollisionState(preview, false);
                    FreeTrain ft = preview.GetComponent<FreeTrain>();
                    if (ft != null)
                    {
                        ft.train_collided = false;
                        if (ft.wagon_collided != null)
                        {
                            for (int i = 0; i < ft.Real_wagon_count && i < ft.wagon_collided.Length; i++)
                            {
                                ft.wagon_collided[i] = false;
                                if (ft.wagon != null && i < ft.wagon.Length && ft.wagon[i] != null)
                                {
                                    ft.wagon[i].gameObject.SetActive(true);
                                }
                            }
                        }
                    }

                    bool fits = DoesPreviewFit(ctrl, preview);
                    if (!fits)
                    {
                        SetAddTrainButtonInteractable(ctrl, false);
                        preview.SetActive(false);
                    }
                    else
                    {
                        if (!preview.activeSelf) preview.SetActive(true);
                    }
                }
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "AddTrainPanel")]
        private static void AddTrainPanelPostfix(controls __instance)
        {
            KeepUnpausedIfConnected(__instance, __instance != null && __instance.AddTrainPanelActiveSelf());
        }

        private static controls unlockedRoom;
        private static float savedProgress;

        // The game checks the campaign gate independently for spawning, switching
        // and using maintenance equipment. Keep the override on this scene only.
        [HarmonyPostfix, HarmonyPatch(typeof(controls), "LoadUserPrefs")]
        private static void EnableRoomTrains(controls __instance)
        {
            if (LanManager.Instance?.IsConnected != true) return;
            unlockedRoom = __instance;
            savedProgress = __instance.mission_complete_value;
            __instance.mission_complete_value = Mathf.Max(32, savedProgress);
        }

        internal static void RestoreRoomTrains()
        {
            if (unlockedRoom != null) unlockedRoom.mission_complete_value = savedProgress;
            unlockedRoom = null;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "Add_Train")]
        private static void AddTrainCoroutinePostfix(controls __instance, ref System.Collections.IEnumerator __result)
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected || __instance == null || __result == null) return;
            __result = WrapAddTrainCoroutine(__instance, __result);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "AddTrainPaidTextureLoadSuccess")]
        private static void AddTrainPaidTextureLoadSuccessPostfix(controls __instance)
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected || __instance == null || !__instance.AddTrainPanelActiveSelf()) return;
            GameObject preview = CtrlAddedTrainGoField != null ? (CtrlAddedTrainGoField.GetValue(__instance) as GameObject) : null;
            if (preview != null && !DoesPreviewFit(__instance, preview))
            {
                SetAddTrainButtonInteractable(__instance, false);
                preview.SetActive(false);
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(controls), "AddTrainButtonClick")]
        private static bool AddTrainButtonClickPrefix(controls __instance)
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected || __instance == null) return true;
            GameObject preview = CtrlAddedTrainGoField != null ? (CtrlAddedTrainGoField.GetValue(__instance) as GameObject) : null;
            if (preview != null && !DoesPreviewFit(__instance, preview))
            {
                SetAddTrainButtonInteractable(__instance, false);
                preview.SetActive(false);
                if (ScreenMessages.SM != null && LocalDictionary.dictionary != null &&
                    LocalDictionary.dictionary.ContainsKey("message_notenoughspace"))
                {
                    ScreenMessages.SM.AddScreenMessage(LocalDictionary.dictionary["message_notenoughspace"], 1, 5f, true);
                }
                return false;
            }
            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(controls), "AddTrainSuccess")]
        private static void AddTrainSuccessPrefix(controls __instance)
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected || __instance == null || CtrlAddedTrainGoField == null) return;
            GameObject preview = CtrlAddedTrainGoField.GetValue(__instance) as GameObject;
            if (preview == null) return;

            if (!preview.activeSelf) preview.SetActive(true);
            FreeTrain ft = preview.GetComponent<FreeTrain>();
            if (ft != null)
            {
                ft.StopAllCoroutines();
                ft.train_collided = false;
                if (ft.wagon != null)
                {
                    int wCount = Mathf.Min(ft.Real_wagon_count, ft.wagon.Length);
                    for (int i = 0; i < wCount; i++)
                    {
                        if (ft.wagon_collided != null && i < ft.wagon_collided.Length) ft.wagon_collided[i] = false;
                        if (ft.wagon_tc != null && i < ft.wagon_tc.Length && ft.wagon_tc[i] != null) ft.wagon_tc[i].collided = false;
                        if (ft.wagon[i] != null) ft.wagon[i].gameObject.SetActive(true);
                    }
                }
                MainTrain mt = preview.GetComponent<MainTrain>();
                if (mt != null)
                {
                    mt.train_collided = false;
                    mt.train_disabled = false;
                }
                try { ft.setpos(); } catch { }
            }
            SetPreviewTrainCollisionState(preview, true);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "Pause")]
        private static void PausePostfix(controls __instance)
        {
            if (__instance == null) return;
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected || manager.Reconnecting) return;

            bool paused = PauseField != null && (bool)PauseField.GetValue(__instance);
            if (!paused) return;

            Time.timeScale = 1f;
            AudioListener.pause = false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(controls), "quick_restart")]
        private static bool QuickRestartPrefix()
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected) return true;
            if (manager.Mode == LanManager.LanMode.Client)
            {
                manager.RequestClientRestart();
                return false;
            }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "quick_restart")]
        private static void QuickRestartPostfix()
        {
            LanManager manager = LanManager.Instance;
            if (manager != null && manager.IsConnected && manager.Mode == LanManager.LanMode.Host)
            {
                manager.NotifyHostQuickRestart();
            }
        }

        // The game caches the original level train in Start. LAN can replace it after loading.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(switch_detect), "Update")]
        private static void UseActiveTrainForSwitch(ref int ___train_id)
        {
            if (LanManager.Instance?.IsConnected == true && controls.CTRL != null && controls.CTRL.train != null)
                ___train_id = controls.CTRL.train.train_id;
        }

        // Both indicators read the branch reservation directly, bypassing the game's
        // normal owner check. Filter only that display read, never the actual reservation.
        private static int VisibleReservation(int[] reservations, int index)
        {
            int id = reservations[index];
            if (id >= 0 && LanManager.Instance?.IsConnected == true && controls.CTRL != null &&
                controls.CTRL.train != null && controls.CTRL.train.train_id == id) return -1;
            return id;
        }

        private static IEnumerable<CodeInstruction> FilterBranchReservation(IEnumerable<CodeInstruction> instructions,
            System.Type owner)
        {
            FieldInfo reservations = AccessTools.Field(owner, "paths_reserve");
            FieldInfo info = AccessTools.Field(owner, "switch_info");
            var code = new List<CodeInstruction>(instructions);
            for (int i = 6; i < code.Count; i++)
            {
                if (code[i].opcode != System.Reflection.Emit.OpCodes.Ldelem_I4 ||
                    !code[i - 5].LoadsField(reservations) || !code[i - 3].LoadsField(info) ||
                    !code[i - 2].LoadsConstant(5) || code[i - 1].opcode != System.Reflection.Emit.OpCodes.Ldelem_I4) continue;
                code[i].opcode = System.Reflection.Emit.OpCodes.Call;
                code[i].operand = AccessTools.Method(typeof(LanPatches), nameof(VisibleReservation));
            }
            return code;
        }

        [HarmonyTranspiler]
        [HarmonyPatch(typeof(switch_detect), "Update")]
        private static IEnumerable<CodeInstruction> SwitchDisplay(IEnumerable<CodeInstruction> instructions)
            => FilterBranchReservation(instructions, typeof(switch_detect));

        [HarmonyTranspiler]
        [HarmonyPatch(typeof(controls), "Update")]
        private static IEnumerable<CodeInstruction> SignalDisplay(IEnumerable<CodeInstruction> instructions)
            => FilterBranchReservation(instructions, typeof(controls));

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

        [HarmonyPostfix]
        [HarmonyPatch(typeof(FreeTrain), "Hide_Train")]
        private static void FreeTrainHideTrainPostfix(FreeTrain __instance)
        {
            if (__instance == null) return;
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected) return;
            PathAnalizer pa = PathAnalizer.PA;
            if (pa != null)
            {
                LanManager.ClearTrainIdFromPathAnalizer(pa, __instance.train_id);
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(FreeTrain), "Hide_Train_After_Collision")]
        private static void FreeTrainHideAfterCollisionPostfix(FreeTrain __instance, ref System.Collections.IEnumerator __result)
        {
            LanManager manager = LanManager.Instance;
            if (manager != null && manager.IsConnected && manager.ShouldKeepCollidedFreeTrain(__instance))
            {
                // Keep real crashed trains on the tracks in multiplayer until recovered by
                // crane or explicitly removed. Untracked scene/network duplicates still use
                // the vanilla hide coroutine so they do not linger next to the real train.
                __result = EmptyCoroutine();
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(controls), "RemoveFreetrainFromMap")]
        private static void RemoveFreetrainFromMapPrefix(controls __instance)
        {
            if (__instance == null) return;
            FreeTrain ft = CtrlFreeTrainTempField != null ? (CtrlFreeTrainTempField.GetValue(__instance) as FreeTrain) : null;
            if (ft != null)
            {
                LanManager manager = LanManager.Instance;
                if (manager != null && manager.IsConnected)
                {
                    manager.NotifyFreeTrainRemovedFromMap(ft);
                }
                if (ft.train_collided) ft.train_collided = false;
                ft.repair_train_running = false;
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(controls), "show_wagon_target")]
        private static void ShowWagonTargetPostfix(controls __instance, bool this_train)
        {
            if (__instance == null || this_train) return;
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected) return;

            FreeTrain ft = CtrlFreeTrainTempField != null ? (CtrlFreeTrainTempField.GetValue(__instance) as FreeTrain) : null;
            if (ft == null) return;
            bool isFreeplay = CtrlFreeplayField != null && (bool)CtrlFreeplayField.GetValue(__instance);
            if (!__instance.free_hunt_mode && !isFreeplay && !ft.train_collided) return;

            Component btn3 = CtrlMinimapBtn3Field != null ? (CtrlMinimapBtn3Field.GetValue(__instance) as Component) : null;
            Component txt3 = CtrlMinimapTxt3Field != null ? (CtrlMinimapTxt3Field.GetValue(__instance) as Component) : null;
            if (btn3 != null && !btn3.gameObject.activeSelf)
            {
                if (txt3 != null && LocalDictionary.dictionary != null && LocalDictionary.dictionary.ContainsKey("removefrommap"))
                {
                    PropertyInfo textProp = txt3.GetType().GetProperty("text");
                    if (textProp != null) textProp.SetValue(txt3, LocalDictionary.dictionary["removefrommap"], null);
                }
                PropertyInfo onClickProp = btn3.GetType().GetProperty("onClick");
                object onClick = onClickProp != null ? onClickProp.GetValue(btn3, null) : null;
                if (onClick != null)
                {
                    MethodInfo removeAll = onClick.GetType().GetMethod("RemoveAllListeners");
                    MethodInfo addListener = onClick.GetType().GetMethod("AddListener");
                    if (removeAll != null) removeAll.Invoke(onClick, null);
                    if (addListener != null)
                    {
                        System.Type actionType = addListener.GetParameters()[0].ParameterType;
                        MethodInfo removeMethod = AccessTools.Method(typeof(controls), "RemoveFreetrainFromMap");
                        if (removeMethod != null)
                        {
                            System.Delegate del = System.Delegate.CreateDelegate(actionType, __instance, removeMethod);
                            addListener.Invoke(onClick, new object[] { del });
                        }
                    }
                }
                btn3.gameObject.SetActive(true);
            }
        }

        private static bool SuppressRandomEvent(Incident kind)
        {
            var lan = LanManager.Instance;
            return lan != null && lan.IsConnected &&
                (lan.DisableRandomEvents || !lan.IsLevelReady || lan.Mode == LanManager.LanMode.Client ||
                 lan.Jobs.Overrides(kind) || lan.Jobs.InUse(kind));
        }

        // A host can start LAN via F8 while a vanilla generator is already
        // waiting. Check again at each step, including after a long timer.
        private static System.Collections.IEnumerator GuardEvent(System.Collections.IEnumerator source, Incident kind)
        {
            try
            {
                while (true)
                {
                    if (SuppressRandomEvent(kind))
                    {
                        yield return new WaitForSeconds(1f);
                        continue;
                    }
                    if (!source.MoveNext()) yield break;
                    yield return source.Current;
                }
            }
            finally { (source as System.IDisposable)?.Dispose(); }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(TrackDamage), "GenerateRandomTrackDamage")]
        private static void DamageGenerator(ref System.Collections.IEnumerator __result) =>
            __result = SuppressRandomEvent(Incident.Track) ? EmptyCoroutine() : GuardEvent(__result, Incident.Track);

        [HarmonyPostfix, HarmonyPatch(typeof(OverheadWireDamage), "GenerateRandomOverheadWireDamage")]
        private static void WireGenerator(ref System.Collections.IEnumerator __result) =>
            __result = SuppressRandomEvent(Incident.Wire) ? EmptyCoroutine() : GuardEvent(__result, Incident.Wire);

        [HarmonyPostfix, HarmonyPatch(typeof(controls), "Breakdown_Coroutine")]
        private static void TrainFailureGenerator(ref System.Collections.IEnumerator __result) =>
            __result = GuardEvent(__result, Incident.Engine);

        [HarmonyPostfix, HarmonyPatch(typeof(controls), "BreakWheelsOnBrake")]
        private static void PendingWheelFailure(ref System.Collections.IEnumerator __result) =>
            __result = GuardEvent(__result, Incident.Engine);

        [HarmonyPrefix, HarmonyPatch(typeof(TrainChecker), "crash_train")]
        private static bool AllowRandomAiCrash() => !SuppressRandomEvent(Incident.Ai);

        [HarmonyPrefix]
        [HarmonyPatch(typeof(MainTrain), "connect")]
        private static bool BeforeCoupling(MainTrain __instance, out Vector3[] __state)
        {
            __state = null;
            if (LanManager.Instance == null || !LanManager.Instance.IsConnected ||
                __instance.collision_gameobject == null || controls.CTRL == null || controls.CTRL.train != __instance) return true;
            var tc = __instance.collision_gameobject.GetComponent<TrainCollisionMain>();
            FreeTrain ft = tc != null ? tc.ftcur : null;
            if (ft == null || ft.wagon == null || ft.Real_wagon_count <= 0 ||
                ft.Real_wagon_count > ft.wagon.Length) return true;
            if (LanManager.Instance.Jobs?.CanCollect(ft) == false) return false;
            var positions = new Vector3[ft.Real_wagon_count];
            for (int i = 0; i < positions.Length; i++)
            {
                if (ft.wagon[i] == null) return true;
                Transform body = ft.wagon[i].transform;
                positions[i] = body.childCount > 0 ? body.GetChild(0).position : body.position;
            }
            __state = positions;
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(MainTrain), "connect")]
        private static void AfterCoupling(bool __result, Vector3[] __state)
        {
            if (__result && __state != null) LanManager.Instance?.SendCoupling(__state);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(rotation_switch), "Rotate_To_Next_Line_Start")]
        private static void TurntablePostfix()
        {
            var manager = LanManager.Instance;
            if (manager != null && manager.Mode == LanManager.LanMode.Host) manager.SyncTurntable(false);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(rotation_switch), "Rotate_To_Next_Line_Start")]
        private static bool TurntablePrefix(float increment)
        {
            return LanManager.Instance == null || LanManager.Instance.AllowTurntable(increment);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(rotation_switch), "OnTriggerStay")]
        private static bool TurntableTriggerPrefix(Collider other)
        {
            return LanManager.Instance == null || !LanManager.Instance.IsConnected ||
                other == null || other.GetComponentInParent<GhostWagonRef>() == null;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TrackRoughnessObj), "GrindPoints")]
        private static void GrindPostfix(TrackRoughnessObj __instance, Vector3 pos_1, Vector3 pos_2, bool __result)
        {
            if (__result) LanManager.Instance?.ReportWork(__instance, pos_1, pos_2, -1);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TrackRoughnessObj), "SetPointsToFound")]
        private static void FindPostfix(TrackRoughnessObj __instance, Vector3 inbetweenPos, float searchDist,
            int _finderType, bool __result)
        {
            if (__result) LanManager.Instance?.ReportWork(__instance, inbetweenPos, new Vector3(searchDist, 0, 0), _finderType);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TrackRoughnessObj), "CheckIfFullyFound")]
        private static void DiscoveryTimerPostfix(ref System.Collections.IEnumerator __result)
        {
            if (LanManager.Instance?.Mode == LanManager.LanMode.Client) __result = EmptyCoroutine();
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TrackRoughnessObj), "CheckAllRoughnessAreLower")]
        private static void GrindingTimerPostfix(ref System.Collections.IEnumerator __result)
        {
            if (LanManager.Instance?.Mode == LanManager.LanMode.Client) __result = EmptyCoroutine();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(TrackRoughness), "GenerateRandomTrackRoughness")]
        private static void RoughnessGenerator(ref System.Collections.IEnumerator __result) =>
            __result = SuppressRandomEvent(Incident.Roughness) ? EmptyCoroutine() : GuardEvent(__result, Incident.Roughness);

        [HarmonyPostfix, HarmonyPatch(typeof(Snowdrifts), "RandomSnowdriftsGenerator")]
        private static void SnowGenerator(ref System.Collections.IEnumerator __result) =>
            __result = GuardEvent(__result, Incident.Snow);

        [HarmonyPostfix, HarmonyPatch(typeof(RailDirtGenerator), "RandomRaildirtGenerator")]
        private static void DirtGenerator(ref System.Collections.IEnumerator __result) =>
            __result = GuardEvent(__result, Incident.Dirt);

        [HarmonyPrefix]
        [HarmonyPatch(typeof(controls), "SetRandomPositionsOfFreetrains")]
        private static bool SetRandomPositionsOfFreetrainsPrefix()
        {
            LanManager manager = LanManager.Instance;
            return manager == null || !manager.IsConnected || manager.Mode != LanManager.LanMode.Client;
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

            float ctrlRepairMode = CtrlRepairModeField != null ? (float)CtrlRepairModeField.GetValue(instance) : 0f;
            float trainRepairMode = instance.train != null ? instance.train.repair_mode : 0f;
            bool craneReady = instance.train != null && !instance.train.train_collided && !instance.minimap_enabled &&
                !instance.track_repair_in_progress && !instance.recovery_in_progress() &&
                LanManager.HasRepairWagon(instance.train) && Mathf.Max(ctrlRepairMode, trainRepairMode) > 0.95f;

            GhostWagonRef ghostRef = hit.rigidbody.GetComponent<GhostWagonRef>();
            if (ghostRef == null)
            {
                TrainCollisionMain tc = hit.rigidbody.GetComponent<TrainCollisionMain>();
                if (tc != null && craneReady)
                {
                    if (tc.collision_type == 2 && tc.dt != null && tc.dt.train_collided)
                    {
                        manager.TryRecoverAiWithCrane(tc.dt.name, hit.point);
                        return false;
                    }
                    if (tc.collision_type == 1 && tc.ftcur != null && tc.ftcur.train_collided)
                    {
                        manager.TryRecoverLocalFreeTrainWithCrane(tc.ftcur, hit.point);
                        return false;
                    }
                }

                // Allow deleting crashed FreeTrains / AI trains on minimap even via short click (or non-free_hunt_mode)
                if (tc != null && instance.minimap_enabled && allowSwitch)
                {
                    if (tc.collision_type == 1 && tc.ftcur != null && tc.ftcur.train_collided)
                    {
                        if (CtrlClickedWagonField != null && CtrlShowWagonTargetMethod != null)
                        {
                            CtrlClickedWagonField.SetValue(instance, tc);
                            CtrlShowWagonTargetMethod.Invoke(instance, new object[] { false });
                            return false;
                        }
                    }
                    if (tc.collision_type == 2 && tc.dt != null && tc.dt.train_collided)
                    {
                        manager.TryPromptDeleteAi(instance, tc.dt);
                        return false;
                    }
                }
                if (tc != null && !allowSwitch && tc.collision_type == 2 && tc.dt != null && manager.Mode == LanManager.LanMode.Client)
                {
                    manager.TryPromptDeleteAi(instance, tc.dt);
                    return false;
                }
                return true;
            }

            if (ghostRef.Owner != null && ghostRef.Owner.Collided && craneReady)
            {
                manager.TryRecoverGhostWithCrane(ghostRef.PlayerId, ghostRef.TrainSlot, hit.point);
                return false;
            }

            if (ghostRef.Owner != null && ghostRef.Owner.Collided &&
                (!allowSwitch || (instance.minimap_enabled && ghostRef.TrainSlot >= 1)))
            {
                manager.TryPromptDeleteCrashedGhost(instance, ghostRef.PlayerId, ghostRef.TrainSlot);
                return false;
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
            if (__instance != null && __instance.GetComponent<LanAiPuppet>() != null) return false;
            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DummyTrain), "Start")]
        private static bool DummyStartPrefix(DummyTrain __instance)
        {
            return __instance == null || __instance.GetComponent<LanAiPuppet>() == null;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(DummyTrain), "Start")]
        private static void DummyStartPostfix(DummyTrain __instance)
        {
            if (__instance == null || __instance.GetComponent<LanAiPuppet>() != null) return;
            LanManager manager = LanManager.Instance;
            if (manager != null && manager.IsConnected && manager.Mode == LanManager.LanMode.Client)
            {
                __instance.StopAllCoroutines();
                __instance.CancelInvoke();
            }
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
        [HarmonyPatch(typeof(DummyTrain), "ask_reverse_action")]
        private static bool AskReversePrefix(DummyTrain __instance) => HandleAiRequest(__instance, true);

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DummyTrain), "ask_stop_action")]
        private static bool AskStopPrefix(DummyTrain __instance) => HandleAiRequest(__instance, false);

        private static bool HandleAiRequest(DummyTrain train, bool reverse)
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || manager.Mode != LanManager.LanMode.Client) return true;
            manager.SendAiCommand(train, reverse);
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DummyTrain), "reverse")]
        private static bool DummyReversePrefix(DummyTrain __instance, out bool __state)
        {
            __state = __instance.reversed;
            LanManager manager = LanManager.Instance;
            // Save loading uses the native reversal to restore wagon IDs and the route.
            return manager == null || manager.Mode != LanManager.LanMode.Client || !manager.IsLevelReady;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(DummyTrain), "reverse")]
        private static void DummyReversePostfix(DummyTrain __instance, bool __state)
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || manager.Mode != LanManager.LanMode.Host || !manager.IsLevelReady ||
                __state == __instance.reversed || __instance.train_collided || __instance.wagon == null) return;
            MarkAiReversal(__instance);
            // The body now starts at the other axle. A stale velocity here feeds the next
            // physics step and can turn a stationary contact into a crash.
            int count = Mathf.Min(__instance.Real_wagon_count, __instance.wagon.Length);
            for (int i = 0; i < count; i++)
            {
                if (__instance.wagon_vel != null && i < __instance.wagon_vel.Length)
                    __instance.wagon_vel[i] = Vector3.zero;
                Rigidbody rb = __instance.wagon[i];
                if (rb == null || rb.isKinematic) continue;
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            Physics.SyncTransforms();
        }

        internal static void MarkAiReversal(DummyTrain train)
        {
            RecentReversals[train] = Time.fixedTime + Mathf.Max(0.35f, 3f * Time.fixedDeltaTime);
        }

        private static bool JustReversed(DummyTrain train)
        {
            return train != null && RecentReversals.TryGetValue(train, out float until) && Time.fixedTime <= until;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DummyTrain), "FixedUpdate")]
        private static bool DummyFixedUpdatePrefix(DummyTrain __instance)
        {
            LanManager manager = LanManager.Instance;
            if (manager == null) return true;
            if (manager.Mode == LanManager.LanMode.Client) return false;

            if (manager.Mode == LanManager.LanMode.Host && __instance != null && __instance.enabled && !__instance.train_hidden)
            {
                if (manager.Jobs.BrakeForFire(__instance)) return false;
                if (manager.Jobs.NoPower(__instance.pos) && __instance.is_electric && !__instance.train_collided)
                {
                    __instance.speed = Mathf.MoveTowards(__instance.speed, 0, 1.5f * Time.fixedDeltaTime);
                    if (__instance.speed <= .001f) { __instance.calc_speed = 0; return false; }
                }
                float limit = 1440000f;
                if (DummyDistToMainField != null)
                {
                    object val = DummyDistToMainField.GetValue(__instance);
                    if (val is float) limit = Mathf.Max(limit, (float)val);
                }
                bool nearAny = __instance.near_main_status ||
                    (manager.Ghosts != null && manager.Ghosts.HasAnyPlayerNear(__instance.pos, limit));
                if (nearAny)
                {
                    __instance.near_main_status = true;
                    if (DummyCurMultField != null) DummyCurMultField.SetValue(__instance, 1);
                    if (DummyDeltaTimeField != null) DummyDeltaTimeField.SetValue(__instance, Time.fixedDeltaTime);
                    BoxCollider col = DummyColliderField != null ? (DummyColliderField.GetValue(__instance) as BoxCollider) : null;
                    if (col != null && !__instance.train_collided && !col.enabled) col.enabled = true;
                }
            }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(DummyTrain), "FixedUpdate")]
        private static void DummyFixedUpdatePostfix(DummyTrain __instance)
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || manager.Mode != LanManager.LanMode.Host) return;
            if (__instance == null || !__instance.enabled || __instance.train_hidden) return;

            float limit = 1440000f;
            if (DummyDistToMainField != null)
            {
                object val = DummyDistToMainField.GetValue(__instance);
                if (val is float) limit = Mathf.Max(limit, (float)val);
            }

            controls ctrl = controls.CTRL;
            bool nearHost = ctrl != null && ctrl.train != null &&
                (ctrl.train.pos - __instance.pos).sqrMagnitude <= limit + ctrl.train.lenghtSqr;
            bool nearClient = manager.Ghosts != null && manager.Ghosts.HasAnyPlayerNear(__instance.pos, limit);

            if (nearHost || nearClient)
            {
                __instance.near_main_status = true;
                if (DummyCurMultField != null) DummyCurMultField.SetValue(__instance, 1);
                if (DummyDeltaTimeField != null) DummyDeltaTimeField.SetValue(__instance, Time.fixedDeltaTime);
                BoxCollider col = DummyColliderField != null ? (DummyColliderField.GetValue(__instance) as BoxCollider) : null;
                if (col != null && !__instance.train_collided && !col.enabled) col.enabled = true;
            }
            if (nearHost && __instance.wagon_parent != null)
            {
                int count = Mathf.Min(__instance.Real_wagon_count, __instance.wagon_parent.Length);
                for (int i = 0; i < count; i++)
                {
                    if (__instance.wagon_parent[i] != null && !__instance.wagon_parent[i].activeSelf)
                    {
                        __instance.wagon_parent[i].SetActive(true);
                    }
                }
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DummyTrain), "Hide_Train")]
        private static bool DummyHideTrainPrefix(DummyTrain __instance)
        {
            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected) return true;
            if (manager.Mode == LanManager.LanMode.Client)
            {
                if (__instance != null)
                {
                    manager.RequestRemoveAiFromMap(__instance);
                }
                return false;
            }
            if (__instance != null)
            {
                // Vanilla DummyTrain.Hide_Train() refuses to delete crashed AI trains; clear flags so deletion succeeds.
                if (__instance.train_collided) __instance.train_collided = false;
                if (DtRepairRunningField != null)
                {
                    try { DtRepairRunningField.SetValue(__instance, false); } catch { }
                }
            }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(DummyTrain), "Hide_Train")]
        private static void DummyHideTrainPostfix()
        {
            LanManager manager = LanManager.Instance;
            if (manager != null && manager.IsConnected && manager.Mode == LanManager.LanMode.Host)
            {
                manager.NotifyHostAiChanged();
            }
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

        private static float TrainSpeed(TrainCollisionMain tc)
        {
            if (tc.collision_type == 2 && tc.dt != null) return Mathf.Abs(tc.dt.speed);
            if (tc.collision_type == 0 && tc.mtcur != null) return Mathf.Abs(tc.mtcur.speed);
            if (tc.collision_type == 1 && tc.ftcur != null) return Mathf.Abs(tc.ftcur.speed);
            return float.PositiveInfinity;
        }

        private static Vector3 TrainVelocity(TrainCollisionMain tc, Vector3 fallback)
        {
            Vector3[] directions;
            float speed;
            if (tc.collision_type == 0 && tc.mtcur != null)
            {
                directions = tc.mtcur.wagon_dir;
                speed = tc.mtcur.speed * tc.mtcur.speed_sign;
            }
            else if (tc.collision_type == 1 && tc.ftcur != null)
            {
                directions = tc.ftcur.wagon_dir;
                speed = tc.ftcur.speed;
            }
            else return fallback;
            if (directions == null || tc.index < 0 || tc.index >= directions.Length ||
                directions[tc.index].sqrMagnitude <= 0.0001f) return fallback;
            return directions[tc.index].normalized * speed;
        }

        private static bool HandleCollisionPre(TrainCollisionMain tc, Collision col, out bool wasCollided)
        {
            wasCollided = tc != null && tc.collided;
            if (wasCollided || tc == null || col == null || col.gameObject == null) return true;

            LanManager manager = LanManager.Instance;
            if (manager == null || !manager.IsConnected) return true;

            bool isAi = tc.collision_type == 2 && tc.dt != null;
            if (isAi && manager.Mode == LanManager.LanMode.Client) return false;

            GhostWagonRef ghostRef = col.gameObject.GetComponent<GhostWagonRef>();
            if (ghostRef != null && ghostRef.Owner != null)
            {
                Rigidbody localRb = TcRbField != null ? (TcRbField.GetValue(tc) as Rigidbody) : tc.GetComponent<Rigidbody>();
                Vector3 rbVel = localRb != null ? localRb.velocity : Vector3.zero;
                Vector3 splineVel = TrainVelocity(tc, rbVel);
                Vector3 ghostVel = ghostRef.Owner.GetWagonVelocity(ghostRef.WagonIndex);
                Vector3 normal = col.contactCount > 0 ? col.GetContact(0).normal : (tc.transform.position - col.transform.position).normalized;
                float signedClosing = Mathf.Max(
                    Vector3.Dot(ghostVel - splineVel, normal),
                    Vector3.Dot(ghostVel - rbVel, normal));
                float localSpeed = rbVel.magnitude;
                if (tc.collision_type == 0 && tc.mtcur != null) localSpeed = Mathf.Max(localSpeed, tc.mtcur.speed);
                else if (tc.collision_type == 1 && tc.ftcur != null) localSpeed = Mathf.Max(localSpeed, tc.ftcur.speed);

                if (tc.collision_type == 0 || tc.collision_type == 1)
                {
                    float maxSpeed = Mathf.Max(ghostRef.Owner.CurrentSpeed, localSpeed);

                    // During train switch / transfer / recovery grace window, don't derail from transient overlap.
                    if (Time.realtimeSinceStartup < manager.GhostCollisionGraceUntil && maxSpeed <= 4.5f)
                    {
                        return false;
                    }
                    // Crashed ghosts keep solid raycastable colliders for crane recovery; don't derail slow cranes approaching them.
                    if (ghostRef.Owner.Collided && localSpeed <= 4.5f)
                    {
                        return false;
                    }
                    // Separating or standing close with zero/negative closing velocity: never derail or block pulling away.
                    if (signedClosing <= 0.05f)
                    {
                        return false;
                    }
                    // Low-speed approach/bump (<= 4.5 m/s, ~16 km/h): halt spline creep cleanly at the bumper without derailing.
                    if (maxSpeed <= 4.5f || signedClosing <= 4.5f)
                    {
                        if (tc.collision_type == 0 && tc.mtcur != null)
                        {
                            tc.mtcur.speed = 0f;
                            tc.mtcur.engine_force_mult = 0f;
                        }
                        if (tc.collision_type == 1 && tc.ftcur != null && tc.ftcur.speed > 0f)
                        {
                            tc.ftcur.speed = 0f;
                        }
                        if (localRb != null) localRb.velocity = Vector3.zero;
                        return false;
                    }

                    ForceDerailLocalWagon(tc, col);
                    return true;
                }
                if (isAi && manager.Mode == LanManager.LanMode.Host)
                {
                    // Kinematic network wagons can move discontinuously. Only actual
                    // approach along the contact normal should count as an impact.
                    Vector3 aiVelocity = tc.dt.wagon_dir != null && tc.index >= 0 && tc.index < tc.dt.wagon_dir.Length
                        ? tc.dt.wagon_dir[tc.index].normalized * (tc.dt.speed * tc.dt.speed_sign) : Vector3.zero;
                    ghostVel = Vector3.ClampMagnitude(ghostVel, Mathf.Abs(ghostRef.Owner.CurrentSpeed));
                    float closing = Vector3.Dot(ghostVel - aiVelocity, normal);
                    if (closing > 4.5f && Mathf.Max(Mathf.Abs(tc.dt.speed), Mathf.Abs(ghostRef.Owner.CurrentSpeed)) > 4.5f)
                        tc.ForceCollideDummy();
                    else if (closing > 0.05f && Vector3.Dot(aiVelocity, normal) < 0f)
                        tc.dt.speed = 0f;
                }
                return false;
            }

            TrainCollisionMain otherTc = col.gameObject.GetComponent<TrainCollisionMain>();
            if (otherTc == null)
            {
                if (isAi && JustReversed(tc.dt) && Mathf.Abs(tc.dt.speed) <= 0.5f &&
                    (col.rigidbody == null || col.rigidbody.velocity.sqrMagnitude < 0.25f)) return false;
                return true;
            }
            bool otherAi = otherTc.collision_type == 2 && otherTc.dt != null;
            if (!isAi && !otherAi) return true;
            if ((isAi && JustReversed(tc.dt) || otherAi && JustReversed(otherTc.dt)) &&
                TrainSpeed(tc) <= 4.5f && TrainSpeed(otherTc) <= 4.5f) return false;

            if (manager.Mode == LanManager.LanMode.Client && otherAi &&
                (tc.collision_type == 0 || tc.collision_type == 1) && !otherTc.dt.train_collided)
            {
                Rigidbody localRb = TcRbField != null ? (TcRbField.GetValue(tc) as Rigidbody) : tc.GetComponent<Rigidbody>();
                Vector3 localVel = TrainVelocity(tc, localRb != null ? localRb.velocity : Vector3.zero);
                Vector3 aiVel = otherTc.dt.wagon_dir != null && otherTc.index >= 0 && otherTc.index < otherTc.dt.wagon_dir.Length
                    ? otherTc.dt.wagon_dir[otherTc.index].normalized * otherTc.dt.speed : Vector3.zero;
                Vector3 normal = col.contactCount > 0 ? col.GetContact(0).normal : (tc.transform.position - col.transform.position).normalized;
                float closing = Vector3.Dot(aiVel - localVel, normal);
                if (closing <= 0.05f) return false;
                if (closing <= 4.5f || Mathf.Max(TrainSpeed(tc), TrainSpeed(otherTc)) <= 4.5f)
                {
                    if (Vector3.Dot(localVel, normal) < 0f)
                    {
                        if (tc.collision_type == 0 && tc.mtcur != null) tc.mtcur.speed = 0f;
                        if (tc.collision_type == 1 && tc.ftcur != null) tc.ftcur.speed = 0f;
                    }
                    return false;
                }
                ForceDerailLocalWagon(tc, col);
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
            if (manager == null || !manager.IsConnected || manager.Reconnecting) return;

            bool paused = PauseField != null && (bool)PauseField.GetValue(instance);
            if (paused) return;

            Time.timeScale = 1f;
            AudioListener.pause = false;
        }
    }
}
