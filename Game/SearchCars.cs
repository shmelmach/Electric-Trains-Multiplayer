using System.Collections.Generic;
using System.IO;
using ElectricTrainsLan.Game;
using UnityEngine;
using static ElectricTrainsLan.Game.MissionRoutes;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        internal sealed partial class Dispatch
        {
            // Fixed native cargo prefabs only. Never load a resource path supplied by a peer.
            private static readonly string[] searchModels = {
                "FreeTrain_v1_kritii", "FreeTrain_v1_hopper", "FreeTrain_v1_poluvagon"
            };
            private readonly FreeTrain[] searchCars = new FreeTrain[3];
            private int searchRevision = -1;
            private int pickedCars, deliveredCars;
            // Keep the body reference after the game transfers it out of FreeTrain.
            private readonly Rigidbody[] searchBodies = new Rigidbody[3];
            internal const int SearchRadius = 1000;
            private const int DetectionRadius = 400;
            internal readonly Vector3?[] FoundCars = new Vector3?[3];

            // Interior station nodes have no border flag. Exclude the whole
            // interval, including yards that are not valid passenger stops.
            private static bool[] StationMask(PathAnalizer pa)
            {
                var mask = new bool[pa.points.Length];
                foreach (var station in pa.stations)
                    for (int i = 0; station != null && i + 1 < station.Length; i += 2)
                    {
                        int first = Mathf.Min(station[i], station[i + 1]);
                        int last = Mathf.Max(station[i], station[i + 1]);
                        if (first < 0 || last >= mask.Length) continue;
                        for (int p = first; p <= last; p++) mask[p] = true;
                    }
                return mask;
            }

            private static bool OpenLine(PathAnalizer pa, int p, bool[] stations) =>
                p >= 0 && p < pa.points.Length && !stations[p] && pa.station_border[p] == 0 &&
                pa.is_switch[p] < 0 && pa.points_block[p] >= 0 && (!pa.metroOnMap || pa.underground[p] <= 0);

            private static bool FreeSection(PathAnalizer pa, int point, bool[] stations,
                List<Vector3> occupied, Terrain[] terrain, int mask)
            {
                // Follow actual rail links in both directions. The first axle
                // starts at point and the rest of the car extends behind it.
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    int cur = point, direction = sign;
                    float distance = 0;
                    for (int step = 0; step < 128 && distance < 120; step++)
                    {
                        pa.get_next_point(cur, direction, out int next, out int nextDir);
                        if (!OpenLine(pa, next, stations) || next == point || Mathf.Abs(nextDir) != 1 ||
                            !SpawnPointFree(pa, next, false, 0, -1)) return false;
                        Vector3 a = pa.points[cur], b = pa.points[next], delta = b - a;
                        float len = delta.magnitude;
                        if (len < .01f || Mathf.Abs(delta.y) > len * .12f) return false;
                        if (distance < 45)
                        {
                            Vector3 axis = delta / len;
                            float span = Mathf.Min(len, 45 - distance);
                            if (!pa.check_path_is_free_between_two_points(a, a + span * axis)) return false;
                            foreach (var pos in occupied)
                            {
                                float along = Mathf.Clamp(Vector3.Dot(pos - a, axis), 0, span);
                                if ((pos - a - axis * along).sqrMagnitude < 16f) return false;
                            }
                            for (float d = 0; d < span; d += 6)
                                if (!AboveGround(a + axis * d, terrain, mask)) return false;
                        }
                        distance += len;
                        cur = next;
                        direction = nextDir;
                    }
                    if (distance < 120) return false;
                }
                return true;
            }

            private static GameObject CargoPrefab(int i)
            {
                var prefab = LoadTrainPrefabResource(searchModels[i]);
                if (prefab == null || prefab.GetComponent<FreeTrain>() == null ||
                    prefab.GetComponent<MainTrain>() != null || prefab.transform.childCount != 1) return null;
                var car = prefab.transform.GetChild(0);
                return car.GetComponent<TrainCollisionMain>() != null && car.GetComponent<Rigidbody>() != null ? prefab : null;
            }

            private void PlanSearchCars(List<int> ids, int id, PlayerSnapshot train, ref int start)
            {
                var c = train.Cab;
                var pa = PathAnalizer.PA;
                var stations = StationMask(pa);
                var candidates = new List<int>();
                var scouts = new List<Journey>();
                foreach (int scout in ids)
                    if (scout != id) scouts.Add(routes.From(Train(scout).Cab));
                var origin = routes.From(c);
                for (int p = 0; p < pa.points.Length; p++)
                {
                    if (!OpenLine(pa, p, stations) || float.IsInfinity(origin.Distance[p]) ||
                        !SpawnPointFree(pa, p, false, 0, -1) || !scouts.Exists(s => !float.IsInfinity(s.Distance[p]))) continue;
                    candidates.Add(p);
                }
                for (int i = candidates.Count - 1; i > 0; i--)
                {
                    int j = random.Next(i + 1);
                    (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
                }
                var terrain = Terrain.activeTerrains;
                int mask = LayerMask.GetMask("Terrain");
                var occupied = new List<Vector3>();
                foreach (var tc in Object.FindObjectsOfType<TrainCollisionMain>())
                    occupied.Add(tc.transform.position + tc.transform.forward * tc.second_axis * .5f);
                lan.ghosts?.CollectWagonPositions(occupied, Vector3.zero, 0);
                while (groups.Count < Mathf.Min(ids.Count, 3) && train.Wagons.Length + groups.Count < 60)
                {
                    var tree = routes.From(c, start);
                    int chosen = -1;
                    // Prefer disjoint search areas anywhere on the reachable map.
                    // Relax separation only if a small map cannot fit them.
                    foreach (float spacing in new[] { 3f * SearchRadius, 2f * SearchRadius, 1.25f * SearchRadius })
                    {
                        foreach (int p in candidates)
                        {
                            if (float.IsInfinity(tree.Distance[p]) || NearPlayer(pa.points[p], spacing) ||
                                groups.Exists(g => pa.points_block[g.site.Low] == pa.points_block[p] ||
                                    (g.site.Target - pa.points[p]).sqrMagnitude < spacing * spacing)) continue;
                            if (!FreeSection(pa, p, stations, occupied, terrain, mask)) continue;
                            chosen = p;
                            break;
                        }
                        if (chosen >= 0) break;
                    }
                    if (chosen < 0) break;
                    var prefab = CargoPrefab(groups.Count);
                    if (prefab == null) break;
                    start = chosen;
                    string body = GhostTrain.CleanWagonName(prefab.transform.GetChild(0).name);
                    groups.Add((routes.Site(start), new[] { body + "|" }));
                    timeNeeded += tree.Distance[start] / 20;
                }
            }

            private void RemoveSearchCar(int i)
            {
                var ft = searchCars[i];
                searchCars[i] = null;
                if (ft == null) return;
                // A coupled car now belongs to the driver's train, including after a later detach.
                var car = ft.wagon_tc != null && ft.wagon_tc.Length > 0 ? ft.wagon_tc[0] : null;
                if (car == null && ft.transform.childCount == 1)
                    car = ft.transform.GetChild(0).GetComponent<TrainCollisionMain>();
                if (car != null)
                {
                    if (car.ftcur != null && car.ftcur != ft || lan.IsOwnedWagon(car.GetComponent<Rigidbody>()) ||
                        !car.transform.IsChildOf(ft.transform)) return;
                    var dict = controls.CTRL == null ? null : WagonTcDictField?.GetValue(controls.CTRL) as Dictionary<int, TrainCollisionMain>;
                    if (dict != null && dict.TryGetValue(car.wagon_id, out var registered) && registered == car)
                        dict.Remove(car.wagon_id);
                }
                if (PathAnalizer.PA != null) ClearTrainIdFromPathAnalizer(PathAnalizer.PA, ft.train_id);
                ft.gameObject.SetActive(false);
                Object.Destroy(ft.gameObject);
            }

            private void ClearSearchCars()
            {
                for (int i = 0; i < searchCars.Length; i++) RemoveSearchCar(i);
                System.Array.Clear(FoundCars, 0, FoundCars.Length);
                System.Array.Clear(searchBodies, 0, searchBodies.Length);
                pickedCars = deliveredCars = 0;
                searchRevision = -1;
            }

            private void DiscoverCars()
            {
                for (int i = 0; i < groups.Count; i++)
                {
                    if ((pickedCars & (1 << i)) != 0) continue;
                    var site = groups[i].site;
                    var ft = searchCars[i];
                    if (ft != null && ft.isActiveAndEnabled && ft.Real_wagon_count == 1 && ft.wagon[0] != null)
                    {
                        var body = ft.wagon[0].transform;
                        site.Target = body.childCount > 0 ? body.GetChild(0).position : body.position;
                    }
                    if (discovered.Contains(i)) continue;
                    foreach (var member in lan.Players)
                    {
                        var train = Train(member.Id);
                        if (train == null || !CloseTo(train, site, DetectionRadius)) continue;
                        discovered.Add(i);
                        nextSync = 0;
                        Message(member.Name + " • найдена группа №" + (i + 1) + " • точка на карте");
                        break;
                    }
                }
            }

            private int DeliveredCount()
            {
                int count = 0;
                for (int mask = deliveredCars; mask != 0; mask &= mask - 1) count++;
                return count;
            }

            private void RefreshParticipants(Job type, Stop site)
            {
                foreach (var member in lan.Players)
                {
                    if (Train(member.Id) == null || crew.Exists(w => w.Id == member.Id)) continue;
                    crew.RemoveAll(w => lan.FindPlayer(w.Id) == null);
                    Assign(type, member.Id, site);
                }
            }

            private void AdvanceSearch()
            {
                RefreshParticipants(Job.Scout, groups[0].site);
                int all = (1 << groups.Count) - 1;
                foreach (var w in crew)
                {
                    var t = Train(w.Id);
                    if (t == null) continue;
                    int carried = t.Cab.SearchRevision == revision ? t.Cab.SearchMask & all & ~deliveredCars : 0;
                    for (int i = 0; i < groups.Count; i++)
                    {
                        int bit = 1 << i;
                        if ((carried & bit) == 0) continue;
                        if (!HasGroup(t, groups[i].cars)) { carried &= ~bit; continue; }
                        if ((pickedCars & bit) != 0) continue;
                        discovered.Add(i);
                        pickedCars |= bit;
                        nextSync = 0;
                    }

                    // Only choose a destination after the actual pickup. A single
                    // train can deliver several groups together, in either order.
                    if (w.Key != t.Cab.Key || w.CollectedCars != carried)
                    {
                        w.Key = t.Cab.Key;
                        w.CollectedCars = carried;
                        w.B = null;
                        w.Due = 0;
                        nextSync = 0;
                    }
                    w.Goal = null;
                    w.Index = -1;
                    if (carried != 0)
                    {
                        w.Type = Job.Collect;
                        if (w.B == null && Time.realtimeSinceStartup >= w.Due)
                        {
                            w.Due = Time.realtimeSinceStartup + 3;
                            var stops = routes.Local(t.Cab);
                            w.B = stops.Find(s => !s.Contains(t.Cab) && !crew.Exists(other => other.B == s)) ??
                                stops.Find(s => !s.Contains(t.Cab));
                            routes.ClearJourneys();
                        }
                        w.Goal = w.B;
                        w.Text = w.B == null ? "Остановитесь на подходящем станционном пути" : "Доставьте вагоны на " + Place(w.B);
                        var stop = w.B ?? routes.At(t.Cab);
                        if (stop != null && stop.Length >= t.Cab.Length && Stopped(t, stop))
                        {
                            deliveredCars |= carried;
                            w.Text = "Вагоны доставлены";
                            nextSync = 0;
                        }
                        continue;
                    }
                    w.Type = Job.Scout;
                    w.Text = "Заберите любую найденную группу";
                    if (pickedCars == all) { w.Text = "Доставьте группы • проверьте сцепку"; continue; }
                    for (int j = 0; j < groups.Count; j++)
                    {
                        int index = (j + w.Id) % groups.Count;
                        if (discovered.Contains(index)) continue;
                        w.Index = index;
                        w.A = groups[index].site;
                        w.Text = SearchHint(index);
                        break;
                    }
                }
                if (deliveredCars == all) End("Все вагоны доставлены", 3000 + people * 500);
            }

            internal byte SearchMask(MainTrain train, out int stamp)
            {
                stamp = searchRevision;
                if (stamp < 0 || train.wagon == null) return 0;
                int count = Mathf.Min(train.Real_wagon_count, train.wagon.Length);
                if (count <= 0) return 0;
                byte mask = 0;
                for (int i = 0; i < searchBodies.Length; i++)
                    if (searchBodies[i] != null && System.Array.IndexOf(train.wagon, searchBodies[i], 0, count) >= 0)
                        mask |= (byte)(1 << i);
                return mask;
            }

            internal void SearchPickedUp()
            {
                if (localTow != null && (!localTow.isActiveAndEnabled || localTow.Real_wagon_count == 0))
                {
                    pickedStamp = revision;
                    localTow = null;
                }
                if (searchRevision < 0 || controls.CTRL?.train == null) return;
                int attached = SearchMask(controls.CTRL.train, out _);
                for (int i = 0; i < searchCars.Length; i++)
                    if ((attached & (1 << i)) != 0) searchCars[i] = null;
            }

            internal bool CanCollect(FreeTrain ft)
            {
                if (ft == towStock && (Current == Event.Blizzard || Current == Event.Fire))
                    return crew.Exists(w => w.Id == 0 && w.Type == Job.Pull && w.Stage == 0);
                return true;
            }

            private void SyncSearchCars(int stamp, int picked, int[] points)
            {
                if (points.Length == 0) return;
                bool spawn = stamp != searchRevision;
                if (spawn) ClearSearchCars();
                pickedCars = picked;
                for (int i = 0; i < points.Length; i++)
                {
                    if ((picked & (1 << i)) != 0) { RemoveSearchCar(i); continue; }
                    if (!spawn && searchBodies[i] != null) continue;
                    var prefab = CargoPrefab(i);
                    if (prefab == null) continue;
                    var go = Object.Instantiate(prefab);
                    var ft = searchCars[i] = go.GetComponent<FreeTrain>();
                    go.name = searchModels[i] + "_lan_search_" + stamp;
                    searchBodies[i] = go.transform.GetChild(0).GetComponent<Rigidbody>();
                    ft.allow_train_connect = true;
                    ft.base_train = false;
                    ft.start_cur = points[i];
                    ft.start_increment = 1;
                    ft.start_speed = 0;
                    ft.calc_speed = ft.speed = 0;
                    ft.pos = PathAnalizer.PA.points[points[i]];
                    var dict = WagonTcDictField?.GetValue(controls.CTRL) as Dictionary<int, TrainCollisionMain>;
                    ft.train_id = 65000 + (stamp & 65535) * 4 + i;
                    while (dict != null && dict.ContainsKey(ft.train_id * 100)) ft.train_id += 4;
                    ft.sourceName = searchModels[i];
                    ft.randomizeOrderAtStart = ft.allow_random_wagon_reverse = false;
                    go.SetActive(true);
                    ft.enabled = true;
                    ft.set_wagons_ids();
                    if (dict != null) ft.AddWagonsToDictionary(ref dict);
                    lan.StartCoroutine(PlaceOnRail(ft, points[i], 1, PathAnalizer.PA.points[points[i]]));
                }
                searchRevision = stamp;
            }

            private void UpdateSearchCars()
            {
                SyncSearchCars(revision, pickedCars, groups.ConvertAll(g => g.site.Low).ToArray());
                for (int i = 0; i < groups.Count; i++)
                    FoundCars[i] = (pickedCars & (1 << i)) == 0 && discovered.Contains(i) ? groups[i].site.Target : (Vector3?)null;
            }

            private void WriteSearchCars(BinaryWriter writer)
            {
                int count = Current == Event.Lost && !Preparing ? groups.Count : 0;
                writer.Write((byte)count);
                if (count > 0) writer.Write((byte)pickedCars);
                for (int i = 0; i < count; i++)
                {
                    writer.Write(groups[i].site.Low);
                    writer.Write(FoundCars[i].HasValue);
                    if (FoundCars[i].HasValue) WriteVector3(writer, FoundCars[i].Value);
                }
            }

            private void ReadSearchCars(BinaryReader reader, int stamp, Event kind)
            {
                int count = reader.ReadByte();
                if (count == 0) { if (searchRevision != -1) ClearSearchCars(); return; }
                int picked = reader.ReadByte();
                var pa = PathAnalizer.PA;
                if (kind != Event.Lost || count > searchCars.Length || picked >= (1 << count) || pa?.points == null)
                    throw new InvalidDataException("Search cars");
                var points = new int[count];
                var stations = stamp != searchRevision ? StationMask(pa) : null;
                var found = new Vector3?[count];
                for (int i = 0; i < count; i++)
                {
                    int p = points[i] = reader.ReadInt32();
                    if (p < 0 || p >= pa.points.Length || stations != null && !OpenLine(pa, p, stations))
                        throw new InvalidDataException("Search track");
                    if (reader.ReadBoolean()) found[i] = ReadVector3(reader);
                }
                SyncSearchCars(stamp, picked, points);
                found.CopyTo(FoundCars, 0);
            }
        }
    }
}
