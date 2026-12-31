using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ElectricTrainsLan.Game
{
    // Sent with slot zero only. The host resolves station numbers from its own track layout.
    internal readonly struct CabReport
    {
        internal readonly int Key, Point, Station, Path, Length, Goods;
        internal readonly byte Power;
        internal readonly bool Passenger, Plow, Wire, Tow, Loco, Broken, CanDetach, CanCouple;
        internal bool Freight => !Passenger && !Plow && Goods > 0;

        internal readonly byte SearchMask;
        internal readonly int SearchRevision;

        internal CabReport(MainTrain t, byte searchMask, int searchRevision)
        {
            SearchMask = searchMask;
            SearchRevision = searchRevision;
            Key = t.GetInstanceID();
            Point = t.cur;
            Station = t.station_number_cur;
            Path = t.station_path_number_cur;
            Length = Mathf.Clamp(Mathf.CeilToInt(t.length), 1, 10000);
            Power = t.is_electric ? t.electricity_type : (byte)0;
            Passenger = t.allow_door_open;
            Loco = t.is_locomotive;
            CanDetach = t.connect_status;
            CanCouple = t.allow_connection;
            Broken = t.need_to_station || t.contains_broken_wheels_wagon;
            Plow = t.contains_snowplow_wagon;
            Wire = t.overheadwirerepair_train;
            Tow = false;
            Goods = 0;
            for (int i = 0; t.wagon_tc != null && i < t.Real_wagon_count && i < t.wagon_tc.Length; i++)
            {
                var car = t.wagon_tc[i];
                if (car == null) continue;
                Wire |= car.overheadwirerepair_wagon;
                if (car.is_mt_train)
                {
                    Tow |= car.mt_this_train != null && car.mt_this_train != t && car.mt_this_train.is_electric;
                    continue;
                }
                if (!car.allow_door_open && !car.repair_wagon && !car.snowplow_wagon &&
                    !car.overheadwirerepair_wagon && !car.track_repair_wagon && !car.track_measure_wagon &&
                    !car.raildirtcleaner_wagon && car.cargoLoaded > 0.01f && LanManager.GetCargo(t.wagon[i]) != 4) Goods++;
            }
        }

        internal void Write(BinaryWriter w)
        {
            w.Write(SearchMask);
            if (SearchMask != 0) w.Write(SearchRevision);
            w.Write(Key); w.Write(Point); w.Write(Station); w.Write(Path);
            w.Write((ushort)Length); w.Write((ushort)Goods); w.Write(Power);
            w.Write((byte)((Passenger ? 1 : 0) | (Plow ? 2 : 0) | (Wire ? 4 : 0) | (Tow ? 8 : 0) |
                (Loco ? 16 : 0) | (Broken ? 32 : 0) | (CanDetach ? 64 : 0) | (CanCouple ? 128 : 0)));
        }

        internal CabReport(BinaryReader r)
        {
            SearchMask = r.ReadByte();
            if (SearchMask > 7) throw new InvalidDataException("Search mask");
            SearchRevision = SearchMask != 0 ? r.ReadInt32() : -1;
            Key = r.ReadInt32(); Point = r.ReadInt32(); Station = r.ReadInt32(); Path = r.ReadInt32();
            Length = r.ReadUInt16(); Goods = r.ReadUInt16(); Power = r.ReadByte();
            int flags = r.ReadByte();
            Passenger = (flags & 1) != 0; Plow = (flags & 2) != 0; Wire = (flags & 4) != 0; Tow = (flags & 8) != 0;
            Loco = (flags & 16) != 0;
            Broken = (flags & 32) != 0;
            CanDetach = (flags & 64) != 0;
            CanCouple = (flags & 128) != 0;
        }
    }

    internal sealed partial class MissionRoutes
    {
        internal sealed class Stop
        {
            internal int Number, Path, Low, High, Type;
            internal bool Wired;
            internal bool Repair;
            internal Vector3 Target;
            internal float Length;
            internal bool Passenger => Type == 1 || Type == 2;
            internal bool Contains(CabReport c) => c.Point >= Low && c.Point <= High &&
                c.Station == Number && c.Path == Path;
        }

        private readonly PathAnalizer pa;
        private readonly System.Random random;
        private readonly List<Stop> stops = new List<Stop>();
        private readonly Dictionary<byte, int[]> networks = new Dictionary<byte, int[]>();

        internal MissionRoutes(PathAnalizer layout, System.Random random)
        {
            pa = layout;
            this.random = random;
            for (int s = 0; s < pa.stations.Length; s++)
            {
                var tracks = pa.stations[s];
                for (int j = 0; tracks != null && j + 1 < tracks.Length; j += 2)
                {
                    int a = Mathf.Min(tracks[j], tracks[j + 1]), b = Mathf.Max(tracks[j], tracks[j + 1]);
                    if (a < 0 || b >= pa.points.Length || b - a < 2) continue;
                    int edge = pa.station_border[a] == 1 ? a : pa.station_border[b] == -1 ? b : -1;
                    if (edge < 0 || pa.station_type[edge] == null || pa.station_type[edge].Length == 0) continue;
                    int type = pa.station_type[edge][0];
                    if (type < 1 || type > 3) continue;
                    stops.Add(new Stop { Number = s + 1, Path = j / 2 + 1, Low = a, High = b, Type = type,
                        Target = pa.points[(a + b) / 2],
                        Length = Vector3.Distance(pa.points[a], pa.points[b]), Wired = pa.electricity[edge] > .05f });
                }
            }
        }

        internal Stop At(CabReport c)
        {
            foreach (var stop in stops) if (stop.Contains(c)) return stop;
            return null;
        }

        internal Stop ParkedAt(FreeTrain train) => stops.Find(s => train.cur >= s.Low && train.cur <= s.High);

        internal bool HasTowDestination(int point, float length) =>
            stops.Exists(s => s.Length >= length + 20 && DieselRoute(point, Mid(s)) &&
                (s.Target - pa.points[point]).sqrMagnitude > 250000 && Vacant(s));

        // Trains may reverse and move switches. Cache connected track components
        // separately for each traction system, independent of today's switch settings.
        private static int Root(int[] parent, int point)
        {
            while (parent[point] != point)
            {
                parent[point] = parent[parent[point]];
                point = parent[point];
            }
            return point;
        }

        private int[] Network(byte power)
        {
            if (networks.TryGetValue(power, out var map)) return map;
            map = new int[pa.points.Length];
            for (int i = 0; i < map.Length; i++)
            {
                bool allowed = power == 0 ? pa.electricity_type[i] != 3 :
                    pa.electricity_type[i] == power && pa.electricity[i] > .05f;
                map[i] = allowed && pa.station_border[i] != -10 ? i : -1;
            }
            for (int i = 0; i < map.Length; i++)
            {
                if (map[i] < 0) continue;
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    int variants = pa.is_switch[i] >= 0 ? 2 : 1;
                    for (int branch = 0; branch < variants; branch++)
                    {
                        pa.get_next_point_with_defined_switch_state(i, sign, branch != 0, out _, out int next, out _);
                        if (next >= 0 && next < map.Length && map[next] >= 0)
                            map[Root(map, i)] = Root(map, next);
                    }
                }
            }
            networks[power] = map;
            return map;
        }

        internal bool Reaches(CabReport c, Stop stop)
        {
            if (stop != null && stop.Repair) return c.Power == 0 && DieselRoute(c.Point, stop.Low);
            if (stop == null || c.Length <= 0 || c.Length > stop.Length || c.Power > 3 ||
                c.Point < 0 || c.Point >= pa.points.Length) return false;
            var map = Network(c.Power);
            int mid = (stop.Low + stop.High) / 2;
            return map[c.Point] >= 0 && map[mid] >= 0 && Root(map, c.Point) == Root(map, mid);
        }

        internal bool DieselRoute(int start, int end)
        {
            var map = Network(0);
            return start >= 0 && start < map.Length && end >= 0 && end < map.Length &&
                map[start] >= 0 && map[end] >= 0 && Root(map, start) == Root(map, end);
        }

        internal Stop RandomWire(int start, System.Random rng)
        {
            int count = 0, selected = -1;
            for (int i = 0; i < pa.points.Length; i++)
            {
                if (pa.electricity[i] <= .05f || pa.electricity_type[i] == 0 || pa.is_switch[i] >= 0 ||
                    !DieselRoute(start, i)) continue;
                int next = pa.get_next_point(i, 1);
                if (next < 0 || next >= pa.points.Length || next == i || pa.electricity[next] <= .05f ||
                    pa.electricity_type[next] != pa.electricity_type[i]) continue;
                if (rng.Next(++count) == 0) selected = i;
            }
            return selected < 0 ? null : new Stop { Repair = true, Low = selected, High = selected,
                Target = pa.points[selected] };
        }

        private void Shuffle<T>(List<T> items)
        {
            for (int i = items.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (items[i], items[j]) = (items[j], items[i]);
            }
        }

        internal List<Stop> Choices(CabReport c, bool? passenger, bool wired = false)
        {
            // Stops are built in station order. Draw stations first so a station
            // with four usable platforms has the same chance as one with one.
            var stations = new List<List<Stop>>();
            List<Stop> tracks = null;
            foreach (var stop in stops)
            {
                if ((passenger.HasValue && stop.Passenger != passenger.Value) ||
                    (wired && !stop.Wired) || !Reaches(c, stop)) continue;
                if (!stop.Contains(c) && !Vacant(stop)) continue;
                if (tracks == null || tracks[0].Number != stop.Number)
                    stations.Add(tracks = new List<Stop>());
                tracks.Add(stop);
            }
            Shuffle(stations);
            var result = new List<Stop>();
            foreach (var group in stations)
            {
                Shuffle(group);
                result.AddRange(group);
            }
            return result;
        }

        private bool Vacant(Stop stop)
        {
            for (int i = stop.Low + 1; i < stop.High; i++)
            {
                int block = pa.points_block[i], path = pa.points_path[i];
                if (block >= 0 && (block >= pa.blocks.Length || pa.blocks[block] >= 0)) return false;
                if (path >= 0 && (path >= pa.paths.Length || pa.paths[path] >= 0)) return false;
            }
            return true;
        }
    }
}
