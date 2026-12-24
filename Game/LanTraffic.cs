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

        private static int PeerStart(int player) => PeerBase + player * 256;

        private static int[][] TrafficTables(PathAnalizer pa) =>
            new[] { pa.blocks, pa.paths, pa.blocks_reserve, pa.paths_reserve };

        private static void ClearTraffic(int player = -1)
        {
            var pa = PathAnalizer.PA;
            if (pa == null) return;
            int first = player < 0 ? PeerBase : PeerStart(player);
            int end = player < 0 ? TrafficEnd : first + 256;
            foreach (var table in TrafficTables(pa))
            {
                if (table == null) continue;
                for (int i = 0; i < table.Length; i++)
                    if (table[i] >= first && table[i] < end) table[i] = -1;
            }
        }

        private void SyncTraffic(float now, MainTrain active)
        {
            if (now < nextTrafficAt || LocalPlayerId < 0) return;
            nextTrafficAt = now + 0.15f;
            var pa = PathAnalizer.PA;
            if (pa == null || pa.blocks == null || pa.paths == null ||
                pa.blocks_reserve == null || pa.paths_reserve == null) return;
            bool host = Mode == LanMode.Host;
            if (host && Players.Count < 2) return;

            trafficIds.Clear();
            if (host) aiSync?.CollectTrafficIds(trafficIds);
            foreach (var pair in assignedSlots)
            {
                if (pair.Key == null || !activeSentSlots.Contains(pair.Value)) continue;
                if (pair.Key is MainTrain mt)
                {
                    trafficIds[mt.train_id] = pair.Value;
                    if (mt.freetrainMirror != null && mt.freetrainMirror.enabled)
                        trafficIds[mt.freetrainMirror.train_id] = pair.Value;
                }
                else if (pair.Key is FreeTrain ft) trafficIds[ft.train_id] = pair.Value;
            }
            if (active != null) trafficIds[active.train_id] = 0;

            // Send only occupied cells. Include reservations even when an AI train
            // is stationary and no transform packet is due.
            var packet = Protocol.Build(Protocol.MsgTraffic, writer =>
            {
                foreach (var table in TrafficTables(pa))
                {
                    for (int i = 0; i < table.Length; i++)
                    {
                        int id = table[i];
                        if (id < 0 || id == pa.blocker_id) continue;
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
