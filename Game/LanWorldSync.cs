using System.Collections.Generic;
using System.IO;
using ElectricTrainsLan.Game;
using ElectricTrainsLan.Net;
using UnityEngine;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        private readonly Dictionary<Transform, Train_Wheel[]> wheelCache = new Dictionary<Transform, Train_Wheel[]>();
        private int turntableTarget = -1;
        private bool applyingTurntable;

        private Quaternion[] CaptureWheels(Transform visual)
        {
            if (!wheelCache.TryGetValue(visual, out var wheels))
                wheelCache[visual] = wheels = visual.GetComponentsInChildren<Train_Wheel>(true);
            if (wheels.Length == 0) return null;
            var rotations = new Quaternion[Mathf.Min(64, wheels.Length)];
            for (int i = 0; i < rotations.Length; i++)
                rotations[i] = wheels[i] != null ? wheels[i].transform.localRotation : Quaternion.identity;
            return rotations;
        }

        // Zero means no selectable cargo. Bit 2 distinguishes an empty car.
        internal static byte GetCargo(Rigidbody body)
        {
            if (body == null || body.transform.childCount == 0) return 0;
            string name = body.name;
            if (!name.Contains("vagon_platforma") && !name.Contains("vagon_lesovoz")) return 0;
            Transform visual = body.transform.GetChild(0);
            if (visual.childCount < 2) return 0;
            return (byte)(4 | (visual.GetChild(0).gameObject.activeSelf ? 1 : 0) |
                              (visual.GetChild(1).gameObject.activeSelf ? 2 : 0));
        }

        internal static void ApplyCargo(Transform visual, byte cargo)
        {
            if ((cargo & 4) == 0 || visual.childCount < 2) return;
            for (int i = 0; i < 2; i++)
            {
                GameObject child = visual.GetChild(i).gameObject;
                bool visible = (cargo & (1 << i)) != 0;
                if (child.activeSelf != visible) child.SetActive(visible);
            }
        }

        private IEnumerable<Rigidbody> SceneCargoBodies()
        {
            var ctrl = controls.CTRL;
            var scene = ctrl != null ? GetSceneTrains(ctrl) : null;
            if (scene == null) yield break;
            foreach (var go in scene)
            {
                var ft = go != null ? go.GetComponent<FreeTrain>() : null;
                if (ft == null || !ft.isActiveAndEnabled || ft.base_train || ft.wagon == null ||
                    hiddenSceneFreeTrains.Contains(ft)) continue;
                for (int i = 0; i < ft.Real_wagon_count && i < ft.wagon.Length; i++)
                    if (GetCargo(ft.wagon[i]) != 0 && !IsOwnedWagon(ft.wagon[i])) yield return ft.wagon[i];
            }
        }

        private void SendSceneCargo()
        {
            var bodies = new List<Rigidbody>(SceneCargoBodies());
            if (bodies.Count == 0) return;
            BroadcastToReady(Protocol.Build(Protocol.MsgSceneCargo, w =>
            {
                w.Write(bodies.Count);
                foreach (var body in bodies)
                {
                    WriteVector3(w, body.transform.GetChild(0).position);
                    w.Write(GetCargo(body));
                }
            }), -1);
        }

        private void ReceiveSceneCargo(BinaryReader reader)
        {
            var bodies = new List<Rigidbody>(SceneCargoBodies());
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Vector3 pos = ReadVector3(reader);
                byte cargo = reader.ReadByte();
                foreach (var body in bodies)
                {
                    Transform visual = body.transform.GetChild(0);
                    if ((visual.position - pos).sqrMagnitude > 1f) continue;
                    ApplyCargo(visual, cargo);
                    break;
                }
            }
        }

        internal bool AllowTurntable(float increment)
        {
            if (Mode != LanMode.Client || applyingTurntable) return true;
            client?.Send(Protocol.Build(Protocol.MsgTurntable, w => w.Write(increment > 0f ? 1 : -1)));
            return false;
        }

        // Capture before the game reverses or repositions cars, send only on successful coupling.
        private static byte[] CouplingPacket(Vector3[] positions)
        {
            return Protocol.Build(Protocol.MsgCoupled, w =>
            {
                w.Write((ushort)positions.Length);
                foreach (var position in positions) WriteVector3(w, position);
            });
        }

        internal void SendCoupling(Vector3[] positions)
        {
            Jobs?.SearchPickedUp();
            ForceLocalSync();
            if (Mode == LanMode.Host) BroadcastToReady(CouplingPacket(positions), -1);
            else client?.Send(CouplingPacket(positions));
        }

        private void ReceiveCoupling(BinaryReader reader, int sender)
        {
            int count = reader.ReadUInt16();
            if (count < 1 || count > Protocol.MaxWagons) return;
            var positions = new Vector3[count];
            var snapshot = new PlayerSnapshot { Wagons = new WagonTransform[count] };
            for (int i = 0; i < count; i++)
                snapshot.Wagons[i].Position = positions[i] = ReadVector3(reader);
            // Mission wagons are retired by the host's confirmed assignment
            // update, never by a position-only packet from another train.
            TryHideUntouchedSceneDuplicate(snapshot);
            if (Mode == LanMode.Host) BroadcastToReady(CouplingPacket(positions), sender);
        }

        internal void SyncTurntable(bool force)
        {
            var rs = rotation_switch.RS;
            if (rs == null || !rs.isActiveAndEnabled || rs.angles == null || rs.angles.Count < 2) return;
            int n = rs.angles.Count;
            if (Mode == LanMode.Host)
            {
                if (!force && turntableTarget == rs.curAngleIndex) return;
                turntableTarget = rs.curAngleIndex;
                BroadcastToReady(Protocol.Build(Protocol.MsgTurntable, w => w.Write(turntableTarget)), -1);
                return;
            }
            if (turntableTarget < 0 || turntableTarget >= n || rs.curAngleIndex == turntableTarget) return;
            int diff = (turntableTarget - rs.curAngleIndex + n) % n;
            if (rs.is_rotating && diff != 1 && diff != n - 1) return;
            // Use the native coroutine so track connections and local rolling stock move together.
            applyingTurntable = true;
            try { rs.Rotate_To_Next_Line_Start(diff <= n / 2 ? 1f : -1f); }
            finally { applyingTurntable = false; }
        }

        internal void ReportWork(TrackRoughnessObj obj, Vector3 a, Vector3 b, int finder)
        {
            if (Mode != LanMode.Client || client == null) return;
            client.Send(Protocol.Build(Protocol.MsgRoughnessWork, w =>
            {
                w.Write(obj.objNum);
                w.Write(obj.pointStart);
                w.Write(obj.pointEnd);
                w.Write(finder);
                WriteVector3(w, a);
                WriteVector3(w, b);
            }));
        }

        private void ReceiveWork(BinaryReader r)
        {
            int idx = r.ReadInt32(), start = r.ReadInt32(), end = r.ReadInt32(), finder = r.ReadInt32();
            var pool = TrackRoughness.TR != null ? TrackRoughness.TR.trackRoughnessPool : null;
            if (pool == null || idx < 0 || idx >= pool.Length) return;
            var obj = pool[idx];
            if (obj == null || !obj.gameObject.activeSelf || obj.pointStart != start || obj.pointEnd != end) return;
            Vector3 a = ReadVector3(r), b = ReadVector3(r);
            if (finder == -1) obj.GrindPoints(a, b);
            else if (finder >= 0 && finder <= 2 && b.x > 0f && b.x <= 50f) obj.SetPointsToFound(a, b.x, finder);
        }

        private static int RoughnessHash(TrackRoughnessObjData data)
        {
            unchecked
            {
                int hash = data.pointStart * 397 ^ data.pointEnd;
                hash = hash * 31 + data.roughnessLevel.GetHashCode();
                hash = hash * 31 + data.speedLimit;
                hash = hash * 31 + (data.line_enabled ? 1 : 0) + (data.showOnMap ? 2 : 0) +
                    (data.fullyFound ? 4 : 0) + (data.grindStarted ? 8 : 0);
                for (int i = 0; i < data.pointsCountInLine; i++)
                {
                    hash = hash * 31 + (data.pointsFound[i] ? 1 : 0);
                    hash = hash * 31 + data.pointsNoise[i].GetHashCode();
                }
                return hash;
            }
        }
    }
}
