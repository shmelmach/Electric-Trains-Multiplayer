using System;
using System.Collections.Generic;
using ElectricTrainsLan.Game;
using UnityEngine;
using Stop = ElectricTrainsLan.Game.MissionRoutes.Stop;
using static ElectricTrainsLan.Game.MissionRoutes;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        internal sealed partial class Dispatch
        {
            private enum Job
            {
                Water, Signal, Supply, Sweep, Pull, Scout, Collect, Shuttle,
                Haul, Patrol, Night, Jam, Engine, Blaze, Power, Wreck, Run, Escort
            }
            private static readonly string[] JobNames = { "Пожарный", "Диспетчер", "Энергетик",
                "Снегоочиститель", "Буксировка", "Поиск", "Сборка", "Эвакуация", "Ценный груз", "Расчистка",
                "Ночной рейс", "Стрелка", "Поломка", "Пожар", "Электросеть", "Сход", "Рейс", "Сопровождение" };
            private sealed class Work
            {
                internal Job Type;
                internal int Id, Key, Stage, Count, Runs, Load, Order, Index;
                internal int CollectedCars;
                internal Stop A, B;
                internal float Wait, Due, Previous, Created, NearAt = -100;
                internal bool Done, Active, Seen;
                internal string Text;
                internal string[] Pickup;
                internal Stop Goal;
                internal readonly List<(int point, byte state)> Switches = new List<(int, byte)>();
            }
            private readonly List<Work> crew = new List<Work>();
            private readonly List<Stop> zones = new List<Stop>();
            private readonly List<(Stop site, string[] cars)> groups = new List<(Stop, string[])>();
            private int restored, moved, required, switches, integrity;
            private float gust, timeNeeded, nextSwap;
            private Vector3 firePosition;
            internal string Summary { get; private set; } = "";
            internal string ActionName => Current == Event.Grid
                ? "Перевести стрелку" : Current == Event.Fire ? "Тушить" : "Начать работы";

            private Work Assign(Job job, int id, Stop a = null, Stop b = null)
            {
                var t = Train(id);
                var w = new Work
                {
                    Type = job,
                    Id = id,
                    Key = t.Cab.Key,
                    A = a,
                    B = b,
                    Goal = a,
                    Created = Time.realtimeSinceStartup,
                    Count = t.Wagons.Length,
                    Load = t.Cab.Goods,
                    Previous = t.Speed
                };
                crew.Add(w);
                return w;
            }

            private static bool Tank(PlayerSnapshot t) => t?.WagonVisualNames != null && Array.Exists(t.WagonVisualNames, TankCar);

            private static bool TankCar(string name) => name != null &&
                    (name.IndexOf("rom3m_cisterna", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     name.IndexOf("rom3m", StringComparison.OrdinalIgnoreCase) >= 0 &&
                     name.IndexOf("cist", StringComparison.OrdinalIgnoreCase) >= 0);

            private string PlanScenario(Event kind, List<int> ids, float now, out int limit)
            {
                ClearScenario();
                limit = 0;
                int max = kind == Event.Fire || kind == Event.Lost || kind == Event.Fragile ? 4 :
                    kind == Event.Blizzard ? 6 : 8;
                if (ids.Count < 2 || people > max) return "Для сценария нужно от 2 до " + max + " игроков с поездами.";
                if (kind == Event.Night && lan.Players.Exists(p => !p.Away && lan.ActiveTrain(p.Id)?.Collided == true))
                    return "Сначала восстановите сошедший состав.";
                integrity = 100;
                timeNeeded = 0;
                string error = null;
                switch (kind)
                {
                    case Event.Fire:
                        if (!PlanFire(ids)) error = "Нет доступного движущегося поезда ИИ.";
                        break;
                    case Event.Grid:
                        if (!PlanGrid(ids)) error = "Нужны тепловоз, диспетчер и два электрифицированных узла со стрелками.";
                        break;
                    case Event.Blizzard:
                        if (!PlanBlizzard(ids)) error = "Нужны зимняя карта, снегоочиститель, тепловоз и движущийся поезд ИИ.";
                        gust = now + 90;
                        break;
                    case Event.Lost:
                        if (!PlanLost(ids)) error = "Нужны локомотив, два свободных участка между станциями и станция доставки.";
                        break;
                    case Event.Mass:
                    case Event.Night:
                        foreach (int id in ids)
                        {
                            var c = Train(id).Cab;
                            if (kind == Event.Mass && !c.Passenger) continue;
                            var options = routes.Local(c, kind == Event.Mass ? true : (bool?)null);
                            var a = options.Find(s => !s.Contains(c) && !crew.Exists(x => x.A.Number == s.Number)) ??
                                options.Find(s => !crew.Exists(x => x.A.Number == s.Number)) ??
                                options.Find(s => !crew.Exists(x => x.A == s));
                            if (a == null) continue;
                            var b = options.Find(s => s.Number != a.Number && !crew.Exists(x => x.B == s) &&
                                !float.IsInfinity(routes.From(c, Mid(a)).To(s)));
                            if (b == null) continue;
                            var w = Assign(kind == Event.Mass ? Job.Shuttle : Job.Night, id, a, b);
                            w.Runs = kind == Event.Mass ? 2 + (ids.Count - 1) / 3 : 1;
                            if (kind == Event.Mass) required += w.Runs * 100;
                        }
                        if (crew.Count < 2 || kind == Event.Mass && crew.TrueForAll(w => w.A.Number == crew[0].A.Number))
                            error = kind == Event.Mass ? "Нужны пассажирские составы и несколько станций посадки." :
                                "Нужны два поезда с доступными ночными маршрутами.";
                        else if (kind == Event.Mass)
                        {
                            int extra = ids.Count - crew.Count;
                            for (int i = 0; i < extra; i++) { crew[i % crew.Count].Runs++; required += 100; }
                        }
                        break;
                    case Event.Fragile:
                        if (!PlanFragile(ids)) error = "Нужны гружёный поезд, сопровождение и свободный боковой путь.";
                        break;
                    case Event.Last:
                        if (!ids.Exists(id => routes.Local(Train(id).Cab).Exists(s => !s.Contains(Train(id).Cab))))
                            return "Нет доступных станций для смены.";
                        routes.ClearJourneys();
                        BeginShift(now);
                        return null;
                }
                if (error != null) return error;
                foreach (int id in ids)
                {
                    if (crew.Exists(w => w.Id == id)) continue;
                    var cab = Train(id).Cab;
                    var local = routes.Local(cab);
                    var a = local.Find(s => !s.Contains(cab) && !crew.Exists(w => w.A == s || w.B == s));
                    if (kind == Event.Fragile)
                    {
                        var main = crew[0];
                        var mainCab = Train(main.Id).Cab;
                        var line = routes.From(mainCab).Path(Mid(main.A));
                        var corridor = new HashSet<int>(line);
                        var along = local.Find(s => corridor.Contains(Mid(s)) && !s.Contains(cab) &&
                            !crew.Exists(other => other.A == s || other.B == s));
                        if (along != null && routes.From(cab).To(along) <= Mathf.Max(6000, routes.From(mainCab).To(main.A)))
                            a = along;
                    }
                    if (a == null) continue;
                    // Electric reserve crews cannot reach a new site during an outage.
                    if (kind == Event.Grid && cab.Power != 0) continue;
                    Assign(Job.Patrol, id, a);
                }
                foreach (var w in crew)
                {
                    if (w.A == null) continue;
                    var c = Train(w.Id).Cab;
                    float dist = routes.From(c).To(w.A);
                    if (float.IsInfinity(dist) && (kind == Event.Fire || kind == Event.Lost)) continue;
                    if (w.B != null)
                    {
                        float leg = routes.From(c, Mid(w.A)).To(w.B);
                        dist += leg * Mathf.Max(1, 2 * w.Runs - 1);
                    }
                    if (float.IsInfinity(dist)) return "Между точками задания нет доступного маршрута.";
                    timeNeeded = Mathf.Max(timeNeeded, dist / (w.Type == Job.Haul ? 17 : 23) + 60 * w.Runs);
                }
                limit = Mathf.CeilToInt(720 + timeNeeded * (kind == Event.Grid || kind == Event.Lost ? 2 : 1.4f));
                routes.ClearJourneys();
                return null;
            }

            private IEnumerable<DummyTrain> MovingTargets()
            {
                var list = new List<DummyTrain>();
                foreach (var dt in UnityEngine.Object.FindObjectsOfType<DummyTrain>())
                {
                    if (!dt.isActiveAndEnabled || dt.made_from_maintrain || dt.train_hidden || dt.train_collided || dt.brakedown_train_running ||
                       dt.convert_to_freetrain_running || dt.station || dt.speed < 1 || dt.service_train ||
                       dt.Real_wagon_count < 2 || dt.wagon == null || dt.wagon[0] == null ||
                       dt.cur < 0 || dt.cur >= PathAnalizer.PA.points.Length || NearPlayer(dt.pos, 150)) continue;
                    list.Insert(random.Next(list.Count + 1), dt);
                }
                return list;
            }

            private bool PlanFire(List<int> ids)
            {
                DummyTrain target = null;
                foreach (var candidate in MovingTargets())
                {
                    if (!ids.Exists(id => !float.IsInfinity(routes.From(Train(id).Cab).Distance[candidate.cur]))) continue;
                    if (target == null) target = candidate;
                    if (candidate.Real_wagon_count >= 60 ||
                        !routes.HasTowDestination(candidate.cur, TowLength(candidate))) continue;
                    target = candidate;
                    break;
                }
                if (target == null) return false;
                burningAi = target;
                fireSpeed = target.speed;
                var site = routes.Site(target.cur);
                firePosition = site.Target = target.pos;
                foreach (int id in ids) Assign(Job.Water, id, site);
                return true;
            }

            private static void AddSwitches(Work w, int[] path)
            {
                var pa = PathAnalizer.PA;
                for (int i = 0; i + 1 < path.Length; i++)
                {
                    int p = path[i];
                    if (pa.is_switch[p] < 0) continue;
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        pa.get_next_point_with_defined_switch_state(p, sign, false, out _, out int straight, out _);
                        pa.get_next_point_with_defined_switch_state(p, sign, true, out bool passed, out int branch, out _);
                        if (passed && straight != branch && (path[i + 1] == straight || path[i + 1] == branch))
                            w.Switches.Add((p, (byte)(path[i + 1] == branch ? 1 : 0)));
                    }
                }
            }

            private bool PlanGrid(List<int> ids)
            {
                int dispatcher = ids.FindIndex(i => Train(i).Cab.Power != 0);
                if (dispatcher < 0) dispatcher = ids.Count - 1;
                int signal = ids[dispatcher];
                Assign(Job.Signal, signal);
                foreach (int id in ids)
                {
                    var c = Train(id).Cab;
                    if (id == signal || c.Power != 0) continue;
                    foreach (var a in routes.Local(c, null, true))
                    {
                        if (a.Contains(c) || zones.Exists(z => z.Number == a.Number)) continue;
                        var w = Assign(Job.Supply, id, a);
                        AddSwitches(w, routes.From(c).Path(Mid(a)));
                        if (w.Switches.Count == 0) { crew.Remove(w); continue; }
                        w.Order = zones.Count;
                        zones.Add(a);
                        break;
                    }
                }
                if (zones.Count == 1)
                {
                    var w = crew[1];
                    var c = Train(w.Id).Cab;
                    var tree = routes.From(c, Mid(w.A));
                    foreach (var b in routes.Local(c, null, true))
                    {
                        if (b.Number == w.A.Number) continue;
                        var test = new Work();
                        AddSwitches(test, tree.Path(Mid(b)));
                        if (test.Switches.Count == 0) continue;
                        w.B = b;
                        zones.Add(b);
                        break;
                    }
                }
                return zones.Count >= 2;
            }

            private bool PlanFragile(List<int> ids)
            {
                foreach (int id in ids)
                {
                    var c = Train(id).Cab;
                    if (!c.Freight) continue;
                    foreach (var a in routes.Local(c, false))
                    {
                        if (a.Contains(c) || a.Number == c.Station) continue;
                        var line = routes.From(c).Path(Mid(a));
                        if (line.Length < 4) continue;
                        var main = new HashSet<int>(line);
                        foreach (int pilot in ids)
                        {
                            if (pilot == id) continue;
                            var escort = Train(pilot).Cab;
                            var entry = routes.From(escort);
                            var sidings = routes.Local(escort);
                            for (int i = line.Length / 2; i < line.Length - 1; i++)
                            {
                                int point = line[i];
                                if (PathAnalizer.PA.is_switch[point] >= 0 || float.IsInfinity(entry.Distance[point]) ||
                                    entry.Distance[point] < 100 || routes.From(c).Distance[point] < 100) continue;
                                var refuge = sidings.Find(s => s != a && !s.Contains(escort) && !main.Contains(Mid(s)) &&
                                    (s.Target - PathAnalizer.PA.points[point]).sqrMagnitude > 10000);
                                if (refuge == null) continue;
                                if (float.IsInfinity(routes.From(escort, point).To(refuge))) continue;
                                Assign(Job.Haul, id, a);
                                Assign(Job.Escort, pilot, routes.Site(point), refuge);
                                return true;
                            }
                        }
                    }
                }
                return false;
            }

            private static string[] GroupCars(FreeTrain train)
            {
                var names = new string[train.Real_wagon_count];
                for (int i = 0; i < names.Length; i++)
                    names[i] = GhostTrain.CleanWagonName(train.wagon[i].name) + "|";
                return names;
            }

            private bool PlanLost(List<int> ids)
            {
                foreach (int id in ids)
                {
                    var train = Train(id);
                    var c = train.Cab;
                    if (!c.Loco || c.Passenger || !c.CanCouple) continue;
                    groups.Clear();
                    int start = c.Point;
                    timeNeeded = 0;
                    PlanSearchCars(ids, id, train, ref start);
                    int total = groups.Count;
                    if (groups.Count < 2) continue;
                    var target = routes.Local(c).Find(s => s.Length >= c.Length + total * 25 && !s.Contains(c) &&
                        !float.IsInfinity(routes.From(c, start).To(s)));
                    if (target == null) continue;
                    timeNeeded += routes.From(c, start).To(target) / 20;
                    // Search circles are hints only. No driver owns a wagon.
                    for (int i = 0; i < ids.Count; i++)
                    {
                        int index = i % total;
                        Assign(Job.Scout, ids[i], groups[index].site).Index = index;
                    }
                    return true;
                }
                return false;
            }

            private bool PlanBlizzard(List<int> ids)
            {
                var sd = Snowdrifts.SD;
                if (sd == null || SnowLeft() > 0 || sd.generateSnowdrifts_running || clearingSnow || !TowSlotAvailable()) return false;
                foreach (int tow in ids)
                {
                    var c = Train(tow).Cab;
                    if (!c.Loco || c.Power != 0 || c.Plow || !c.CanCouple) continue;
                    var dest = routes.Local(c);
                    foreach (var ft in MovingTargets())
                    {
                        if (ft.Real_wagon_count + Train(tow).Wagons.Length > 60 || float.IsInfinity(routes.From(c).Distance[ft.cur])) continue;
                        var a = routes.Site(ft.cur);
                        a.Target = ft.pos;
                        var b = dest.Find(s => s.Length >= c.Length + 25 * ft.Real_wagon_count && !s.Contains(c) &&
                            (s.Target - a.Target).sqrMagnitude > 250000 && !float.IsInfinity(routes.From(c, ft.cur).To(s)));
                        if (b == null) continue;
                        int[] path = routes.From(c, ft.cur).Path(Mid(b));
                        foreach (int id in ids)
                        {
                            var plow = Train(id).Cab;
                            if (!plow.Plow || id == tow) continue;
                            var approach = routes.From(plow);
                            int best = -1;
                            float distance = float.PositiveInfinity;
                            for (int i = 1; i + 1 < path.Length; i++)
                            {
                                int point = path[i];
                                var pa = PathAnalizer.PA;
                                if (approach.Distance[point] >= distance || pa.is_switch[point] >= 0 ||
                                    pa.check_point_is_on_station(point, 3) ||
                                    crew.Exists(w => (w.A.Target - pa.points[point]).sqrMagnitude < 40000)) continue;
                                int next = pa.get_next_point(point, 1);
                                if (next != path[i - 1] && next != path[i + 1]) continue;
                                best = point;
                                distance = approach.Distance[point];
                            }
                            if (best >= 0 && SnowBank(best)) Assign(Job.Sweep, id, routes.Site(best));
                        }
                        if (crew.Count != 0)
                        {
                            towAi = ft;
                            Assign(Job.Pull, tow, a, b);
                            return true;
                        }
                    }
                }
                return false;
            }

            private bool SnowBank(int point)
            {
                var sd = Snowdrifts.SD;
                if (sd == null || sd.generateSnowdrifts_running || !(SdPoolField?.GetValue(sd) is Snowdrift[] pool)) return false;
                var pa = PathAnalizer.PA;
                int next = pa.get_next_point(point, 1);
                if (next < 0 || next >= pa.points.Length || next == point) return false;
                int count = Mathf.Clamp((int)(Vector3.Distance(pa.points[point], pa.points[next]) / 4), 1, 6 + people * 2);
                int first = drifts.Count;
                foreach (var o in pool)
                {
                    if (o == null || o.gameObject.activeSelf) continue;
                    o.transform.position = Vector3.Lerp(pa.points[point], pa.points[next], (drifts.Count - first + .5f) / count);
                    o.SetOpacity(.95f);
                    o.gameObject.SetActive(true);
                    o.ReInit();
                    o.SetPos();
                    drifts.Add(o);
                    if (drifts.Count - first >= count) break;
                }
                if (drifts.Count > first) lan.SyncRoadEventsHost(true);
                return drifts.Count > first;
            }
        }
    }
}
