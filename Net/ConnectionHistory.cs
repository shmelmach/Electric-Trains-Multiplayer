using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;

namespace ElectricTrainsLan.Net
{
    internal static class ConnectionHistory
    {
        private const int Limit = 12;
        private static string FileName => Path.Combine(Paths.ConfigPath, Plugin.Guid + ".history");
        private static readonly List<Room> rooms = new List<Room>();
        internal static IReadOnlyList<Room> Rooms => rooms;

        internal static void Load()
        {
            rooms.Clear();
            try
            {
                if (!File.Exists(FileName)) return;
                foreach (string line in File.ReadLines(FileName))
                {
                    if (rooms.Count == Limit) break;
                    string[] parts = line.Split('\t');
                    if (parts.Length != 4 || !long.TryParse(parts[0], out long ticks) ||
                        ticks < 0 || ticks > DateTime.MaxValue.Ticks ||
                        !int.TryParse(parts[1], out int port) || port < 1 || port > 65535 ||
                        string.IsNullOrWhiteSpace(parts[2]) || parts[2].Length > 64 ||
                        rooms.Exists(r => Matches(r, parts[2], port))) continue;
                    rooms.Add(new Room { Visited = new DateTime(ticks, DateTimeKind.Utc),
                        Port = port, Address = parts[2], Host = Protocol.SafeName(parts[3]) });
                }
            }
            catch (Exception e) { LanManager.LogAction?.Invoke("Не удалось прочитать историю LAN: " + e.Message); }
        }

        private static bool Matches(Room room, string address, int port) =>
            room.Port == port && string.Equals(room.Address, address, StringComparison.OrdinalIgnoreCase);

        internal static void Remember(string address, int port, string host)
        {
            if (string.IsNullOrWhiteSpace(address) || address.Length > 64 ||
                Array.Exists(address.ToCharArray(), char.IsControl)) return;
            rooms.RemoveAll(r => Matches(r, address, port));
            rooms.Insert(0, new Room { Address = address, Port = port, Visited = DateTime.UtcNow,
                Host = Protocol.SafeName(host).Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ') });
            if (rooms.Count > Limit) rooms.RemoveAt(Limit);
            Save();
        }

        internal static void Forget(Room room)
        {
            if (rooms.Remove(room)) Save();
        }

        private static void Save()
        {
            try
            {
                var lines = rooms.ConvertAll(r => r.Visited.Ticks + "\t" + r.Port + "\t" + r.Address + "\t" + r.Host);
                File.WriteAllLines(FileName, lines, Encoding.UTF8);
            }
            catch (Exception e) { LanManager.LogAction?.Invoke("Не удалось записать историю LAN: " + e.Message); }
        }
    }
}
