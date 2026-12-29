using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace ElectricTrainsLan.Net
{
    internal sealed class Room
    {
        internal string Address, Host, DiscoveryId;
        internal int Port, Count, Capacity;
        internal float LastSeen;
        internal DateTime Visited;
        internal string Endpoint => Address + ":" + Port;
    }

    // Only the browser sends broadcasts. The host replies directly to the
    // sender, never to an address supplied in a packet. No game socket is used.
    internal sealed class LanDiscovery : IDisposable
    {
        private const int DiscoveryPort = 27056;
        private static readonly string Prefix = "ETLAN/1/" + Protocol.Version + "/";
        private readonly byte[] buffer = new byte[256];
        private readonly List<IPEndPoint> targets = new List<IPEndPoint>();
        private readonly string id = Guid.NewGuid().ToString("N");
        private readonly string query = Prefix + Guid.NewGuid().ToString("N");
        private Socket socket;
        private float retryAt, nextQuery, nextRefresh;
        internal readonly List<Room> Rooms = new List<Room>();
        internal bool Available => socket != null;

        public void Dispose()
        {
            socket?.Dispose();
            socket = null;
            Rooms.Clear();
            nextQuery = nextRefresh = retryAt = 0;
        }

        private bool Open(bool host, float now)
        {
            if (socket != null) return true;
            if (now < retryAt) return false;
            try
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Blocking = false;
                socket.Ttl = 1;
                socket.EnableBroadcast = !host;
                if (host) socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.Bind(new IPEndPoint(IPAddress.Any, host ? DiscoveryPort : 0));
                return true;
            }
            catch (Exception e) when (e is SocketException || e is NotSupportedException || e is NotImplementedException)
            {
                Dispose();
                retryAt = now + 10f;
                LanManager.LogAction?.Invoke("Поиск LAN недоступен: " + e.Message);
                return false;
            }
        }

        private void RefreshTargets()
        {
            var addresses = new HashSet<IPAddress> { IPAddress.Loopback, IPAddress.Broadcast };
            try
            {
                foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (adapter.OperationalStatus != OperationalStatus.Up ||
                        adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ip in adapter.GetIPProperties().UnicastAddresses)
                    {
                        if (ip.Address.AddressFamily != AddressFamily.InterNetwork || ip.IPv4Mask == null) continue;
                        byte[] bytes = ip.Address.GetAddressBytes(), mask = ip.IPv4Mask.GetAddressBytes();
                        if (mask[3] >= 254) continue;
                        for (int i = 0; i < 4; i++) bytes[i] |= (byte)~mask[i];
                        addresses.Add(new IPAddress(bytes));
                    }
                }
            }
            catch (Exception) { /* Some Unity runtimes only support limited broadcast. */ }
            targets.Clear();
            foreach (var ip in addresses) targets.Add(new IPEndPoint(ip, DiscoveryPort));
        }

        private void Send(byte[] packet, EndPoint destination)
        {
            try { socket.SendTo(packet, destination); }
            catch (SocketException) { } // An adapter may go offline between searches.
        }

        private bool Read(out IPEndPoint source, out string packet)
        {
            source = null;
            packet = null;
            try
            {
                if (!socket.Poll(0, SelectMode.SelectRead)) return false;
                EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
                int size = socket.ReceiveFrom(buffer, ref sender);
                if (size < query.Length || size == buffer.Length) return false;
                source = (IPEndPoint)sender;
                packet = Encoding.UTF8.GetString(buffer, 0, size);
                return true;
            }
            catch (SocketException) { return false; }
        }

        internal void Answer(LanManager lan, float now)
        {
            if (!Open(true, now)) return;
            for (int i = 0; i < 8 && Read(out var sender, out var request); i++)
            {
                if (request.Length != query.Length || !request.StartsWith(Prefix, StringComparison.Ordinal)
                    || !Guid.TryParseExact(request.Substring(Prefix.Length), "N", out _)) continue;
                string reply = request + "|" + id + "|" + lan.Port + "|" + lan.Players.Count + "|" +
                    lan.MaxPlayers + "|" + Protocol.SafeName(lan.PlayerName);
                Send(Encoding.UTF8.GetBytes(reply), sender);
            }
        }

        internal void Search(float now)
        {
            Rooms.RemoveAll(room => now - room.LastSeen > 6f);
            if (!Open(false, now)) return;
            if (now >= nextQuery)
            {
                if (now >= nextRefresh)
                {
                    RefreshTargets();
                    nextRefresh = now + 15f;
                }
                byte[] packet = Encoding.UTF8.GetBytes(query);
                foreach (var target in targets) Send(packet, target);
                nextQuery = now + 2f;
            }
            for (int i = 0; i < 16 && Read(out var sender, out var response); i++)
            {
                if (sender.Port != DiscoveryPort || !response.StartsWith(query + "|", StringComparison.Ordinal)) continue;
                var fields = response.Split(new[] { '|' }, 6);
                if (fields.Length != 6 || !Guid.TryParseExact(fields[1], "N", out _) ||
                    !int.TryParse(fields[2], out int port) || port < 1 || port > 65535 ||
                    !int.TryParse(fields[3], out int count) || !int.TryParse(fields[4], out int capacity) ||
                    capacity < 2 || capacity > 8 || count < 1 || count > capacity ||
                    string.IsNullOrWhiteSpace(fields[5]) || fields[5].Length > 24 || Array.Exists(fields[5].ToCharArray(), char.IsControl)) continue;
                string address = sender.Address.ToString();
                var room = Rooms.Find(r => r.DiscoveryId == fields[1] || (r.Address == address && r.Port == port));
                if (room == null)
                {
                    if (Rooms.Count >= 64) continue;
                    room = new Room();
                    Rooms.Add(room);
                }
                // Keep one stable route per room, but switch if that adapter stops responding.
                if (room.Address != null && room.Address != address && now - room.LastSeen < 3f &&
                    !IPAddress.IsLoopback(sender.Address)) continue;
                room.DiscoveryId = fields[1];
                room.Address = address;
                room.Port = port;
                room.Host = fields[5];
                room.Count = count;
                room.Capacity = capacity;
                room.LastSeen = now;
            }
        }
    }
}
