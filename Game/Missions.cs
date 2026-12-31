using System;
using System.Collections.Generic;
using ElectricTrainsLan.Game;
using UnityEngine;
using Stop = ElectricTrainsLan.Game.MissionRoutes.Stop;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        internal sealed partial class Dispatch
        {
            private enum Role { Door, Delay, Reserve, Evacuation, Repair, Secure, Support, Freight, Plow, Rescue }
            private sealed class Duty
            {
                internal Role Role;
                internal int Owner, Key, Stage, Seconds, Load, MaxLoad;
                internal Stop TowFrom;
                internal FreeTrain TowTarget;
                internal bool Collect;
                internal Stop From, To;
                internal float Work;
                internal bool Done, Started;
            }

            private readonly List<Duty> duties = new List<Duty>();
            private readonly int[] openCab = new int[8];
            private readonly System.Random random = new System.Random();
            private MissionRoutes routes;
            private float nextRoll, nextCheck, lastTick, deadline, cooldown, startedAt;
            private int people;
            private bool rerouted;

            private PlayerSnapshot Train(int id)
            {
                var member = lan.FindPlayer(id);
                if (member == null || member.Away || !member.Ready) return null;
                var state = lan.ActiveTrain(id);
                if (state == null || state.Collided || state.Cab.Key == 0 ||
                    (id != 0 && Time.realtimeSinceStartup - member.LastStateAt > 3)) return null;
                return state;
            }

            private bool Roll(double percent) => random.NextDouble() * 100 < percent;

            internal void Tick(float now)
            {
                if (lan.Mode != LanMode.Host || now < nextCheck || !lan.IsLevelReady) return;
                nextCheck = now + .2f;
                float elapsed = Mathf.Clamp(now - lastTick, 0, .5f);
                lastTick = now;
                people = ActiveCount();
                if (Preparing) CheckPreparation(now);
                else if (Scenario) AdvanceScenario(now, elapsed);
                else if (Current != Event.None) Advance(now, elapsed);
                // One roll per opening, never one per snapshot or render frame.
                foreach (var p in lan.Players)
                {
                    if (p.Id < 0 || p.Id >= openCab.Length) continue;
                    var t = Train(p.Id);
                    int key = t != null && t.Cab.Passenger && t.Doors && t.Speed < .15f ? t.Cab.Key : 0;
                    bool opened = key != 0 && key != openCab[p.Id];
                    openCab[p.Id] = key;
                    if (!opened || !Automatic(now) || !Layout() || routes.At(t.Cab)?.Passenger != true) continue;
                    bool door = Roll(Chance((int)Event.Door));
                    bool delay = Roll(Chance((int)Event.Delay));
                    if (door && (!delay || random.Next(2) == 0)) Start(Event.Door, p.Id, true, now);
                    else if (delay) Start(Event.Delay, p.Id, true, now);
                }
                if (now >= nextRoll)
                {
                    nextRoll = now + 60f;
                    if (Automatic(now))
                    {
                        // Independent draws. Shuffle successful requests to avoid a fixed priority.
                        var candidates = new List<Event>();
                        for (int i = (int)Event.Cancelled; i <= (int)Event.Last; i++)
                            if (Roll(Chance(i))) candidates.Add((Event)i);
                        while (candidates.Count != 0 && Current == Event.None)
                        {
                            int i = random.Next(candidates.Count);
                            var reason = Start(candidates[i], -1, true, now);
                            if (reason != null && (candidates[i] == Event.Blackout || candidates[i] == Event.Blizzard && Snowdrifts.SD == null)) Prepare(candidates[i], -1, reason);
                            candidates.RemoveAt(i);
                        }
                    }
                    if (!lan.DisableRandomEvents && people > 0 && !Scenario) RollGameEvents();
                }
                if (now >= nextSync)
                {
                    Send();
                    nextSync = now + (Current == Event.None ? 5 : .5f);
                }
            }

            private float Scale => Mathf.Clamp01((people - 1) / 7f);
            private int ActiveCount()
            {
                int count = 0;
                foreach (var p in lan.Players) if (p.Ready && !p.Away) count++;
                return count;
            }
            private bool Automatic(float now) => !lan.DisableRandomEvents && now >= cooldown && Current == Event.None;

            private bool Layout()
            {
                if (routes != null) return true;
                var pa = PathAnalizer.PA;
                if (pa == null || pa.stations == null || pa.points == null || pa.station_type == null ||
                    pa.station_border == null || pa.electricity == null || pa.electricity_type == null) return false;
                routes = new MissionRoutes(pa, random);
                return true;
            }

            private Duty Give(Role role, int id, Stop from, Stop to = null, int seconds = 0)
            {
                var d = new Duty
                {
                    Role = role,
                    Owner = id,
                    Key = Train(id).Cab.Key,
                    From = from,
                    To = to,
                    Seconds = seconds
                };
                duties.Add(d);
                return d;
            }

            private string Start(Event kind, int requester, bool auto, float now)
            {
                if (!Layout()) return "Пути карты ещё не загружены.";
                var ids = new List<int>();
                foreach (var member in lan.Players)
                    if (Train(member.Id) != null) ids.Add(member.Id);
                people = ActiveCount();
                if (ids.Count == 0) return "Дождитесь загрузки поездов.";
                if (ids.Remove(requester)) ids.Insert(0, requester);
                else if (auto && ids.Count > 1)
                {
                    int i = random.Next(ids.Count);
                    (ids[0], ids[i]) = (ids[i], ids[0]);
                }
                duties.Clear();
                rerouted = false;
                skipped = false;
                int limit = 900;
                switch (kind)
                {
                    case Event.Door:
                    case Event.Delay:
                        foreach (int id in ids)
                        {
                            if (auto && id != requester) continue;
                            var t = Train(id);
                            if (!t.Cab.Passenger) continue;
                            var stop = auto ? routes.At(t.Cab) : routes.Choices(t.Cab, true).Find(s => s.Passenger);
                            if (stop == null) continue;
                            Give(kind == Event.Door ? Role.Door : Role.Delay, id, stop, null,
                                kind == Event.Door ? 15 + people : random.Next(30, 61));
                            break;
                        }
                        if (duties.Count == 0) return "Нужен пассажирский поезд с доступной платформой.";
                        break;
                    case Event.Cancelled:
                    case Event.Evacuate:
                        foreach (int id in ids)
                        {
                            var cab = Train(id).Cab;
                            if (!cab.Passenger) continue;
                            var options = routes.Choices(cab, true);
                            var from = options.Find(s => duties.Count == 0 ||
                                (s.Number == duties[0].From.Number && !duties.Exists(d => d.From == s)));
                            if (from == null) continue;
                            var to = options.Find(s => s.Number != from.Number && !duties.Exists(d => d.To == s));
                            if (to == null) continue;
                            Give(kind == Event.Cancelled ? Role.Reserve : Role.Evacuation, id, from, to,
                                kind == Event.Cancelled ? 10 : 12 + 2 * people);
                            if (kind == Event.Cancelled || duties.Count >= (people + 1) / 2) break;
                        }
                        if (duties.Count == 0) return "Нужны пассажирский поезд и две доступные пассажирские станции.";
                        limit = kind == Event.Cancelled ? 1200 : 900;
                        break;
                    case Event.Blackout:
                        if (!PlanRepair(ids)) return "Нужна АДМ-1.3 с выездом на электрифицированный путь.";
                        foreach (int id in ids)
                        {
                            var cab = Train(id).Cab;
                            if (id == duties[0].Owner || cab.Power != 0) continue;
                            var options = routes.Choices(cab, null, true);
                            var stop = options.Find(s => !duties.Exists(d => d.From == s));
                            if (stop == null) continue;
                            if (duties.Count < 3) PlanTow(Give(Role.Support, id, stop, null, 12), cab);
                        }
                        foreach (int id in ids)
                            if (id != duties[0].Owner && Train(id).Cab.Power != 0) Give(Role.Secure, id, null, null, 5);
                        limit = 0;
                        break;
                    case Event.Cargo:
                        foreach (int id in ids)
                        {
                            var cab = Train(id).Cab;
                            if (!cab.Freight) continue;
                            var options = routes.Choices(cab, false);
                            if (options.Count == 0) continue;
                            var first = options.Find(s => !s.Contains(cab) && options.Exists(o =>
                                o.Number != s.Number && !o.Contains(cab))) ?? options.Find(s => s.Contains(cab));
                            if (first == null) continue;
                            var reroute = options.Find(s => s.Number != first.Number && !s.Contains(cab) &&
                                !duties.Exists(d => d.To == s));
                            if (reroute == null) continue;
                            var d = Give(Role.Freight, id, first, reroute, 8);
                            d.Load = Mathf.Min(cab.Goods, 2 + people);
                            if (duties.Count >= 3) break;
                        }
                        if (duties.Count == 0) return "Нужны гружёные вагоны и две доступные грузовые станции.";
                        PlanSplit(ids);
                        limit = 1200;
                        break;
                    case Event.Snow:
                        if (people < 2) return "«Снежный плен» требует минимум двух игроков.";
                        if (Snowdrifts.SD == null) return "Выберите зиму и включите осадки на карте.";
                        if (clearingSnow) return "Сначала расчистите текущие заносы.";
                        if (!PlanSnow(ids)) return "Нужны снегоочиститель, отдельный пассажирский поезд и общий путь к платформе.";
                        break;
                    default:
                        string error = PlanScenario(kind, ids, now, out limit);
                        if (error != null) { ClearSnow(); ClearScenario(); return error; }
                        break;
                }

                Preparing = false;
                Current = kind;
                startedAt = lastTick = now;
                deadline = limit == 0 ? 0 : now + limit;
                Remaining = limit;
                revision++;
                if (kind == Event.Blizzard) BeginTow(now);
                if (kind == Event.Blackout) AddFault(duties[0].From, true);
                Send();
                Message(Titles[(int)kind] + "  •  J — обязанности");
                return null;
            }

            private void PlanSplit(List<int> ids)
            {
                if (duties.Count != 1) return;
                var lead = duties[0];
                var cargo = Train(lead.Owner).Cab;
                if (cargo.Goods < 2) return;
                foreach (var id in ids)
                {
                    var helper = Train(id).Cab;
                    if (!helper.Loco || helper.Passenger || helper.Goods > 0 || helper.Plow ||
                        !routes.Reaches(helper, lead.From)) continue;
                    int share = Mathf.Min(cargo.Goods / 2, people);
                    var delivery = routes.Choices(helper, false).Find(s => s.Number != lead.From.Number &&
                        s != lead.To && s.Length >= helper.Length + 25 * share);
                    if (delivery == null) continue;
                    var pickup = Give(Role.Freight, id, lead.From, delivery, 8);
                    pickup.Collect = true;
                    pickup.Load = share;
                    lead.MaxLoad = cargo.Goods - share;
                    lead.Load = Mathf.Min(lead.MaxLoad, lead.Load);
                    break;
                }
            }

            private void PlanTow(Duty d, CabReport diesel)
            {
                var scene = GetSceneTrains(controls.CTRL);
                if (scene == null || diesel.Tow || !diesel.Loco) return;
                foreach (var go in scene)
                {
                    var ft = go == null ? null : go.GetComponent<FreeTrain>();
                    if (ft == null || !ft.isActiveAndEnabled || !ft.allow_train_connect || ft.train_collided ||
                        ft.maintrainMirror == null || !ft.maintrainMirror.is_electric || ft.speed > .15f ||
                        ft.Real_wagon_count <= 0 || lan.hiddenSceneFreeTrains.Contains(ft) ||
                        ft.Real_wagon_count + Train(d.Owner).Wagons.Length > 60 ||
                        duties.Exists(other => other.TowTarget == ft)) continue;
                    var source = routes.ParkedAt(ft);
                    if (source == null || source.Number == d.From.Number || !routes.Reaches(diesel, source) ||
                        ft.maintrainMirror.length + diesel.Length > d.From.Length) continue;
                    d.TowFrom = source;
                    d.TowTarget = ft;
                    break;
                }
            }

            private void End(string text, int reward)
            {
                Points += reward;
                string result = Titles[(int)Current] + "  •  " + text;
                if (Current == Event.Last && !Preparing) result += RecordShift();
                Preparing = false;
                ClearScenario();
                if (reward > 0) result += "  +" + reward;
                Current = Event.None;
                DieselPoint = -1;
                ClearFault();
                ClearSnow();
                lighting.Restore();
                duties.Clear();
                Remaining = 0;
                cooldown = Time.realtimeSinceStartup + 30;
                revision++;
                Send();
                lan.SyncRoadEventsHost(true);
                Message(result);
            }
        }
    }
}
