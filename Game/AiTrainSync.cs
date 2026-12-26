using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ElectricTrainsLan.Game
{
    public class LanAiPuppet : MonoBehaviour
    {
    }

    public class AiTrainSample
    {
        public uint NetworkId;
        public string Name;
        public bool Active;
        public bool Reversed;
        public bool Collided;
        public bool Headlights;
        public bool InsideLights;
        public bool DoorsStatus;
        public byte DoorAnim;
        public sbyte StationSide;
        public float Speed;
        public bool[] WagonCollided;
        public bool[] WagonFlipped;
        public WagonTransform[] Wagons;
    }

    /// <summary>
    /// Host-authoritative synchronization for AI trains (DummyTrain),
    /// including dynamic player-converted AI trains on clients.
    /// </summary>
    public class AiTrainSync
    {
        private class TrackedAi
        {
            public uint NetworkId;
            public DummyTrain Train;
            public string Name;
            public List<GhostWagon> DynamicWagons;
            public readonly SnapshotBuffer<AiTrainSample> Buffer = new SnapshotBuffer<AiTrainSample>();
            public BoxCollider CachedCollider;
            public float DistToMainLimit = 1440000f;
            public bool ClientInitialized;
            public bool SpawnAnnounced;
            public bool ResetMotion = true;
            public bool HasLightState;
            public bool LastHeadlights;
            public bool LastInsideLights;
            public bool LastActive = true;
            public float LastAppliedDoorAnim = -1f;
            public Vector3 LastSentHeadPos;
            public byte LastSentFlags;
            public byte LastSentDoorAnim;
            public bool LastSentMoving;
            public int LastSentWagons;
            public float LastSentAt;
        }

        private static readonly MethodInfo TurnOffLightsMethod =
            typeof(DummyTrain).GetMethod("TurnOffLights", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ColliderField =
            typeof(DummyTrain).GetField("collider", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo DistToMainField =
            typeof(DummyTrain).GetField("dist_to_main_for_refresh", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo DoorAnimField =
            typeof(DummyTrain).GetField("door_anim", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo DoorsStatusField =
            typeof(DummyTrain).GetField("doors_status", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo StationSideField =
            typeof(DummyTrain).GetField("station_side_cur", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo DoorAnimationDelegateField =
            typeof(DummyTrain).GetField("door_animation", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo DoorsToStartPosMethod =
            typeof(DummyTrain).GetMethod("doors_to_start_pos", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo DoorsTransField =
            typeof(DummyTrain).GetField("doors_trans", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo DoorStartPosField =
            typeof(DummyTrain).GetField("door_start_pos", BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly Dictionary<string, TrackedAi> byName =
            new Dictionary<string, TrackedAi>(StringComparer.Ordinal);
        private readonly List<TrackedAi> list = new List<TrackedAi>();
        private readonly HashSet<string> sceneInitialAiNames =
            new HashSet<string>(StringComparer.Ordinal);
        private readonly List<AiSpawnData> pendingSpawnBroadcasts = new List<AiSpawnData>();

        private bool initialSceneAiScanned;
        private int nextDynamicPuppetId = 1;
        private uint nextAiNetworkId = 1000001u;
        private float nextScanAt;
        private float nextFullSyncAt;
        private float lastClientApplyTime;

        internal void CollectTrafficIds(Dictionary<int, int> ids, LanManager audit, PathAnalizer pa)
        {
            foreach (var entry in list)
            {
                var dt = entry.Train;
                if (dt == null || !dt.isActiveAndEnabled || dt.train_hidden || dt.train_id <= 0) continue;
                ids[dt.train_id] = dt.train_id;
                if (audit != null && !dt.train_collided)
                {
                    audit.TrackConsist(pa, dt.train_id, dt.cur, dt.points_passed, dt.points_passed_cur,
                        dt.points_passed_wagon_cur, dt.wagon_tc, dt.Real_wagon_count);
                    audit.TrackAiRoute(pa, dt);
                }
            }
        }

        public void Clear()
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].DynamicWagons != null && list[i].Train != null)
                {
                    UnityEngine.Object.Destroy(list[i].Train.gameObject);
                }
            }
            byName.Clear();
            list.Clear();
            sceneInitialAiNames.Clear();
            pendingSpawnBroadcasts.Clear();
            initialSceneAiScanned = false;
            nextDynamicPuppetId = 1;
            nextAiNetworkId = 1000001u;
            nextScanAt = 0f;
            nextFullSyncAt = 0f;
            lastClientApplyTime = 0f;
        }

        internal void ResetInterpolation()
        {
            foreach (var entry in list)
            {
                entry.ResetMotion = true;
                entry.Buffer.Clear();
            }
        }

        public void RequestImmediateScan()
        {
            nextScanAt = 0f;
        }

        public bool TryGetAi(string name, out DummyTrain dt)
        {
            dt = null;
            TrackedAi entry;
            if (!string.IsNullOrEmpty(name) && byName.TryGetValue(name, out entry) && entry.Train != null)
            {
                dt = entry.Train;
                return true;
            }
            return false;
        }

        public bool TryGetCommandTarget(DummyTrain train, out uint networkId)
        {
            networkId = 0;
            if (train == null || !byName.TryGetValue(train.name, out var entry) || entry.Train != train ||
                !entry.Buffer.TryGetLatest(out var sample) || !sample.Active || sample.Collided) return false;
            networkId = sample.NetworkId;
            return true;
        }

        public void RunHostCommand(string name, uint networkId, bool reverse)
        {
            if (!byName.TryGetValue(name, out var entry) || entry.NetworkId != networkId) return;
            DummyTrain train = entry.Train;
            if (train == null || !train.isActiveAndEnabled || train.train_hidden || train.train_collided) return;
            if (reverse) train.ask_reverse_action();
            else train.ask_stop_action();
        }

        public bool TryMatchAiByHornPos(Vector3 pos, int soundIdx, out string aiName, out string soundName)
        {
            aiName = null;
            soundName = null;
            for (int i = 0; i < list.Count; i++)
            {
                DummyTrain dt = list[i].Train;
                if (dt == null || !dt.enabled || dt.train_hidden || dt.wagon_pos == null || dt.wagon_pos.Length == 0) continue;
                if (dt.tifon != soundIdx && dt.svistok != soundIdx) continue;

                if ((dt.wagon_pos[0] - pos).sqrMagnitude <= 4f)
                {
                    aiName = list[i].Name;
                    soundName = (soundIdx == dt.tifon) ? dt.tifon_sound : dt.svistok_sound;
                    return true;
                }
            }
            return false;
        }

        public List<AiSpawnData> DrainPendingSpawns()
        {
            if (pendingSpawnBroadcasts.Count == 0) return null;
            List<AiSpawnData> result = new List<AiSpawnData>(pendingSpawnBroadcasts);
            pendingSpawnBroadcasts.Clear();
            return result;
        }

        internal byte[] DynamicInventory() => Net.Protocol.Build(Net.Protocol.MsgAiAudit, w =>
        {
            foreach (var entry in list)
            {
                var train = entry.Train;
                if (entry.SpawnAnnounced && train != null && train.isActiveAndEnabled && !train.train_hidden)
                    w.Write(entry.Name);
            }
        });

        internal bool ReconcileDynamicAi(System.IO.BinaryReader reader)
        {
            var active = new HashSet<string>(StringComparer.Ordinal);
            while (reader.BaseStream.Position < reader.BaseStream.Length)
                active.Add(reader.ReadString());
            bool missing = false;
            foreach (var name in active)
                if (!byName.TryGetValue(name, out var item) || item.Train == null) missing = true;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var entry = list[i];
                if (entry.DynamicWagons != null && !active.Contains(entry.Name)) RemovePuppet(entry);
            }
            return missing;
        }

        public List<AiSpawnData> GetAllDynamicSpawns()
        {
            // The original spawn is stale after travel, loading cargo or a reversal.
            // Late joiners get the current consist, excluding removed and converted trains.
            var result = new List<AiSpawnData>();
            foreach (var entry in list)
            {
                var dt = entry.Train;
                if (!entry.SpawnAnnounced || dt == null || !dt.isActiveAndEnabled || dt.train_hidden) continue;
                var spawn = BuildAiSpawnData(entry.Name, dt, LanManager.Instance);
                if (spawn != null) result.Add(spawn);
            }
            return result;
        }

        public List<AiTrainSample> CaptureHostBatch()
        {
            float now = Time.realtimeSinceStartup;
            if (now >= nextScanAt)
            {
                ScanScene();
                nextScanAt = now + 2f;
            }

            bool fullSync = now >= nextFullSyncAt;
            if (fullSync)
            {
                nextFullSyncAt = now + 1f;
            }

            LanManager manager = LanManager.Instance;
            GhostManager ghosts = manager != null ? manager.Ghosts : null;
            controls ctrl = controls.CTRL;
            MainTrain hostTrain = ctrl != null ? ctrl.train : null;
            Vector3 hostPos = (hostTrain != null && hostTrain.wagon != null && hostTrain.wagon.Length > 0 && hostTrain.wagon[0] != null)
                ? hostTrain.wagon[0].position
                : Vector3.zero;
            bool hasHostPos = hostTrain != null && hostTrain.wagon != null && hostTrain.wagon.Length > 0 && hostTrain.wagon[0] != null;

            List<AiTrainSample> batch = new List<AiTrainSample>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                TrackedAi entry = list[i];
                DummyTrain dt = entry.Train;
                if (dt == null || dt.wagon == null || dt.Real_wagon_count <= 0 || dt.wagon.Length == 0)
                {
                    if ((entry.LastSentFlags & 1) != 0)
                        batch.Add(new AiTrainSample { NetworkId = entry.NetworkId, Name = entry.Name, Active = false });
                    entry.LastSentFlags = 0;
                    entry.SpawnAnnounced = false;
                    if (dt == null)
                    {
                        byName.Remove(entry.Name);
                        list.RemoveAt(i--);
                    }
                    continue;
                }

                bool active = dt.isActiveAndEnabled && !dt.train_hidden;
                if (!active) entry.SpawnAnnounced = false;
                if (dt.train_hidden && (entry.LastSentFlags & 1) != 0 && dt.train_id > 0 &&
                    PathAnalizer.PA != null && dt.train_id != PathAnalizer.PA.blocker_id)
                    LanManager.ClearTrainIdFromPathAnalizer(PathAnalizer.PA, dt.train_id);
                if (active && dt.wagon[0] != null &&
                    (dt.made_from_maintrain || dt.train_id >= 200 || !sceneInitialAiNames.Contains(entry.Name)) &&
                    !entry.SpawnAnnounced)
                {
                    AiSpawnData spawn = BuildAiSpawnData(entry.Name, dt, manager);
                    if (spawn != null)
                    {
                        entry.SpawnAnnounced = true;
                        pendingSpawnBroadcasts.Add(spawn);
                    }
                }

                bool doorsStatus = DoorsStatusField != null && (bool)DoorsStatusField.GetValue(dt);
                float doorAnimFloat = DoorAnimField != null ? (float)DoorAnimField.GetValue(dt) : 0f;
                byte doorAnimByte = (byte)Mathf.Clamp(Mathf.RoundToInt(doorAnimFloat * 255f), 0, 255);
                sbyte stationSide = StationSideField != null ? (sbyte)Mathf.Clamp((int)StationSideField.GetValue(dt), -1, 1) : (sbyte)0;

                byte flags = 0;
                if (active) flags |= 1;
                if (dt.train_collided) flags |= 2;
                if (dt.headlight_status) flags |= 4;
                if (dt.insidelight_status) flags |= 8;
                if (doorsStatus) flags |= 16;
                if (dt.reversed) flags |= 32;

                int count = active ? Mathf.Min(dt.Real_wagon_count, dt.wagon.Length) : 0;
                Vector3 headPos = (active && count > 0 && dt.wagon[0] != null) ? dt.wagon[0].transform.position : Vector3.zero;

                bool hasSpeed = active && Mathf.Abs(dt.speed) > 0.01f;
                bool moving = hasSpeed || (active && (headPos - entry.LastSentHeadPos).sqrMagnitude > 0.0001f);
                bool changed = flags != entry.LastSentFlags || count != entry.LastSentWagons ||
                    hasSpeed != entry.LastSentMoving || Mathf.Abs(doorAnimByte - entry.LastSentDoorAnim) > 1;

                if (!changed)
                {
                    if (!moving)
                    {
                        if (!fullSync || now - entry.LastSentAt < 0.9f) continue;
                    }
                    else
                    {
                        // Far AI trains (not near Host or any connected client) send at ~2 Hz to save CPU/bandwidth.
                        float rangeLimit = Mathf.Max(entry.DistToMainLimit, 1440000f);
                        bool nearAnyPlayer = (hasHostPos && (hostPos - headPos).sqrMagnitude <= rangeLimit) ||
                            (ghosts != null && ghosts.HasAnyPlayerNear(headPos, rangeLimit));
                        if (!nearAnyPlayer && now - entry.LastSentAt < 0.5f)
                        {
                            continue;
                        }
                    }
                }

                AiTrainSample sample = new AiTrainSample
                {
                    NetworkId = entry.NetworkId,
                    Name = entry.Name,
                    Active = active,
                    Reversed = dt.reversed,
                    Collided = dt.train_collided,
                    Headlights = dt.headlight_status,
                    InsideLights = dt.insidelight_status,
                    DoorsStatus = doorsStatus,
                    DoorAnim = doorAnimByte,
                    StationSide = stationSide,
                    Speed = dt.speed
                };

                if (active && count > 0)
                {
                    sample.WagonCollided = new bool[count];
                    sample.WagonFlipped = new bool[count];
                    sample.Wagons = new WagonTransform[count];
                    int actual = 0;
                    for (int w = 0; w < count; w++)
                    {
                        Rigidbody rb = dt.wagon[w];
                        if (rb == null) break;
                        sample.WagonCollided[actual] = dt.wagon_collided != null && w < dt.wagon_collided.Length && dt.wagon_collided[w];
                        sample.WagonFlipped[actual] = rb.transform.childCount > 0 &&
                            Mathf.Abs(rb.transform.GetChild(0).localPosition.z) > 0.001f;
                        sample.Wagons[actual] = new WagonTransform
                        {
                            Cargo = LanManager.GetCargo(rb),
                            Position = rb.transform.position,
                            Rotation = rb.transform.rotation
                        };
                        actual++;
                    }
                    if (actual < count)
                    {
                        Array.Resize(ref sample.WagonCollided, actual);
                        Array.Resize(ref sample.WagonFlipped, actual);
                        Array.Resize(ref sample.Wagons, actual);
                    }
                }
                else
                {
                    sample.WagonCollided = new bool[0];
                    sample.Wagons = new WagonTransform[0];
                }

                entry.LastSentHeadPos = headPos;
                entry.LastSentFlags = flags;
                entry.LastSentDoorAnim = doorAnimByte;
                entry.LastSentMoving = hasSpeed;
                entry.LastSentWagons = sample.Wagons.Length;
                entry.LastSentAt = now;
                batch.Add(sample);
            }

            return batch;
        }

        public void ReceiveClientBatch(float senderTime, List<AiTrainSample> batch)
        {
            if (batch == null || batch.Count == 0) return;

            float now = Time.realtimeSinceStartup;
            if (senderTime <= 0f) senderTime = now;
            lastClientApplyTime = now;
            bool rescanned = false;

            for (int i = 0; i < batch.Count; i++)
            {
                AiTrainSample sample = batch[i];
                if (sample == null || string.IsNullOrEmpty(sample.Name)) continue;

                TrackedAi entry;
                if (!byName.TryGetValue(sample.Name, out entry))
                {
                    if (!rescanned && now >= nextScanAt)
                    {
                        ScanScene();
                        nextScanAt = now + 2f;
                        rescanned = true;
                    }
                    if (!byName.TryGetValue(sample.Name, out entry)) continue;
                }

                if (entry.Train == null) continue;
                if (!sample.Active && entry.DynamicWagons != null)
                {
                    RemovePuppet(entry);
                    continue;
                }

                AiTrainSample prev;
                if (entry.Buffer.TryGetLatest(out prev))
                {
                    int prevCount = prev.Wagons != null ? prev.Wagons.Length : 0;
                    int curCount = sample.Wagons != null ? sample.Wagons.Length : 0;
                    if (prevCount != curCount || prev.Active != sample.Active || prev.Reversed != sample.Reversed ||
                        prev.NetworkId != sample.NetworkId)
                    {
                        entry.ResetMotion = true;
                        entry.Buffer.Clear();
                    }
                }

                entry.Buffer.Push(senderTime, now, sample);
                ApplyDiscreteState(entry, sample);
            }
        }

        public void UpdateClient(float interpolationDelay)
        {
            if (list.Count == 0 && Time.realtimeSinceStartup >= nextScanAt)
            {
                ScanScene();
                nextScanAt = Time.realtimeSinceStartup + 2f;
            }
            if (lastClientApplyTime <= 0f) return;

            controls ctrl = controls.CTRL;
            MainTrain localTrain = ctrl != null ? ctrl.train : null;
            Camera cam = Camera.main != null ? Camera.main : Camera.current;
            float renderTime = Time.realtimeSinceStartup - interpolationDelay;
            for (int t = 0; t < list.Count; t++)
            {
                TrackedAi entry = list[t];
                DummyTrain dt = entry.Train;
                if (dt == null || dt.wagon == null || dt.Real_wagon_count <= 0) continue;

                AiTrainSample from;
                AiTrainSample to;
                float alpha;
                if (!entry.Buffer.Sample(renderTime, out from, out to, out alpha)) continue;

                if (!from.Active || from.Wagons == null || from.Wagons.Length == 0 ||
                    to.Wagons == null || to.Wagons.Length == 0)
                {
                    continue;
                }

                float posAlpha = Mathf.Clamp(alpha, 0f, Mathf.Abs(to.Speed) <= 0.01f ? 1f : 1.05f);
                float rotAlpha = Mathf.Clamp01(alpha);

                Vector3 headPos = posAlpha > 0f
                    ? Vector3.LerpUnclamped(from.Wagons[0].Position, to.Wagons[0].Position, posAlpha)
                    : from.Wagons[0].Position;
                dt.pos = headPos;

                bool showVisuals = IsVisibleToLocal(dt, entry, headPos, localTrain, cam);

                int count = Mathf.Min(
                    Mathf.Min(dt.Real_wagon_count, dt.wagon.Length),
                    Mathf.Min(from.Wagons.Length, to.Wagons.Length));

                for (int i = 0; i < count; i++)
                {
                    if (dt.wagon_parent != null && i < dt.wagon_parent.Length && dt.wagon_parent[i] != null &&
                        dt.wagon_parent[i].activeSelf != showVisuals)
                    {
                        dt.wagon_parent[i].SetActive(showVisuals);
                    }

                    Rigidbody rb = dt.wagon[i];
                    if (rb == null) continue;

                    if (to.Wagons[i].Cargo != 0 && rb.transform.childCount > 0)
                        LanManager.ApplyCargo(rb.transform.GetChild(0), to.Wagons[i].Cargo);

                    bool localCollided = dt.wagon_collided != null && i < dt.wagon_collided.Length && dt.wagon_collided[i];
                    bool hostCollided = from.WagonCollided != null && i < from.WagonCollided.Length && from.WagonCollided[i];

                    Vector3 pos = posAlpha > 0f
                        ? Vector3.LerpUnclamped(from.Wagons[i].Position, to.Wagons[i].Position, posAlpha)
                        : from.Wagons[i].Position;
                    Quaternion rot = rotAlpha > 0f
                        ? Quaternion.Slerp(from.Wagons[i].Rotation, to.Wagons[i].Rotation, rotAlpha)
                        : from.Wagons[i].Rotation;

                    if (dt.wagon_pos != null && i < dt.wagon_pos.Length) dt.wagon_pos[i] = pos;
                    if (dt.wagon_dir != null && i < dt.wagon_dir.Length) dt.wagon_dir[i] = -(rot * Vector3.forward);
                    if (dt.wagon_vel != null && i < dt.wagon_vel.Length && Time.deltaTime > 0.0001f)
                    {
                        dt.wagon_vel[i] = entry.ResetMotion ? Vector3.zero :
                            Vector3.ClampMagnitude((pos - rb.transform.position) / Time.deltaTime, Mathf.Abs(to.Speed));
                    }

                    if (hostCollided && !localCollided)
                    {
                        if (dt.wagon_collided != null && i < dt.wagon_collided.Length) dt.wagon_collided[i] = true;
                        if (dt.wagon_tc != null && i < dt.wagon_tc.Length && dt.wagon_tc[i] != null)
                        {
                            dt.wagon_tc[i].SetCollidedProperties();
                        }
                        if (showVisuals && Crash_FX.FX != null)
                        {
                            try { Crash_FX.FX.set_to_gamobject(rb.gameObject, pos + Vector3.up * 1.5f, 1f); } catch { }
                        }
                        localCollided = true;
                    }
                    else if (!hostCollided && localCollided)
                    {
                        if (dt.wagon_collided != null && i < dt.wagon_collided.Length) dt.wagon_collided[i] = false;
                        if (dt.wagon_tc != null && i < dt.wagon_tc.Length && dt.wagon_tc[i] != null)
                        {
                            dt.wagon_tc[i].collided = false;
                        }
                        rb.useGravity = false;
                        localCollided = false;
                    }

                    if (!localCollided)
                    {
                        if (!rb.isKinematic)
                        {
                            rb.velocity = Vector3.zero;
                            rb.angularVelocity = Vector3.zero;
                            rb.isKinematic = true;
                        }
                        if (rb.interpolation != RigidbodyInterpolation.None)
                        {
                            rb.interpolation = RigidbodyInterpolation.None;
                        }
                        rb.transform.SetPositionAndRotation(pos, rot);
                    }
                    else if (hostCollided)
                    {
                        rb.transform.SetPositionAndRotation(pos, rot);
                    }
                }
                entry.ResetMotion = false;

                if (showVisuals)
                {
                    float doorAnim = Mathf.Lerp(from.DoorAnim / 255f, to.DoorAnim / 255f, rotAlpha);
                    if (entry.LastAppliedDoorAnim < 0f || Mathf.Abs(doorAnim - entry.LastAppliedDoorAnim) > 0.002f)
                    {
                        bool closing = to.DoorAnim < from.DoorAnim || (to.DoorsStatus && doorAnim < 0.999f);
                        ApplyClientDoors(entry, dt, doorAnim, to.DoorsStatus, to.StationSide, closing);
                    }
                }
            }
        }

        private static void ApplyClientDoors(TrackedAi entry, DummyTrain dt, float doorAnim, bool doorsStatus, sbyte stationSide, bool closing)
        {
            entry.LastAppliedDoorAnim = doorAnim;
            if (DoorAnimField != null) DoorAnimField.SetValue(dt, doorAnim);
            if (DoorsStatusField != null) DoorsStatusField.SetValue(dt, doorsStatus);
            if (StationSideField != null) StationSideField.SetValue(dt, (int)stationSide);

            if (entry.DynamicWagons != null)
            {
                for (int i = 0; i < entry.DynamicWagons.Count; i++)
                {
                    GhostWagon gw = entry.DynamicWagons[i];
                    if (gw != null && gw.DoorsTrans != null && gw.DoorsTrans.Length > 0)
                    {
                        GhostTrain.ApplyDoorAnimation(gw, doorAnim, stationSide, closing);
                    }
                }
                return;
            }

            if (doorAnim <= 0.002f)
            {
                if (dt.made_from_maintrain && DoorsToStartPosMethod != null)
                {
                    DoorsToStartPosMethod.Invoke(dt, null);
                }
                else if (DoorsTransField != null && DoorStartPosField != null)
                {
                    Transform[] trans = DoorsTransField.GetValue(dt) as Transform[];
                    Vector3[] startPos = DoorStartPosField.GetValue(dt) as Vector3[];
                    if (trans != null && startPos != null)
                    {
                        int n = Mathf.Min(trans.Length, startPos.Length);
                        for (int i = 0; i < n; i++)
                        {
                            if (trans[i] == null) continue;
                            trans[i].localPosition = startPos[i];
                            trans[i].localRotation = Quaternion.identity;
                        }
                    }
                }
                return;
            }

            if (DoorAnimationDelegateField != null)
            {
                Delegate del = DoorAnimationDelegateField.GetValue(dt) as Delegate;
                if (del != null)
                {
                    try { del.DynamicInvoke(); } catch { }
                }
            }
        }

        // Native reverse swaps the wagon indices and moves each rigidbody's origin to
        // the opposite axle. Mirror only that geometry, never its route or AI coroutines.
        private static void AlignWagonOrder(TrackedAi entry, AiTrainSample sample)
        {
            DummyTrain dt = entry.Train;
            int n = dt.Real_wagon_count;
            if (n <= 0 || dt.wagon == null || dt.wagon.Length < n || dt.wagon_tc == null ||
                dt.wagon_tc.Length < n || dt.wagon_parent == null || dt.wagon_parent.Length < n) return;
            if (dt.reversed != sample.Reversed)
            {
                LanPatches.MarkAiReversal(dt);
                Array.Reverse(dt.wagon, 0, n);
                Array.Reverse(dt.wagon_tc, 0, n);
                Array.Reverse(dt.wagon_parent, 0, n);
                if (dt.wagon_collided != null && dt.wagon_collided.Length >= n)
                    Array.Reverse(dt.wagon_collided, 0, n);
                entry.DynamicWagons?.Reverse();
                dt.reversed = sample.Reversed;
            }
            entry.HasLightState = false;
            entry.LastAppliedDoorAnim = -1f;
            for (int i = 0; i < n; i++)
            {
                var tc = dt.wagon_tc[i];
                if (tc == null) continue;
                tc.index = i;
                if (dt.wagon_vel != null && i < dt.wagon_vel.Length) dt.wagon_vel[i] = Vector3.zero;
                if (dt.wagon_parent[i] == null || dt.wagon[i] == null ||
                    sample.WagonFlipped == null || i >= sample.WagonFlipped.Length) continue;
                Transform visual = dt.wagon_parent[i].transform;
                bool flipped = sample.WagonFlipped[i];
                if (flipped == (Mathf.Abs(visual.localPosition.z) > 0.001f)) continue;
                float first = tc.first_axis;
                tc.first_axis = tc.third_axis;
                tc.third_axis = first;
                tc.reversed_int = -tc.reversed_int;
                visual.localRotation = flipped ? Quaternion.Euler(0f, 180f, 0f) : Quaternion.identity;
                visual.localPosition = flipped ? Vector3.forward * tc.second_axis : Vector3.zero;
                var box = dt.wagon[i].GetComponent<BoxCollider>();
                if (box == null) continue;
                Vector3 center = box.center;
                center.z = tc.second_axis - center.z;
                box.center = center;
            }
        }

        private void ApplyDiscreteState(TrackedAi entry, AiTrainSample sample)
        {
            DummyTrain dt = entry.Train;
            if (dt == null) return;

            if (!entry.ClientInitialized)
            {
                entry.ClientInitialized = true;
                dt.StopAllCoroutines();
                ClearClientDummyBlocks(dt.train_id);
            }

            if (sample.Active && (entry.ResetMotion || dt.reversed != sample.Reversed))
                AlignWagonOrder(entry, sample);
            dt.speed = sample.Speed;
            dt.train_collided = sample.Collided;

            if (!sample.Active)
            {
                if (entry.LastActive)
                {
                    entry.LastActive = false;
                    dt.train_hidden = true;
                    SetAiColliderDisabled(entry);
                    ClearClientDummyBlocks(dt.train_id);
                    if (dt.wagon != null)
                    {
                        int count = Mathf.Min(dt.Real_wagon_count, dt.wagon.Length);
                        for (int i = 0; i < count; i++)
                        {
                            if (dt.wagon[i] != null) dt.wagon[i].gameObject.SetActive(false);
                        }
                    }
                    if (dt.wagon_parent != null)
                    {
                        int count = Mathf.Min(dt.Real_wagon_count, dt.wagon_parent.Length);
                        for (int i = 0; i < count; i++)
                        {
                            if (dt.wagon_parent[i] != null) dt.wagon_parent[i].SetActive(false);
                        }
                    }
                    if (entry.DynamicWagons != null)
                    {
                        GhostTrain.ApplyLights(entry.DynamicWagons, false, false, false);
                    }
                    else
                    {
                        if (dt.headlight_status && TurnOffLightsMethod != null) TurnOffLightsMethod.Invoke(dt, null);
                        dt.TurnOnOffInsideLights(false);
                    }
                    entry.HasLightState = false;
                }
                return;
            }

            if (!entry.LastActive || dt.train_hidden || !dt.enabled)
            {
                entry.LastActive = true;
                dt.train_hidden = false;
                dt.enabled = true;
                if (dt.wagon != null)
                {
                    int count = Mathf.Min(dt.Real_wagon_count, dt.wagon.Length);
                    for (int i = 0; i < count; i++)
                    {
                        if (dt.wagon[i] != null) dt.wagon[i].gameObject.SetActive(true);
                    }
                }
                if (dt.wagon_parent != null)
                {
                    int count = Mathf.Min(dt.Real_wagon_count, dt.wagon_parent.Length);
                    for (int i = 0; i < count; i++)
                    {
                        if (dt.wagon_parent[i] != null) dt.wagon_parent[i].SetActive(true);
                    }
                }
            }

            SetAiColliderDisabled(entry);

            bool headlights = sample.Headlights && !sample.Collided;
            if (!entry.HasLightState || entry.LastHeadlights != headlights || entry.LastInsideLights != sample.InsideLights)
            {
                entry.LastHeadlights = headlights;
                entry.LastInsideLights = sample.InsideLights;
                if (entry.DynamicWagons != null)
                {
                    GhostTrain.ApplyLights(entry.DynamicWagons, headlights, sample.InsideLights, sample.Reversed);
                }
                else
                {
                    if (headlights) dt.TurnOnLights();
                    else if (TurnOffLightsMethod != null) TurnOffLightsMethod.Invoke(dt, null);
                    dt.TurnOnOffInsideLights(sample.InsideLights);
                }
            }

            entry.HasLightState = true;
        }

        private static void ClearClientDummyBlocks(int trainId)
        {
            PathAnalizer pa = PathAnalizer.PA;
            if (pa == null || trainId <= 0) return;
            var ctrl = controls.CTRL;
            if (ctrl != null && ctrl.train != null && trainId == ctrl.train.train_id) return;
            LanManager.ClearTrainIdFromPathAnalizer(pa, trainId);
        }

        private static void SetAiColliderDisabled(TrackedAi entry)
        {
            if (entry.CachedCollider != null && entry.CachedCollider.enabled)
            {
                entry.CachedCollider.enabled = false;
            }
        }

        private static bool IsVisibleToLocal(DummyTrain dt, TrackedAi entry, Vector3 headPos, MainTrain localTrain, Camera cam)
        {
            float baseLimit = Mathf.Max(entry.DistToMainLimit, 1440000f);

            if (localTrain != null && localTrain.wagon != null && localTrain.wagon.Length > 0 && localTrain.wagon[0] != null)
            {
                if ((localTrain.wagon[0].position - headPos).sqrMagnitude <= baseLimit + localTrain.lenghtSqr) return true;
            }

            return cam != null && (cam.transform.position - headPos).sqrMagnitude <= baseLimit;
        }

        private void RemovePuppet(TrackedAi entry)
        {
            if (entry.DynamicWagons != null && entry.Train != null)
            {
                entry.Train.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(entry.Train.gameObject);
            }
            byName.Remove(entry.Name);
            list.Remove(entry);
        }

        public void SpawnDynamicAi(AiSpawnData data, MainTrain fallbackTemplate)
        {
            if (data == null || string.IsNullOrEmpty(data.AiName) || data.VisualSnapshot == null ||
                data.VisualSnapshot.Wagons == null || data.VisualSnapshot.Wagons.Length == 0)
            {
                return;
            }

            // The save may already have instantiated this AI. The spawn packet can
            // arrive before our first periodic scene scan.
            if (!initialSceneAiScanned) ScanScene();
            if (byName.TryGetValue(data.AiName, out var existing))
            {
                DummyTrain native = existing.Train;
                if (existing.DynamicWagons == null && native != null && native.Real_wagon_count > 0 &&
                    native.wagon != null && native.wagon.Length > 0 && native.wagon[0] != null)
                {
                    // Let the next authoritative sample reactivate every wagon together.
                    if (native.train_hidden || !native.enabled) existing.LastActive = false;
                    return;
                }
                RemovePuppet(existing);
            }

            PlayerSnapshot snap = data.VisualSnapshot;
            int count = snap.Wagons.Length;

            GameObject root = new GameObject(data.AiName);
            root.SetActive(false);
            root.AddComponent<LanAiPuppet>();

            DummyTrain dt = root.AddComponent<DummyTrain>();
            dt.name = data.AiName;
            dt.reversed = snap.Reversed;
            dt.train_id = 5000 + nextDynamicPuppetId++;
            dt.is_electric = data.IsElectric;
            dt.door_open_type = data.DoorOpenType;
            dt.svistok_sound = data.SvistokSound ?? "";
            dt.tifon_sound = data.TifonSound ?? "";
            dt.made_from_maintrain = false;

            AudioManager am = AudioManager.AM;
            if (am != null && am.sounddict != null)
            {
                int idx;
                if (!string.IsNullOrEmpty(dt.svistok_sound) && am.sounddict.TryGetValue(dt.svistok_sound, out idx)) dt.svistok = idx;
                if (!string.IsNullOrEmpty(dt.tifon_sound) && am.sounddict.TryGetValue(dt.tifon_sound, out idx)) dt.tifon = idx;
            }

            dt.Real_wagon_count = count;
            dt.wagon = new Rigidbody[count];
            dt.wagon_parent = new GameObject[count];
            dt.wagon_tc = new TrainCollisionMain[count];
            dt.wagon_collided = new bool[count];
            dt.wagon_pos = new Vector3[count];
            dt.wagon_dir = new Vector3[count];
            dt.wagon_vel = new Vector3[count];

            List<GhostWagon> dynWagons = new List<GhostWagon>(count);
            for (int i = 0; i < count; i++)
            {
                string desc = (snap.WagonVisualNames != null && i < snap.WagonVisualNames.Length)
                    ? (snap.WagonVisualNames[i] ?? "")
                    : "";
                GhostWagon gw = GhostTrain.CreateAiWagonVisual(
                    root.transform,
                    i,
                    snap.TrainName ?? "",
                    desc,
                    count,
                    fallbackTemplate,
                    dt,
                    data.DoorOpenType);
                if (gw == null)
                {
                    dt.Real_wagon_count = i;
                    break;
                }

                LanManager.ApplyCargo(gw.VisualGo.transform, snap.Wagons[i].Cargo);
                gw.Container.SetPositionAndRotation(snap.Wagons[i].Position, snap.Wagons[i].Rotation);
                dt.wagon[i] = gw.Body;
                dt.wagon_parent[i] = gw.VisualGo;
                dt.wagon_tc[i] = gw.CollisionMain;
                dt.wagon_pos[i] = snap.Wagons[i].Position;
                dt.wagon_dir[i] = -(snap.Wagons[i].Rotation * Vector3.forward);
                dynWagons.Add(gw);
            }

            if (dt.Real_wagon_count <= 0)
            {
                UnityEngine.Object.Destroy(root);
                return;
            }

            GhostTrain.ApplyMinimapTint(dynWagons, new Color(0f, 0.36f, 0f, 1f));
            dt.pos = dt.wagon_pos[0];
            root.SetActive(true);
            dt.enabled = true;

            TrackedAi entry = new TrackedAi
            {
                Train = dt,
                Name = data.AiName,
                DynamicWagons = dynWagons,
                ClientInitialized = true,
                LastActive = true
            };
            byName[data.AiName] = entry;
            list.Add(entry);
        }

        private static AiSpawnData BuildAiSpawnData(string aiName, DummyTrain dt, LanManager manager)
        {
            if (dt == null || dt.Real_wagon_count <= 0 || dt.wagon == null) return null;

            MainTrain mt = dt.mt_made_from;
            FreeTrain ftMirror = mt != null ? mt.freetrainMirror : null;
            string sourceName = ftMirror != null && !string.IsNullOrEmpty(ftMirror.sourceName)
                ? ftMirror.sourceName
                : (!string.IsNullOrEmpty(dt.sourceName) ? GhostTrain.CleanVisualName(dt.sourceName) : "");
            if (mt != null && string.IsNullOrEmpty(sourceName))
            {
                sourceName = GhostTrain.CleanVisualName(mt.gameObject.name);
            }
            int customIdx = sourceName.IndexOf("_custom_", StringComparison.Ordinal);
            if (customIdx > 0) sourceName = sourceName.Substring(0, customIdx);

            int texVer = mt != null ? mt.texture_version : 0;
            int count = Mathf.Min(dt.Real_wagon_count, dt.wagon.Length);
            string[] descriptors = new string[count];
            WagonTransform[] transforms = new WagonTransform[count];

            for (int i = 0; i < count; i++)
            {
                Rigidbody rb = dt.wagon[i];
                if (rb == null) return null;

                Transform vis = (dt.wagon_parent != null && i < dt.wagon_parent.Length && dt.wagon_parent[i] != null)
                    ? dt.wagon_parent[i].transform
                    : (rb.transform.childCount > 0 ? rb.transform.GetChild(0) : null);

                descriptors[i] = manager != null
                    ? manager.GetOrBuildWagonDescriptor(rb, vis, texVer, sourceName)
                    : GhostTrain.BuildWagonDescriptor(rb, vis, texVer, sourceName);

                transforms[i] = new WagonTransform
                {
                    Cargo = LanManager.GetCargo(rb),
                    Position = rb.transform.position,
                    Rotation = rb.transform.rotation
                };
            }

            return new AiSpawnData
            {
                AiName = aiName,
                StationType = 1,
                IsElectric = dt.is_electric,
                DoorOpenType = dt.door_open_type,
                SvistokSound = dt.svistok_sound ?? "",
                TifonSound = dt.tifon_sound ?? "",
                VisualSnapshot = new PlayerSnapshot
                {
                    TrainName = sourceName,
                    Reversed = dt.reversed,
                    WagonVisualNames = descriptors,
                    Wagons = transforms
                }
            };
        }

        private void ScanScene()
        {
            bool captureInitial = !initialSceneAiScanned;
            initialSceneAiScanned = true;

            DummyTrain[] found = UnityEngine.Object.FindObjectsOfType<DummyTrain>(true);
            for (int i = 0; i < found.Length; i++)
            {
                DummyTrain dt = found[i];
                if (dt == null || string.IsNullOrEmpty(dt.name) || dt.GetComponent<LanAiPuppet>() != null) continue;

                if (captureInitial && !dt.made_from_maintrain && dt.train_id < 200)
                {
                    sceneInitialAiNames.Add(dt.name);
                }

                TrackedAi existing;
                if (byName.TryGetValue(dt.name, out existing))
                {
                    if (existing.Train == dt || existing.DynamicWagons != null) continue;
                    // Reused names must not inherit the previous object's samples or command ID.
                    if (existing.Train != null && existing.Train.isActiveAndEnabled && !existing.Train.train_hidden)
                        continue;
                    list.Remove(existing);
                }

                TrackedAi entry = new TrackedAi { NetworkId = nextAiNetworkId++, Train = dt, Name = dt.name };
                CacheReflectionFields(entry, dt);
                byName[entry.Name] = entry;
                list.Add(entry);
            }
        }

        private static void CacheReflectionFields(TrackedAi entry, DummyTrain dt)
        {
            if (ColliderField != null) entry.CachedCollider = ColliderField.GetValue(dt) as BoxCollider;
            if (DistToMainField != null)
            {
                object val = DistToMainField.GetValue(dt);
                if (val is float) entry.DistToMainLimit = (float)val;
            }
        }
    }
}
