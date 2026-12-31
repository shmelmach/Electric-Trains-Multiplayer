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
            private readonly HashSet<int> discovered = new HashSet<int>();
            private static bool CloseTo(PlayerSnapshot train, Stop stop, float meters)
            {
                foreach (var wagon in train.Wagons)
                    if ((wagon.Position - stop.Target).sqrMagnitude <= meters * meters) return true;
                return false;
            }

            private Work DispatchTarget() => crew.Find(w => !w.Done && w.Type == Job.Supply && w.Order == restored);

            private void ScenarioAction(int player)
            {
                var job = crew.Find(w => w.Id == player && !w.Done);
                var train = Train(player);
                if (job == null || train == null || train.Cab.Key != job.Key) return;
                if (job.Type == Job.Signal)
                {
                    var route = DispatchTarget();
                    if (route == null || route.Index >= route.Switches.Count) return;
                    var (p, state) = route.Switches[route.Index];
                    var pa = PathAnalizer.PA;
                    int index = pa.is_switch[p], block = pa.points_block[p];
                    var states = GetSwitchStates(pa);
                    if (states == null || index < 0 || index >= states.Length || block < 0 || block >= pa.blocks.Length ||
                        pa.blocks_reserve == null || block >= pa.blocks_reserve.Length) return;
                    if (states[index] != state)
                    {
                        if (pa.blocks[block] != -1 || pa.blocks_reserve[block] != -1)
                        {
                            Message("Стрелка занята. Дождитесь освобождения участка.", player);
                            return;
                        }
                        pa.switch_switch_to_state(index, state, player == 0 ? 0 : PeerStart(player));
                        lan.NotifyLocalSwitchChanged(index);
                    }
                    if (states[index] == state) { route.Index++; switches++; }
                }
                else if (job.Type == Job.Water && !crew.Exists(w => w.Active))
                {
                    if (WaterReady(train, job.A)) job.Active = true;
                    else Message("Остановите цистерну РОМ-3М в пределах 100 м от огня.", player);
                }
                else if (Current == Event.Last && WorkAtSite(job, train)) job.Active = true;
                nextSync = 0;
            }

            private bool Compatible(Work w, PlayerSnapshot t)
            {
                var c = t.Cab;
                switch (w.Type)
                {
                    case Job.Supply: case Job.Power: if (c.Power != 0) return false; break;
                    case Job.Sweep: if (!c.Plow) return false; break;
                    case Job.Pull:
                        if ((Current == Event.Blizzard && c.Power != 0) || !c.Loco || !c.CanCouple) return false;
                        if (w.Stage == 0 && towAi != null && (t.Wagons.Length + towAi.Real_wagon_count > 60 ||
                            c.Length + TowLength(towAi) > w.B.Length)) return false;
                        break;
                    case Job.Shuttle: if (!c.Passenger) return false; break;
                    case Job.Haul: if (!c.Freight || c.Goods < w.Load) return false; break;
                    case Job.Signal: return true;
                }
                bool Reach(Stop s) => s == null || (s.Repair ? !float.IsInfinity(routes.From(c).To(s)) : routes.Reaches(c, s));
                if (w.Type == Job.Pull && w.Stage > 0) return t.Wagons.Length >= w.Count && Reach(w.B);
                return Reach(w.A) && Reach(w.B);
            }

            private void ReplaceCrew(float now)
            {
                if (now < nextSwap) return;
                nextSwap = now + 1;
                foreach (var w in crew)
                {
                    if (w.Done) continue;
                    var old = Train(w.Id);
                    var member = lan.FindPlayer(w.Id);
                    if (old != null && old.Cab.Key == w.Key || old == null && member != null && member.Ready && !member.Away &&
                        lan.ActiveTrain(w.Id)?.Collided != true) continue;
                    w.Id = -1;
                    w.Active = false;
                    w.Wait = 0;
                }
                // Release all switched cabs before looking for replacements. Two
                // drivers may exchange engines within the same network tick.
                foreach (var w in crew)
                {
                    if (w.Done || w.Id >= 0) continue;
                    foreach (var p in lan.Players)
                    {
                        if (crew.Exists(x => x.Id == p.Id && !x.Done && x.Type != Job.Patrol)) continue;
                        var t = Train(p.Id);
                        if (t == null || !Compatible(w, t)) continue;
                        var reserve = crew.Find(x => x.Id == p.Id && !x.Done && x.Type == Job.Patrol);
                        if (reserve != null)
                        {
                            if (w.Type == Job.Patrol) continue;
                            reserve.Done = true;
                        }
                        w.Id = p.Id;
                        if (w.Type == Job.Escort && w.Key != t.Cab.Key) w.Stage = 0;
                        w.Key = t.Cab.Key;
                        w.Previous = t.Speed;
                        if (w.Type == Job.Pull && w.Stage == 0) w.Count = t.Wagons.Length;
                        if (w.Type == Job.Supply)
                        {
                            w.Switches.Clear();
                            w.Index = 0;
                            AddSwitches(w, routes.From(t.Cab).Path(Mid(w.A)));
                        }
                        Message(JobNames[(int)w.Type] + " • замена • " + p.Name);
                        nextSync = 0;
                        break;
                    }
                    routes.ClearJourneys();
                }
            }

            // Follow the rail under the cab so a train stopped on a parallel track cannot clear the route.
            private static bool Inspecting(PlayerSnapshot train, Stop site)
            {
                if (Mathf.Abs(train.Speed) >= .15f || !CloseTo(train, site, 65)) return false;
                var pa = PathAnalizer.PA;
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    int point = train.Cab.Point, direction = sign;
                    float left = 65f;
                    for (int step = 0; step < 40 && left >= 0 && point >= 0 && point < pa.points.Length; step++)
                    {
                        if (point == site.Low) return true;
                        pa.get_next_point(point, direction, out int next, out int nextDirection);
                        if (next < 0 || next >= pa.points.Length || next == point) break;
                        left -= Vector3.Distance(pa.points[point], pa.points[next]);
                        point = next;
                        direction = nextDirection;
                    }
                }
                return false;
            }

            private void AdvanceScenario(float now, float dt)
            {
                if (Current == Event.Last) { AdvanceShift(now, dt); return; }
                Remaining = Mathf.CeilToInt(deadline - now);
                if (Remaining <= 0)
                {
                    if (OfferTow && crew.TrueForAll(w => w.Done)) End("Пожар потушен", 3000 + people * 500);
                    else End("Время вышло", 0);
                    return;
                }
                if (Current == Event.Night && lan.Players.Exists(p => !p.Away && lan.ActiveTrain(p.Id)?.Collided == true))
                { End("Авария во время ночной смены", 0); return; }
                spraying = false;
                if (!UpdateRescue(now)) return;
                if (Current == Event.Lost) { AdvanceSearch(); return; }
                if (Current == Event.Fire && burningAi != null && !OfferTow)
                {
                    AdvanceFire(now, dt);
                    return;
                }
                ReplaceCrew(now);
                if (Current == Event.Blizzard && now >= gust)
                {
                    gust = now + 90;
                    var plows = crew.FindAll(w => w.Type == Job.Sweep);
                    var plow = plows[random.Next(plows.Count)];
                    if (SnowLeft() == 0 && !crew.Find(w => w.Type == Job.Pull).Done && Roll(30))
                    {
                        ClearSnow();
                        if (SnowBank(plow.A.Low))
                        {
                            plow.Done = false;
                            Message("Метель снова закрыла перегон.");
                        }
                    }
                }
                foreach (var w in crew)
                {
                    if (w.Done) continue;
                    var t = Train(w.Id);
                    if (t == null || t.Cab.Key != w.Key) continue;
                    bool here = Stopped(t, w.A);
                    bool HoldFor(bool condition, float seconds)
                    {
                        w.Wait = condition ? w.Wait + dt : 0;
                        return w.Wait >= seconds;
                    }
                    w.Goal = w.A;
                    switch (w.Type)
                    {
                        case Job.Signal:
                            var target = DispatchTarget();
                            if (target == null) { w.Done = true; break; }
                            if (target.Index < target.Switches.Count)
                            {
                                var sw = target.Switches[target.Index];
                                w.Goal = routes.Site(sw.point);
                                w.Text = "J • стрелка №" + PathAnalizer.PA.is_switch[sw.point] +
                                    (sw.state == 0 ? " прямо" : " на ответвление") + " • " + (target.Index + 1) + "/" + target.Switches.Count;
                            }
                            else { w.Text = "Маршрут готов • " + Place(target.A); w.Goal = target.A; }
                            break;
                        case Job.Supply:
                            bool go = w.Order == restored && w.Index == w.Switches.Count;
                            w.Text = "Оборудование → " + Place(w.A) + (go ? " • выгрузка 12 с" : " • ждите диспетчера");
                            if (HoldFor(go && here && t.Cab.Power == 0, 12))
                            {
                                restored++;
                                Message("Включён район " + Place(w.A));
                                if (w.B == null) w.Done = true;
                                else
                                {
                                    var path = routes.From(t.Cab, Mid(w.A)).Path(Mid(w.B));
                                    w.Switches.Clear();
                                    AddSwitches(w, path);
                                    w.Order++;
                                    w.A = w.B;
                                    w.B = null;
                                    w.Index = 0;
                                    w.Wait = 0;
                                }
                            }
                            break;
                        case Job.Sweep:
                            if (SnowLeft() > 0)
                            {
                                float nearest = float.MaxValue;
                                foreach (var bank in drifts)
                                {
                                    if (bank == null || bank.IsClear()) continue;
                                    float dist = (bank.transform.position - w.A.Target).sqrMagnitude;
                                    if (dist >= nearest) continue;
                                    nearest = dist;
                                    w.Goal = new Stop { Low = -1, High = -1, Target = bank.transform.position, Repair = true };
                                }
                            }
                            w.Text = SnowLeft() > 0 ? "Расчистите перегон • заносов " + SnowLeft() : "Путь открыт. Дежурьте до окончания буксировки";
                            w.Done = SnowLeft() == 0 && crew.Find(x => x.Type == Job.Pull).Done;
                            break;
                        case Job.Pull:
                            AdvanceTow(w, t, now);
                            break;
                        case Job.Shuttle:
                        case Job.Night:
                            bool load = w.Stage == 0;
                            w.Goal = load ? w.A : w.B;
                            bool night = w.Type == Job.Night;
                            w.Text = (night ? "Остановка " : load ? "Посадка " : "Высадка ") + Place(w.Goal) +
                                (night ? " • 6 с" : " • откройте двери • рейсов " + w.Runs);
                            if (HoldFor(Stopped(t, w.Goal) && (night || t.Doors), night ? 6 : 10))
                            {
                                w.Wait = 0;
                                w.Stage = load ? 1 : 0;
                                if (!load) { moved += 100; w.Done = --w.Runs <= 0; }
                            }
                            break;
                        case Job.Escort:
                            if (w.Stage == 0)
                            {
                                w.Text = "Осмотрите путь • кабина до 65 м от метки, стоянка 5 с";
                                if (HoldFor(Inspecting(t, w.A), 5))
                                { w.Stage = 1; w.Wait = 0; nextSync = 0; }
                            }
                            else
                            {
                                w.Goal = w.B;
                                w.Text = "Освободите перегон • " + Place(w.B) + " • остановка 5 с";
                                w.Done = HoldFor(Stopped(t, w.B) && !CloseTo(t, w.A, 65), 5);
                                if (w.Done) Message("Путь свободен • разрешено до 60 км/ч");
                            }
                            break;
                        case Job.Haul:
                            bool cleared = crew.Exists(x => x.Type == Job.Escort && x.Done);
                            float kmh = Mathf.Abs(t.Speed) * 1.8f;
                            float brake = dt > .05f ? (w.Previous - t.Speed) * 1.8f / dt : 0;
                            w.Previous = t.Speed;
                            if (kmh > 60.9f || brake > 5f || !cleared && kmh > 10.9f)
                            {
                                integrity -= Mathf.Max(1, Mathf.CeilToInt(dt * (brake > 5 ? 10 : 4)));
                                if (integrity <= 0) { End("Груз повреждён", 0); return; }
                            }
                            w.Text = Place(w.A) + (!cleared ? " • ждите сопровождение • до 10 км/ч" :
                                " • до 60 км/ч, торможение до 5 км/ч за с");
                            w.Done = HoldFor(here && t.Cab.Goods >= w.Load && cleared, 8);
                            break;
                        case Job.Patrol:
                            w.Text = "Проверьте путь • " + Place(w.A) + " • остановка 5 с, затем освободите";
                            if (w.Stage == 0 && HoldFor(here, 5)) w.Stage = 1;
                            if (w.Stage == 1) w.Done = !CloseTo(t, w.A, w.A.Length * .5f + 25);
                            break;
                    }
                    if (w.Done) nextSync = 0;
                }
                if (!OfferTow && crew.TrueForAll(w => w.Done)) End("Смена завершена", 3000 + people * 500);
            }

            private static string SearchHint(int index) =>
                "Группа №" + (index + 1) + " • ищите на перегоне • обнаружение " + DetectionRadius + " м";

            private void AdvanceTow(Work w, PlayerSnapshot t, float now)
            {
                if (w.Pickup == null) { w.Text = "Подготовка поезда ИИ к сцепке"; return; }
                if (w.Stage == 0)
                {
                    if (CloseTo(t, w.A, 150 + w.Pickup.Length * 25)) w.NearAt = now;
                    w.Text = "Сцепитесь с застрявшим составом";
                    if (now - w.NearAt > 10 || t.Wagons.Length < w.Count + w.Pickup.Length || !HasGroup(t, w.Pickup)) return;
                    FinishPickup(w);
                    w.Count += w.Pickup.Length;
                    w.Stage = 1;
                }
                w.Goal = w.B;
                bool blocked = Current == Event.Blizzard && SnowLeft() > 0;
                bool complete = t.Wagons.Length >= w.Count && HasGroup(t, w.Pickup);
                w.Text = !complete ? "Верните потерянные вагоны" :
                    blocked ? "Путь закрыт • ждите расчистки" : "Доставьте состав на " + Place(w.B);
                w.Done = !blocked && complete && Stopped(t, w.B);
            }

            private static bool HasGroup(PlayerSnapshot t, string[] cars)
            {
                var names = t.WagonVisualNames;
                if (names == null) return false;
                for (int i = 0; i + cars.Length <= names.Length; i++)
                {
                    bool forward = true, reverse = true;
                    for (int j = 0; j < cars.Length && (forward || reverse); j++)
                    {
                        forward &= names[i + j].StartsWith(cars[j], StringComparison.OrdinalIgnoreCase);
                        reverse &= names[i + j].StartsWith(cars[cars.Length - 1 - j], StringComparison.OrdinalIgnoreCase);
                    }
                    if (forward || reverse) return true;
                }
                return false;
            }

            private void ScenarioBoard()
            {
                Board.Clear();
                if (Current != Event.Last) Summary = Current switch
                {
                    Event.Grid => "Включено районов " + restored + "/" + zones.Count + " • стрелок " + switches,
                    Event.Mass => "Эвакуировано " + moved + " из " + required + " пассажиров",
                    Event.Fragile => "Сохранность груза " + integrity + (crew.Exists(x => x.Type == Job.Escort && x.Done) ? "% • путь свободен" : "% • идёт проверка перегона"),
                    Event.Blizzard => "Заносов " + SnowLeft() + " • возможна повторная метель",
                    Event.Fire when OfferTow => "Пожар потушен • в J можно взять поезд ИИ на буксир",
                    Event.Fire when towAi != null => "Пожар потушен • буксировка поезда ИИ на станцию",
                    Event.Fire when burningAi == null => "Пожар потушен • завершите оставшиеся задания",
                    Event.Fire => spraying ? "Идёт тушение" : "Добавьте цистерну РОМ-3М • остановка до 100 м и J",
                    Event.Lost => "Найдено групп " + discovered.Count + "/" + groups.Count + " • доставлено " + DeliveredCount(),
                    _ => "Ночная смена • без аварий • связь по K"
                };
                foreach (var w in crew)
                {
                    var b = new Brief
                    {
                        Owner = w.Id,
                        Key = w.Key,
                        Role = JobNames[(int)w.Type],
                        Done = w.Done,
                        Text = w.Done ? "Выполнено" : w.Text ?? "Подготовка маршрута"
                    };
                    Board.Add(b);
                    if (w.Done) continue;
                    if (w.Id < 0) b.Text = "Нужна замена • " + b.Text;
                    if (w.Type == Job.Signal)
                    {
                        var route = DispatchTarget();
                        b.Actionable = route != null && route.Index < route.Switches.Count;
                    }
                    if (w.Type == Job.Water) b.Actionable = !crew.Exists(x => x.Active) && Tank(Train(w.Id));
                    if (Current == Event.Last) b.Actionable = RequiresWork(w) && !w.Active && (w.Type != Job.Blaze || Tank(Train(w.Id)));
                    if (w.Active || Current == Event.Blizzard && w.Type == Job.Pull && w.Stage > 0 && SnowLeft() > 0) b.Effect = Hold;
                    var goal = w.Goal;
                    if (Current == Event.Lost && w.Type == Job.Scout && w.Index >= 0 && !discovered.Contains(w.Index))
                    {
                        var pos = w.A.Target;
                        // The maximum offset of a rounded centre is 0.65 * sqrt(2) radii.
                        const float step = SearchRadius * 1.3f;
                        b.Target = new Vector3(Mathf.Round(pos.x / step) * step, pos.y, Mathf.Round(pos.z / step) * step);
                        b.TrackStart = -2;
                        b.TrackEnd = SearchRadius;
                        b.Marker = "Поиск №" + (w.Index + 1) + " • " + SearchRadius + " м";
                        continue;
                    }
                    if (goal == null || Current == Event.Night || w.Type == Job.Scout) continue;
                    b.Marker = w.Type == Job.Pull && w.Stage == 0 ? "Поезд ИИ • сцепка" :
                        Current == Event.Fire && goal.Repair ? "Горящий поезд" : goal.Repair ? b.Role : Place(goal);
                    b.TrackStart = goal.Low;
                    b.TrackEnd = goal.High;
                    b.Target = goal.Target;
                }
                if (Current == Event.Last)
                    foreach (var p in lan.Players)
                        if (p.Ready && !p.Away && Board.Count < 8 && !Board.Exists(b => b.Owner == p.Id))
                            Board.Add(new Brief { Owner = p.Id, Role = "Резерв", Text = "Ожидайте местный рейс • стабильность общая" });
            }
        }
    }
}
