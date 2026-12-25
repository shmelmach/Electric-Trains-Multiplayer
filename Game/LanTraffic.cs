using System.Collections.Generic;
using System.IO;
using ElectricTrainsLan.Net;
using UnityEngine;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        // The game uses 0 for the main train. Keep peers and host traffic separate
        // from native IDs, including the station blocker and loaded AI trains.
        private const int PeerBase = 1000000;
        private const int HostBase = 100000000;
        private const int TrafficEnd = HostBase + PeerBase;
        private readonly Dictionary<int, int> trafficIds = new Dictionary<int, int>();
        private static readonly System.Reflection.FieldInfo ReservedField =
            HarmonyLib.AccessTools.Field(typeof(MainTrain), "reserved");
        private bool hasTraffic;
        private float nextTrafficAt;
        private float nextFullSwitchAt;
        private float nextTrackAudit;
        private readonly HashSet<int> checkedOwners = new HashSet<int>();
        private readonly HashSet<int> checkedAiRoutes = new HashSet<int>();
        private static readonly System.Reflection.FieldInfo AiFollowsRoute =
            HarmonyLib.AccessTools.Field(typeof(DummyTrain), "going_by_route");
        private static readonly System.Reflection.FieldInfo AiReservedPoint =
            HarmonyLib.AccessTools.Field(typeof(DummyTrain), "reserved_point");
        private static readonly System.Reflection.FieldInfo AiEarlyPoint =
            HarmonyLib.AccessTools.Field(typeof(DummyTrain), "early_reserved_point");
        private readonly HashSet<(int owner, int table, int index)> occupiedTrack =
            new HashSet<(int, int, int)>();
        private HashSet<(int owner, int table, int index)> unconfirmedTrack = new HashSet<(int, int, int)>();
        private HashSet<(int owner, int table, int index)> nextUnconfirmedTrack = new HashSet<(int, int, int)>();

        private static int PeerStart(int player) => PeerBase + player * 256;

        private static int[][] TrafficTables(PathAnalizer pa) =>
            new[] { pa.blocks, pa.paths, pa.blocks_reserve, pa.paths_reserve };

        private static void ClearTraffic(int player = -1, int slot = -1)
        {
            var pa = PathAnalizer.PA;
            if (pa == null) return;
            int first = player < 0 ? PeerBase : PeerStart(player) + Mathf.Max(0, slot);
            int end = player < 0 ? TrafficEnd : first + (slot < 0 ? 256 : 1);
            foreach (var table in TrafficTables(pa))
            {
                if (table == null) continue;
                for (int i = 0; i < table.Length; i++)
                    if (table[i] >= first && table[i] < end) table[i] = -1;
            }
        }

        private void TrackPoint(PathAnalizer pa, int owner, int point, int table = 0)
        {
            if (point < 0 || point >= pa.points_block.Length || point >= pa.points_path.Length) return;
            int block = pa.points_block[point], path = pa.points_path[point];
            if (block >= 0) occupiedTrack.Add((owner, table, block));
            if (path >= 0) occupiedTrack.Add((owner, table + 1, path));
        }

        // Match the native train's circular history from the nose to the last axle.
        // On a switch, walking the current switch settings backwards can follow another train's route.
        internal void TrackConsist(PathAnalizer pa, int owner, int cur, int[] history, int head, int tail,
            TrainCollisionMain[] wagons, int count)
        {
            if (owner < 0 || owner == pa.blocker_id || owner >= PeerBase || history == null ||
                head < 0 || head >= history.Length || tail < 0 || tail >= history.Length ||
                cur < 0 || cur >= pa.points.Length || count <= 0 || wagons == null || wagons.Length < count) return;
            TrackPoint(pa, owner, cur);
            for (int i = head; ; i = i == 0 ? history.Length - 1 : i - 1)
            {
                if (history[i] < 0 || history[i] >= pa.points.Length) return;
                TrackPoint(pa, owner, history[i]);
                if (i == tail) break;
            }
            for (int i = 0; i < count; i++)
            {
                if (wagons[i] == null) return;
                TrackPoint(pa, owner, wagons[i].pathPoint);
            }
            checkedOwners.Add(owner);
        }

        internal void TrackAiRoute(PathAnalizer pa, DummyTrain train)
        {
            // Scripted routes can legitimately reserve several blocks far in advance.
            int id = train.train_id;
            if (!checkedOwners.Contains(id) || !(AiFollowsRoute?.GetValue(train) is false) ||
                !(AiReservedPoint?.GetValue(train) is int reserved) ||
                !(AiEarlyPoint?.GetValue(train) is int early)) return;
            checkedAiRoutes.Add(id);
            TrackPoint(pa, id, train.next_block_point, 2);
            TrackPoint(pa, id, train.next_next_block_point, 2);
            TrackPoint(pa, id, reserved, 2);
            TrackPoint(pa, id, early, 2);
        }

        private void TrackParked(PathAnalizer pa, FreeTrain ft)
        {
            if (ft != null && ft.isActiveAndEnabled && !ft.train_collided)
                TrackConsist(pa, ft.train_id, ft.cur, ft.points_passed, ft.points_passed_cur,
                    ft.sec_point, ft.wagon_tc, ft.Real_wagon_count);
        }

        private void ReleaseVacatedTrack(PathAnalizer pa)
        {
            // Require two independent checks. Don't clear station blockers, mission reservations,
            // untracked trains, crashed wagons or network owners on the basis of local geometry.
            nextUnconfirmedTrack.Clear();
            var tables = TrafficTables(pa);
            for (int t = 0; t < tables.Length; t++)
            {
                int[] cells = tables[t];
                var owners = t < 2 ? checkedOwners : checkedAiRoutes;
                for (int index = 0; index < cells.Length; index++)
                {
                    int owner = cells[index];
                    if (owner < 0 || !owners.Contains(owner)) continue;
                    var cell = (owner, t, index);
                    if (occupiedTrack.Contains(cell)) continue;
                    if (unconfirmedTrack.Contains(cell)) cells[index] = -1;
                    else nextUnconfirmedTrack.Add(cell);
                }
            }
            (unconfirmedTrack, nextUnconfirmedTrack) = (nextUnconfirmedTrack, unconfirmedTrack);
        }

        private static bool IsNextReservation(PathAnalizer pa, MainTrain active, int table, int index)
        {
            if (active == null || active.train_collided || active.speed_sign < 0 ||
                active.speed < 0.5f || !(ReservedField?.GetValue(active) is true)) return false;
            int next = active.next_block_point;
            if (next != active.last_reserved_next_block_point || next < 0 || next >= pa.points.Length) return false;
            return (table == 2 ? pa.points_block[next] : pa.points_path[next]) == index;
        }

        private void SyncTraffic(float now, MainTrain active)
        {
            if (now < nextTrafficAt || LocalPlayerId < 0) return;
            nextTrafficAt = now + 0.15f;
            var pa = PathAnalizer.PA;
            if (pa == null || pa.blocks == null || pa.paths == null ||
                pa.blocks_reserve == null || pa.paths_reserve == null) return;
            bool host = Mode == LanMode.Host;
            bool audit = now >= nextTrackAudit;
            if (audit)
            {
                nextTrackAudit = now + 0.9f;
                checkedOwners.Clear();
                checkedAiRoutes.Clear();
                occupiedTrack.Clear();
                if (active != null && active.isActiveAndEnabled && !active.train_collided)
                    TrackConsist(pa, active.train_id, active.cur, active.points_passed, active.points_passed_cur,
                        active.sec_point, active.wagon_tc, active.Real_wagon_count);
            }
            trafficIds.Clear();
            if (host) aiSync?.CollectTrafficIds(trafficIds, audit ? this : null, pa);
            foreach (var pair in assignedSlots)
            {
                if (pair.Key == null || !activeSentSlots.Contains(pair.Value)) continue;
                if (pair.Key is MainTrain mt)
                {
                    trafficIds[mt.train_id] = pair.Value;
                    if (mt.freetrainMirror != null && mt.freetrainMirror.enabled)
                    {
                        trafficIds[mt.freetrainMirror.train_id] = pair.Value;
                        if (audit) TrackParked(pa, mt.freetrainMirror);
                    }
                }
                else if (pair.Key is FreeTrain ft)
                {
                    trafficIds[ft.train_id] = pair.Value;
                    if (audit) TrackParked(pa, ft);
                }
            }
            if (active != null) trafficIds[active.train_id] = 0;
            if (audit) ReleaseVacatedTrack(pa);
            if (host && Players.Count < 2) return;

            // Send only occupied cells. Include reservations even when an AI train
            // is stationary and no transform packet is due.
            var packet = Protocol.Build(Protocol.MsgTraffic, writer =>
            {
                var tables = TrafficTables(pa);
                for (int t = 0; t < tables.Length; t++)
                {
                    var table = tables[t];
                    for (int i = 0; i < table.Length; i++)
                    {
                        int id = table[i];
                        if (id < 0 || id == pa.blocker_id) continue;
                        // Task destinations are already reserved by the host. A client
                        // may request only its active train's immediate movement authority.
                        if (!host && t >= 2 && (active == null || id != active.train_id ||
                            !IsNextReservation(pa, active, t, i))) continue;
                        int wire;
                        if (host && id >= PeerBase && id < HostBase) wire = id;
                        else if (id < PeerBase && trafficIds.TryGetValue(id, out int slot))
                            wire = host ? HostBase + id : slot;
                        else continue;
                        writer.Write(i);
                        writer.Write(wire);
                    }
                    writer.Write(-1);
                }
            });
            if (host) BroadcastToReady(packet, -1);
            else client?.Send(packet);
        }

        private void ReceiveTraffic(BinaryReader reader, int sender)
        {
            var pa = PathAnalizer.PA;
            if (!levelReady || pa == null) return;
            bool host = Mode == LanMode.Host;
            int local = PeerStart(LocalPlayerId);
            var tables = TrafficTables(pa);
            var updates = new List<(int table, int index, int owner)>();
            for (int t = 0; t < tables.Length; t++)
            {
                if (tables[t] == null) return;
                int previous = -1;
                while (true)
                {
                    int i = reader.ReadInt32();
                    if (i == -1) break;
                    if (i <= previous || i >= tables[t].Length) throw new InvalidDataException("Track index");
                    previous = i;
                    int id = reader.ReadInt32();
                    if (host)
                    {
                        if (id < 0 || id > 250) throw new InvalidDataException("Train slot");
                        if (t >= 2 && id != 0) continue;
                        id += PeerStart(sender);
                    }
                    else
                    {
                        if (id < PeerBase || id >= TrafficEnd) throw new InvalidDataException("Track owner");
                        if (id >= local && id < local + 256) continue;
                    }
                    updates.Add((t, i, id));
                }
            }

            // A real train takes precedence over a competing reservation. The host
            // arbitrates conflicting requests, and never overwrites local occupancy.
            hasTraffic = true;
            ClearTraffic(host ? sender : -1);
            foreach (var update in updates)
            {
                var table = tables[update.table];
                int index = update.index;
                int occupied = update.table % 2;
                if (tables[occupied][index] != -1) continue;
                int[] reservations = tables[occupied + 2];
                int previous = reservations[index];
                if (previous != -1 && previous != update.owner)
                {
                    if (host || controls.CTRL == null || controls.CTRL.train == null ||
                        previous != controls.CTRL.train.train_id) continue;
                    // Let the client request the route again when the host releases it.
                    ReservedField?.SetValue(controls.CTRL.train, false);
                    reservations[index] = -1;
                }
                table[index] = update.owner;
            }
        }
    }
}
