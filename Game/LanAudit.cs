using System.Collections.Generic;
using System.IO;
using ElectricTrainsLan.Game;
using ElectricTrainsLan.Net;
using UnityEngine;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        private readonly Dictionary<byte, PlayerSnapshot> sentSnapshots = new Dictionary<byte, PlayerSnapshot>();
        private float nextAuditAt, nextRepairAt;

        internal PlayerSnapshot ActiveTrain(int playerId)
        {
            if (playerId == LocalPlayerId)
                return sentSnapshots.TryGetValue(0, out var local) ? local : null;
            return ghosts.TryGetGhost(playerId, 0, out var ghost) && ghost.TryGetLatest(out var state)
                ? state : null;
        }

        private void ResetAudits()
        {
            sentSnapshots.Clear();
            nextAuditAt = nextRepairAt = 0f;
        }

        private void ForceLocalSync()
        {
            nextSnapshotAt = nextParkedAt = nextTrafficAt = nextAuditAt = 0f;
        }

        private void AuditSession(float now)
        {
            if (now < nextAuditAt || !IsLevelReady || LocalPlayerId < 0) return;
            nextAuditAt = now + 4f;
            if (Mode == LanMode.Host && Players.Count == 1) return;
            if (sentSnapshots.ContainsKey(0))
                SendToSession(Protocol.Audit(LocalPlayerId, sentSnapshots.Values));
            if (Mode == LanMode.Host)
                BroadcastToReady(aiSync.DynamicInventory(), -1);
        }

        private void ReceiveAudit(BinaryReader reader, int sender)
        {
            if (!IsLevelReady) return;
            int owner = reader.ReadInt32();
            if (sender >= 0) owner = sender;
            var player = FindPlayer(owner);
            if (player == null || !player.Ready || owner == LocalPlayerId) return;
            var checks = Protocol.ReadAudit(reader);
            var obsolete = new List<byte>();
            foreach (var snapshot in ghosts.LatestStates())
                if (snapshot.PlayerId == owner && !checks.ContainsKey(snapshot.TrainSlot))
                    obsolete.Add(snapshot.TrainSlot);
            foreach (byte slot in obsolete)
            {
                ghosts.RemoveSlot(owner, slot);
                ClearTraffic(owner, slot);
                if (sender >= 0) BroadcastToReady(Protocol.RemoveSlot(owner, slot), owner);
            }

            bool drift = false;
            foreach (var pair in checks)
            {
                if (ghosts.TryGetGhost(owner, pair.Key, out var ghost) &&
                    ghost.TryGetLatest(out var state) && pair.Value.Matches(state, ghost.WagonCount)) continue;
                // Discard this train's interpolation history only. Future states
                // must never drive an old consist across the map to a new position.
                ghosts.RemoveSlot(owner, pair.Key);
                drift = true;
            }
            if (sender < 0)
            {
                if (drift) RequestRepair();
                return;
            }

            if (drift)
            {
                if (Time.realtimeSinceStartup - player.LastAuditRequest >= 3f)
                {
                    player.LastAuditRequest = Time.realtimeSinceStartup;
                    SendToPlayer(owner, Protocol.Build(Protocol.MsgResync, null));
                }
                return;
            }
            // Relay only after checking against the host's own copy, using the
            // authenticated owner and the actual states accepted by the host.
            var states = new List<PlayerSnapshot>();
            foreach (var snapshot in ghosts.LatestStates())
                if (snapshot.PlayerId == owner) states.Add(snapshot);
            BroadcastToReady(Protocol.Audit(owner, states), owner);
        }

        private void RequestRepair()
        {
            float now = Time.realtimeSinceStartup;
            if (now < nextRepairAt || !IsLevelReady || Reconnecting) return;
            nextRepairAt = now + 3f;
            client?.Send(Protocol.Build(Protocol.MsgResync, null));
            SetStatus("Обнаружена рассинхронизация. Обновляем составы…");
        }

        private void RepairClient(LanPlayer player, bool joining = false)
        {
            float now = Time.realtimeSinceStartup;
            if (!joining && now - player.LastRepairAt < 3f) return;
            player.LastRepairAt = now;
            ForceLocalSync();
            Jobs.Send(player.Id);
            nextFullSwitchAt = nextSwitchSyncAt = nextTimeSyncAt = 0f;
            SyncTargetsHost(controls.CTRL, true);
            SyncRoadEventsHost(true);
            SyncTurntable(true);
            SendSceneCargo();
            foreach (var spawn in aiSync.GetAllDynamicSpawns())
                SendToPlayer(player.Id, Protocol.AiSpawn(spawn));
            SendToPlayer(player.Id, aiSync.DynamicInventory());

            // Exceptional full frames bypass the lossy snapshot queue. Include
            // reserved players too, since they cannot send fresh positions.
            foreach (var snapshot in sentSnapshots.Values)
                SendToPlayer(player.Id, Protocol.RepairState(snapshot));
            foreach (var snapshot in ghosts.LatestStates())
                if (snapshot.PlayerId != player.Id)
                    SendToPlayer(player.Id, Protocol.RepairState(snapshot));
        }
    }
}
