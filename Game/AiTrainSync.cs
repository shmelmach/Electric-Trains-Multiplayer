using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ElectricTrainsLan.Game
{
    public class AiTrainSample
    {
        public string Name;
        public bool Active;
        public bool Collided;
        public bool Headlights;
        public bool InsideLights;
        public float Speed;
        public bool[] WagonCollided;
        public WagonTransform[] Wagons;
    }

    /// <summary>
    /// Host-authoritative synchronization for AI trains (DummyTrain).
    /// </summary>
    public class AiTrainSync
    {
        private class TrackedAi
        {
            public DummyTrain Train;
            public string Name;
            public readonly SnapshotBuffer<AiTrainSample> Buffer = new SnapshotBuffer<AiTrainSample>();
            public bool HasLightState;
            public bool LastHeadlights;
            public bool LastInsideLights;
            public bool LastActive = true;
            public Vector3 LastSentHeadPos;
            public byte LastSentFlags;
            public int LastSentWagons;
            public float LastSentAt;
        }

        private static readonly MethodInfo TurnOffLightsMethod =
            typeof(DummyTrain).GetMethod("TurnOffLights", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ColliderField =
            typeof(DummyTrain).GetField("collider", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo DistToMainField =
            typeof(DummyTrain).GetField("dist_to_main_for_refresh", BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly Dictionary<string, TrackedAi> byName =
            new Dictionary<string, TrackedAi>(StringComparer.Ordinal);
        private readonly List<TrackedAi> list = new List<TrackedAi>();

        private float nextScanAt;
        private float nextFullSyncAt;
        private float lastClientApplyTime;

        public void Clear()
        {
            byName.Clear();
            list.Clear();
            nextScanAt = 0f;
            nextFullSyncAt = 0f;
            lastClientApplyTime = 0f;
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

            List<AiTrainSample> batch = new List<AiTrainSample>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                TrackedAi entry = list[i];
                DummyTrain dt = entry.Train;
                if (dt == null || dt.wagon == null || dt.Real_wagon_count <= 0) continue;

                bool active = dt.enabled && !dt.train_hidden && dt.gameObject.activeInHierarchy;
                byte flags = 0;
                if (active) flags |= 1;
                if (dt.train_collided) flags |= 2;
                if (dt.headlight_status) flags |= 4;
                if (dt.insidelight_status) flags |= 8;

                int count = active ? Mathf.Min(dt.Real_wagon_count, dt.wagon.Length) : 0;
                Vector3 headPos = (active && count > 0 && dt.wagon[0] != null) ? dt.wagon[0].transform.position : Vector3.zero;

                bool moving = active && (dt.speed > 0.01f || (headPos - entry.LastSentHeadPos).sqrMagnitude > 0.0001f);
                bool changed = flags != entry.LastSentFlags || count != entry.LastSentWagons;
                if (!fullSync && !moving && !changed && now - entry.LastSentAt < 0.9f)
                {
                    continue;
                }

                AiTrainSample sample = new AiTrainSample
                {
                    Name = entry.Name,
                    Active = active,
                    Collided = dt.train_collided,
                    Headlights = dt.headlight_status,
                    InsideLights = dt.insidelight_status,
                    Speed = dt.speed
                };

                if (active && count > 0)
                {
                    sample.WagonCollided = new bool[count];
                    sample.Wagons = new WagonTransform[count];
                    int actual = 0;
                    for (int w = 0; w < count; w++)
                    {
                        Rigidbody rb = dt.wagon[w];
                        if (rb == null) break;
                        sample.WagonCollided[actual] = dt.wagon_collided != null && w < dt.wagon_collided.Length && dt.wagon_collided[w];
                        sample.Wagons[actual] = new WagonTransform
                        {
                            Position = rb.transform.position,
                            Rotation = rb.transform.rotation
                        };
                        actual++;
                    }
                    if (actual < count)
                    {
                        Array.Resize(ref sample.WagonCollided, actual);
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

                AiTrainSample prev;
                if (entry.Buffer.TryGetLatest(out prev))
                {
                    int prevCount = prev.Wagons != null ? prev.Wagons.Length : 0;
                    int curCount = sample.Wagons != null ? sample.Wagons.Length : 0;
                    if (prevCount != curCount || prev.Active != sample.Active)
                    {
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
            Camera cam = Camera.main;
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

                Vector3 headPos = alpha > 0f
                    ? Vector3.LerpUnclamped(from.Wagons[0].Position, to.Wagons[0].Position, alpha)
                    : from.Wagons[0].Position;
                dt.pos = headPos;

                bool showVisuals = IsVisibleToLocal(dt, headPos, localTrain, cam);
                float rotAlpha = Mathf.Clamp01(alpha);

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

                    bool localCollided = dt.wagon_collided != null && i < dt.wagon_collided.Length && dt.wagon_collided[i];
                    bool hostCollided = from.WagonCollided != null && i < from.WagonCollided.Length && from.WagonCollided[i];

                    Vector3 pos = alpha > 0f
                        ? Vector3.LerpUnclamped(from.Wagons[i].Position, to.Wagons[i].Position, alpha)
                        : from.Wagons[i].Position;
                    Quaternion rot = alpha > 0f
                        ? Quaternion.Slerp(from.Wagons[i].Rotation, to.Wagons[i].Rotation, rotAlpha)
                        : from.Wagons[i].Rotation;

                    if (dt.wagon_pos != null && i < dt.wagon_pos.Length) dt.wagon_pos[i] = pos;
                    if (dt.wagon_dir != null && i < dt.wagon_dir.Length) dt.wagon_dir[i] = -(rot * Vector3.forward);

                    if (hostCollided && !localCollided)
                    {
                        if (dt.wagon_collided != null && i < dt.wagon_collided.Length) dt.wagon_collided[i] = true;
                        if (dt.wagon_tc != null && i < dt.wagon_tc.Length && dt.wagon_tc[i] != null)
                        {
                            dt.wagon_tc[i].SetCollidedProperties();
                        }
                        localCollided = true;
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
            }
        }

        private void ApplyDiscreteState(TrackedAi entry, AiTrainSample sample)
        {
            DummyTrain dt = entry.Train;
            if (dt == null) return;

            dt.speed = sample.Speed;
            dt.train_collided = sample.Collided;

            if (!sample.Active)
            {
                if (entry.LastActive)
                {
                    entry.LastActive = false;
                    dt.train_hidden = true;
                    SetAiColliderDisabled(dt);
                    if (dt.wagon_parent != null)
                    {
                        int count = Mathf.Min(dt.Real_wagon_count, dt.wagon_parent.Length);
                        for (int i = 0; i < count; i++)
                        {
                            if (dt.wagon_parent[i] != null) dt.wagon_parent[i].SetActive(false);
                        }
                    }
                    if (dt.headlight_status && TurnOffLightsMethod != null) TurnOffLightsMethod.Invoke(dt, null);
                    dt.TurnOnOffInsideLights(false);
                    entry.HasLightState = false;
                }
                return;
            }

            if (!entry.LastActive)
            {
                entry.LastActive = true;
                dt.train_hidden = false;
                dt.enabled = true;
            }

            SetAiColliderDisabled(dt);

            if (!entry.HasLightState || entry.LastHeadlights != sample.Headlights)
            {
                entry.LastHeadlights = sample.Headlights;
                if (sample.Headlights) dt.TurnOnLights();
                else if (TurnOffLightsMethod != null) TurnOffLightsMethod.Invoke(dt, null);
            }

            if (!entry.HasLightState || entry.LastInsideLights != sample.InsideLights)
            {
                entry.LastInsideLights = sample.InsideLights;
                dt.TurnOnOffInsideLights(sample.InsideLights);
            }

            entry.HasLightState = true;
        }

        private static void SetAiColliderDisabled(DummyTrain dt)
        {
            if (ColliderField == null || dt == null) return;
            BoxCollider col = ColliderField.GetValue(dt) as BoxCollider;
            if (col != null && col.enabled) col.enabled = false;
        }

        private static bool IsVisibleToLocal(DummyTrain dt, Vector3 headPos, MainTrain localTrain, Camera cam)
        {
            float baseLimit = 1440000f;
            if (DistToMainField != null)
            {
                object val = DistToMainField.GetValue(dt);
                if (val is float) baseLimit = (float)val;
            }

            if (localTrain != null && localTrain.wagon != null && localTrain.wagon.Length > 0 && localTrain.wagon[0] != null)
            {
                if ((localTrain.wagon[0].position - headPos).sqrMagnitude <= baseLimit + localTrain.lenghtSqr) return true;
            }

            return cam != null && (cam.transform.position - headPos).sqrMagnitude <= baseLimit;
        }

        private void ScanScene()
        {
            DummyTrain[] found = UnityEngine.Object.FindObjectsOfType<DummyTrain>(true);
            for (int i = 0; i < found.Length; i++)
            {
                DummyTrain dt = found[i];
                if (dt == null || string.IsNullOrEmpty(dt.name)) continue;
                TrackedAi existing;
                if (byName.TryGetValue(dt.name, out existing))
                {
                    existing.Train = dt;
                    continue;
                }

                TrackedAi entry = new TrackedAi { Train = dt, Name = dt.name };
                byName[entry.Name] = entry;
                list.Add(entry);
            }
        }
    }
}
