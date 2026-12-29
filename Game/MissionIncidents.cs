using System.Collections;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;
using ElectricTrainsLan.Net;
using Stop = ElectricTrainsLan.Game.MissionRoutes.Stop;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        private static readonly System.Reflection.FieldInfo WireField =
            AccessTools.Field(typeof(OverheadWireDamage), "OverheadWireDamagePool");
        private static readonly System.Reflection.MethodInfo SetWire =
            AccessTools.Method(typeof(OverheadWireDamage), "SetOverheadWireDamage");
        private static OverheadWireDamageObj[] Wires => OverheadWireDamage.OWD == null ? null :
            WireField?.GetValue(OverheadWireDamage.OWD) as OverheadWireDamageObj[];
        private readonly HashSet<int> clientWires = new HashSet<int>();

        private static void WriteWires(BinaryWriter writer, OverheadWireDamageObj[] pool)
        {
            int count = 0;
            if (pool != null)
                foreach (var o in pool) if (o != null && o.gameObject.activeSelf) count++;
            writer.Write((ushort)count);
            if (count == 0) return;
            for (int i = 0; i < pool.Length; i++)
            {
                var o = pool[i];
                if (o == null || !o.gameObject.activeSelf) continue;
                writer.Write((ushort)i);
                writer.Write(o.point);
                WriteVector3(writer, o.pos);
                writer.Write(o.distToSet);
            }
        }

        private void ReadWires(BinaryReader reader)
        {
            var pool = Wires;
            var wire = OverheadWireDamage.OWD;
            clientWires.Clear();
            int count = reader.ReadUInt16();
            for (int n = 0; n < count; n++)
            {
                int i = reader.ReadUInt16(), point = reader.ReadInt32();
                Vector3 pos = ReadVector3(reader);
                float distance = reader.ReadSingle();
                if (pool == null || i >= pool.Length || pool[i] == null || SetWire == null ||
                    point < 0 || point >= PathAnalizer.PA.points.Length || !(distance > 0 && distance < 10000)) continue;
                clientWires.Add(i);
                var o = pool[i];
                if (o.gameObject.activeSelf && o.point == point && (o.pos - pos).sqrMagnitude < 1f) continue;
                if (o.gameObject.activeSelf) wire.RemoveOverheadWireDamage(i, false);
                wire.StartCoroutine((IEnumerator)SetWire.Invoke(wire, new object[] { i, point, pos, distance, true }));
            }
            if (pool == null || SetWire == null) return;
            for (int i = 0; i < pool.Length; i++)
                if (!clientWires.Contains(i) && pool[i] != null && pool[i].gameObject.activeSelf)
                    wire.RemoveOverheadWireDamage(i, false);
        }

        private void CheckWireRepairs()
        {
            if (clientWires.Count == 0) return;
            var pool = Wires;
            if (pool == null) return;
            clientWires.RemoveWhere(i =>
            {
                if (i >= pool.Length || pool[i] == null) return true;
                if (pool[i].gameObject.activeSelf) return false;
                client.Send(Protocol.RoadEventAction(4, (ushort)i));
                return true;
            });
        }

        internal sealed partial class Dispatch
        {
            private TrackDamageObj railFault;
            private OverheadWireDamageObj wireFault;
            private int faultPoint, faultSlot;
            private float faultTime;
            private bool skipped;

            internal bool SkipStop(int station)
            {
                if (lan.Mode != LanMode.Host || Current != Event.Cancelled || skipped ||
                    duties.Count == 0 || duties[0].From.Number != station) return false;
                skipped = true;
                Message("Отменена остановка поезда ИИ • ст. " + station + " • работает резервный рейс");
                return true;
            }

            // Native damage coroutines walk the track in both directions. Never
            // start one on an end cap where that walk cannot reach its exit.
            private static bool SafeSpan(PathAnalizer pa, int point, bool wire)
            {
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    float distance = 0;
                    int signals = 0, cur = point;
                    for (int n = 0; n < 2048 && (distance <= 1500 || (!wire && signals < 2)); n++)
                    {
                        if (pa.station_border[cur] == -10) return false;
                        int next = pa.get_next_point_without_switches_state(cur, sign);
                        if (next < 0 || next >= pa.points.Length || cur == next) return false;
                        distance += Vector3.Distance(pa.points[cur], pa.points[next]);
                        if (pa.semaphore[next] != -1) signals++;
                        cur = next;
                    }
                    if (distance <= 1500 || (!wire && signals < 2)) return false;
                }
                return true;
            }

            private void AddFault(Stop stop, bool wire)
            {
                var pa = PathAnalizer.PA;
                int point = (stop.Low + stop.High) / 2;
                if (!SafeSpan(pa, point, wire)) return;
                if (wire)
                {
                    var pool = Wires;
                    if (pool == null) return;
                    int i = System.Array.FindIndex(pool, o => o != null && !o.gameObject.activeSelf);
                    if (i < 0) return;
                    OverheadWireDamage.OWD.GenerateOverheadWireDamage(point, 0f);
                    wireFault = pool[i];
                    faultSlot = i;
                    faultTime = wireFault.timer;
                }
                else
                {
                    if (TrackDamage.TD == null || !(TdPoolField?.GetValue(TrackDamage.TD) is TrackDamageObj[] pool)) return;
                    int i = System.Array.FindIndex(pool, o => o != null && !o.gameObject.activeSelf);
                    if (i < 0) return;
                    TrackDamage.TD.GenerateTrackDamage(point, .5f);
                    railFault = pool[i];
                    faultSlot = i;
                    faultTime = railFault.timer;
                }
                faultPoint = point;
                lan.SyncRoadEventsHost(true);
            }

            private void ClearFault()
            {
                if (wireFault != null && wireFault.gameObject.activeSelf && wireFault.point == faultPoint &&
                    wireFault.timer == faultTime && OverheadWireDamage.OWD != null && Wires?[faultSlot] == wireFault)
                    OverheadWireDamage.OWD.RemoveOverheadWireDamage(faultSlot, false);
                if (railFault != null && railFault.gameObject.activeSelf && railFault.point == faultPoint &&
                    railFault.timer == faultTime && TrackDamage.TD != null &&
                    (TdPoolField?.GetValue(TrackDamage.TD) as TrackDamageObj[])?[faultSlot] == railFault)
                    TrackDamage.TD.RemoveTrackDamage(faultSlot, false);
                wireFault = null;
                railFault = null;
            }
        }
    }
}
