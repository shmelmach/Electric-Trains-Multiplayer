using System;
using System.IO;
using System.Threading.Tasks;
using ElectricTrainsLan.Net;
using UnityEngine;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        private const float TimeoutSeconds = 10f;
        private const float ReservationSeconds = 60f;
        private string resumeKey;
        private float lastHostPacketAt;
        private float reconnectUntil;
        private float nextAttempt;
        private float beforeReconnectScale;
        private Task<NetClient> connecting;
        public bool Reconnecting => reconnectUntil > 0f;
        internal float RetrySeconds => Mathf.Max(0f, reconnectUntil - Time.realtimeSinceStartup);
        internal float HostSilence => Time.realtimeSinceStartup - lastHostPacketAt;

        private void SendToPlayer(int id, byte[] payload)
        {
            var player = FindPlayer(id);
            if (player != null && !player.IsHost && player.Ready && !player.Away)
                server.Send(player.SocketId, payload);
        }

        private static void RejectSocket(NetServer s, int socket, string reason)
        {
            s.Send(socket, Protocol.Error(reason));
            s.Disconnect(socket, true);
        }

        private void AcceptHello(NetServer s, int socket, byte[] payload)
        {
            var connection = s.GetClient(socket);
            if (connection == null || !connection.Alive || connection.HelloReceived) return;
            using var reader = Protocol.Open(payload);
            string name, key;
            int span, loadId;
            bool electric;
            byte power;
            try
            {
                if (reader.ReadByte() != Protocol.Version)
                {
                    RejectSocket(s, socket, "Сетевые протоколы не совпадают. Установите одну сборку LAN-мода у всех игроков.");
                    return;
                }
                name = Protocol.SafeName(reader.ReadString());
                span = reader.ReadUInt16();
                electric = reader.ReadBoolean();
                power = reader.ReadByte();
                key = reader.ReadString();
                loadId = reader.ReadInt32();
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException || ex is ArgumentException)
            {
                s.Disconnect(socket);
                return;
            }

            float now = Time.realtimeSinceStartup;
            bool resumed = key.Length != 0;
            LanPlayer player;
            if (resumed)
            {
                player = Players.Find(p => !p.IsHost && p.ResumeKey == key);
                if (player == null || !levelReady || player.Load != LanPlayer.LoadState.Sent ||
                    player.LoadId != loadId || (player.Away && now >= player.AwayUntil))
                {
                    RejectSocket(s, socket, "Вернуться в поезд нельзя. Резерв истёк или мир изменился.");
                    return;
                }
                // A half-open TCP connection can outlive the interruption.
                if (player.SocketId > 0) s.Disconnect(player.SocketId);
                clientPings.Remove(player.Id);
                player.PingMs = -1;
                player.AwayUntil = 0f;
            }
            else
            {
                if (Players.Count >= MaxPlayers)
                {
                    RejectSocket(s, socket, "Сервер заполнен");
                    return;
                }
                int seat = 1;
                while (FindPlayer(seat) != null) seat++;
                player = new LanPlayer
                {
                    Id = seat,
                    Name = name,
                    SpawnLength = span == 0 ? 0 : Mathf.Clamp(span, 70, 600),
                    SpawnElectric = electric,
                    SpawnPowerType = power,
                    ResumeKey = Guid.NewGuid().ToString("N")
                };
                Players.Add(player);
            }
            connection.HelloReceived = true;
            connection.Name = player.Name;
            player.SocketId = socket;
            player.LastPacketAt = now;
            s.Send(socket, Protocol.Welcome(player.Id, PlayerName, player.ResumeKey, resumed, DisableRandomEvents));
            foreach (var member in Players)
            {
                if (member == player || (!member.IsHost && !member.Ready)) continue;
                s.Send(socket, Protocol.PlayerJoined(member.Id, member.Name, member.IsHost));
                if (member.Away) s.Send(socket, Protocol.Away(member.Id));
            }
            if (resumed) ActivatePlayer(player, true);
            else
            {
                SetStatus(player.Name + " подключился");
                if (levelReady) SendSaveTo(player);
            }
        }

        private void ActivatePlayer(LanPlayer player, bool resumed)
        {
            player.Ready = true;
            server.Broadcast(Protocol.PlayerJoined(player.Id, player.Name, false), player.SocketId);
            foreach (var member in Players)
                if (member.Ready && member != player)
                    server.Send(player.SocketId, Protocol.TrainAccess(member.Id, member.AccessOpen));
            BroadcastToReady(Protocol.TrainAccess(player.Id, player.AccessOpen), player.Id);
            SetStatus(player.Name + (resumed ? " снова в игре" : " в игре"));
            RepairClient(player, true);
        }

        private void SuspendPlayer(LanPlayer player)
        {
            if (!player.Ready || player.Load != LanPlayer.LoadState.Sent)
            {
                HandleHostPlayerLeft(server, player.Id);
                return;
            }
            player.SocketId = 0;
            player.AwayUntil = Time.realtimeSinceStartup + ReservationSeconds;
            player.PingMs = -1;
            clientPings.Remove(player.Id);
            ghosts.Suspend(player.Id);
            server.Broadcast(Protocol.Away(player.Id));
            SetStatus(player.Name + " потерял связь. Место сохранено на 60 с.");
        }

        private void RemoveAbsentPlayers()
        {
            for (int i = Players.Count - 1; i >= 0; i--)
                if (Players[i].Away) HandleHostPlayerLeft(server, Players[i].Id);
        }

        private bool UpdateConnections(float now)
        {
            if (Mode == LanMode.Host)
            {
                if (now >= nextPingAt)
                    foreach (var socket in server.GetClients())
                        if (!socket.HelloReceived && unchecked(Environment.TickCount - socket.AcceptedAtTicks) > 15000)
                            server.Disconnect(socket.Id);
                for (int i = Players.Count - 1; i >= 0; i--)
                {
                    var p = Players[i];
                    if (p.IsHost) continue;
                    if (p.Away)
                    {
                        if (now >= p.AwayUntil) HandleHostPlayerLeft(server, p.Id);
                    }
                    else if (p.Ready && now - p.LastPacketAt > TimeoutSeconds)
                    {
                        server.Disconnect(p.SocketId);
                        SuspendPlayer(p);
                    }
                }
                return true;
            }

            if (Reconnecting)
            {
                Time.timeScale = 0f;
                if (now >= reconnectUntil)
                    StopSession("Связь потеряна. Время переподключения истекло.");
                else if (client != null && HostSilence > 5f) BeginReconnect();
                else if (client == null) TryReconnect(now);
                return false;
            }
            if (IsLevelReady && HostSilence > TimeoutSeconds)
            {
                BeginReconnect();
                return false;
            }
            return true;
        }

        private void BeginReconnect()
        {
            if (!IsLevelReady || string.IsNullOrEmpty(resumeKey))
            {
                StopSession("Соединение с хостом потеряно.");
                return;
            }
            client?.Stop();
            client = null;
            hostPing = null;
            if (!Reconnecting)
            {
                beforeReconnectScale = Time.timeScale;
                Time.timeScale = 0f;
                reconnectUntil = Time.realtimeSinceStartup + ReservationSeconds;
                SetStatus("Связь потеряна. Возвращаемся в поезд…");
            }
            nextAttempt = Time.realtimeSinceStartup + 0.5f;
        }

        private void TryReconnect(float now)
        {
            if (connecting == null)
            {
                if (now < nextAttempt) return;
                string address = JoinAddress;
                int port = Port;
                connecting = Task.Run(() =>
                {
                    var candidate = new NetClient();
                    if (candidate.Connect(address, port, 2500, out _)) return candidate;
                    candidate.Dispose();
                    return null;
                });
                return;
            }
            if (!connecting.IsCompleted) return;
            client = connecting.Status == TaskStatus.RanToCompletion ? connecting.Result : null;
            connecting = null;
            nextAttempt = now + 2f;
            if (client == null) return;
            lastHostPacketAt = now;
            client.Logger = Log;
            client.Send(Protocol.Hello(PlayerName, 0, false, 0, resumeKey, assignedLoadId));
        }

        private void FinishReconnect()
        {
            reconnectUntil = 0f;
            Time.timeScale = beforeReconnectScale;
            ghosts.Clear();
            ghosts.SetTemplate(controls.CTRL.train);
            aiSync.ResetInterpolation();
            ClearTraffic();
            ForceLocalSync();
            nextPingAt = 0f;
            GhostCollisionGraceUntil = Time.realtimeSinceStartup + 1.5f;
            SetStatus("Связь восстановлена. Вы снова в своём поезде.");
        }

        private void EndConnectionTracking()
        {
            if (connecting != null)
            {
                connecting.ContinueWith(t => t.Result?.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
                connecting = null;
            }
            if (Reconnecting) Time.timeScale = beforeReconnectScale;
            reconnectUntil = 0f;
            resumeKey = null;
            hostParkedCopies.Clear();
            if (Plugin.DisableRandomEvents != null) DisableRandomEvents = Plugin.DisableRandomEvents.Value;
        }
    }
}
