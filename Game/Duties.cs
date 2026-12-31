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
            private static readonly string[] Roles = { "Механик", "Посадка", "Резервный рейс",
                "Эвакуация", "Ремонт сети", "Электропоезд", "Помощь дизелем", "Доставка",
                "Снегоочиститель", "Вывоз пассажиров" };

            private bool Suitable(Duty d, CabReport c)
            {
                if (d.Role == Role.Secure) return c.Power != 0;
                if (!routes.Reaches(c, d.From) || (d.To != null && !routes.Reaches(c, d.To))) return false;
                switch (d.Role)
                {
                    case Role.Repair: return c.Power == 0 && c.Wire;
                    case Role.Support: return c.Power == 0;
                    case Role.Freight:
                        return (c.Freight && c.Goods >= d.Load) ||
                        (d.Collect && c.Loco && !c.Passenger && !c.Plow);
                    case Role.Plow: return c.Plow;
                    default: return c.Passenger;
                }
            }

            private void Replace(Duty d)
            {
                if (d.Owner >= 0) nextSync = 0;
                d.Owner = -1;
                d.Key = 0;
                d.Started = false;
                d.Work = 0;
                d.Stage = 0;
                if (d.Role == Role.Secure) { d.Done = true; return; }
                foreach (var member in lan.Players)
                {
                    if (duties.Exists(task => !task.Done && task.Owner == member.Id)) continue;
                    var t = Train(member.Id);
                    if (t == null || !Suitable(d, t.Cab)) continue;
                    d.Owner = member.Id;
                    d.Key = t.Cab.Key;
                    Message(Roles[(int)d.Role] + "  •  " + member.Name);
                    nextSync = 0;
                    return;
                }
            }

            internal const float RepairRadius = 35f;

            private bool Stopped(PlayerSnapshot train, Stop stop)
            {
                if (train == null || Mathf.Abs(train.Speed) >= .15f) return false;
                if (stop == null || !stop.Repair) return stop == null || stop.Contains(train.Cab);
                return train.Cab.Wire && train.Cab.Power == 0 && routes.Reaches(train.Cab, stop) && DistanceToRepair(train, stop) <= RepairRadius;
            }

            private void Activate(int id)
            {
                var duty = duties.Find(d => d.Owner == id && !d.Done);
                var t = Train(id);
                if (duty == null || t == null || duty.Key != t.Cab.Key ||
                    (duty.Role != Role.Door && duty.Role != Role.Repair)) return;
                if (!Stopped(t, duty.From) || (duty.Role == Role.Door && !t.Doors))
                {
                    Message(duty.Role == Role.Repair ? "Остановите ремонтную автомотрису в радиусе 35 м от места ремонта." :
                        "Остановитесь на указанном пути и откройте двери.", id);
                    return;
                }
                duty.Started = true;
                nextSync = 0;
            }

            private bool Wait(Duty d, bool condition, float dt)
            {
                d.Work = condition ? d.Work + dt : 0f;
                return d.Work >= d.Seconds;
            }

            private void Advance(float now, float dt)
            {
                if (deadline > 0)
                {
                    Remaining = Mathf.Max(0, Mathf.CeilToInt(deadline - now));
                    if (Remaining == 0) { End("Время вышло", 0); return; }
                }
                if (Current == Event.Cargo && !rerouted && now - startedAt >= 20f)
                {
                    rerouted = true;
                    AddFault(duties[0].From, false);
                    nextSync = 0;
                    Message("Повреждение пути. Получатель сменил станцию. Новый маршрут — J");
                }
                if (Current == Event.Blackout && !duties[0].Done) UpdateCrew(duties[0], now);
                foreach (var d in duties)
                {
                    if (d.Done) continue;
                    if (d.Role == Role.Repair && DieselPoint >= 0) continue;
                    var member = lan.FindPlayer(d.Owner);
                    var t = Train(d.Owner);
                    if (member == null || member.Away || !member.Ready || (t != null && t.Cab.Key != d.Key) ||
                        (t == null && lan.ActiveTrain(d.Owner)?.Collided == true))
                    {
                        Replace(d);
                        continue;
                    }
                    if (t == null) continue;
                    bool here = Stopped(t, d.From);
                    switch (d.Role)
                    {
                        case Role.Door:
                        case Role.Delay:
                            d.Stage = here && t.Doors ? 1 : 0;
                            if (d.Stage == 0) d.Started = false;
                            d.Done = Wait(d, here && t.Doors && (d.Started || d.Role == Role.Delay), dt);
                            break;
                        case Role.Reserve:
                        case Role.Evacuation:
                        case Role.Rescue:
                            if (d.Role == Role.Rescue && !duties[0].Done) break;
                            if (d.Stage == 0)
                            {
                                if (Wait(d, here && t.Doors, dt))
                                {
                                    d.Stage = 1;
                                    d.Work = 0;
                                    d.Seconds = 6;
                                    nextSync = 0;
                                }
                            }
                            else d.Done = Wait(d, Stopped(t, d.To) && t.Doors, dt);
                            break;
                        case Role.Secure:
                            d.Done = Wait(d, here && !t.Doors, dt);
                            break;
                        case Role.Support:
                            d.Stage = t.Cab.Tow ? 1 : 0;
                            if (d.Stage == 0 && (d.TowTarget == null || !d.TowTarget.isActiveAndEnabled ||
                                d.TowTarget.train_collided)) d.TowFrom = null;
                            d.Done = Wait(d, here && (d.TowFrom == null || t.Cab.Tow), dt * (t.Cab.Tow ? 2 : 1));
                            break;
                        case Role.Repair:
                            if (!here) d.Started = false;
                            d.Done = Wait(d, here && d.Started && t.Cab.Power == 0, dt);
                            break;
                        case Role.Freight:
                            if (d.MaxLoad > 0 && t.Cab.Goods <= d.MaxLoad && t.Cab.Goods >= d.Load) d.Stage = 1;
                            if (d.Collect && t.Cab.Goods >= d.Load) d.Stage = 1;
                            d.Done = Wait(d, rerouted && Stopped(t, d.To) && t.Cab.Goods >= d.Load &&
                                (d.MaxLoad == 0 || t.Cab.Goods <= d.MaxLoad), dt);
                            break;
                        case Role.Plow:
                            d.Done = SnowLeft() == 0;
                            break;
                    }
                    if (d.Done) nextSync = 0;
                }
                if (duties.TrueForAll(d => d.Done))
                {
                    int reward = Current == Event.Blackout ? 3500 : Current == Event.Cargo ? 4000 :
                        Current == Event.Snow ? 2500 : Current == Event.Evacuate ? 1500 :
                        Current == Event.Cancelled ? 900 : 250;
                    End("Выполнено", reward);
                }
            }

            private static string Place(Stop s) => "ст. " + s.Number + ", путь " + s.Path;

            private void UpdateBoard()
            {
                Board.Clear();
                foreach (var d in duties)
                {
                    var b = new Brief
                    {
                        Owner = d.Owner,
                        Key = d.Key,
                        Role = Roles[(int)d.Role],
                        Done = d.Done,
                        Text = "Выполнено"
                    };
                    Board.Add(b);
                    if (d.Done) continue;
                    Stop destination = d.From;
                    string wait = "  •  " + Mathf.CeilToInt(Mathf.Max(0, d.Seconds - d.Work)) + " с";
                    switch (d.Role)
                    {
                        case Role.Door:
                        case Role.Delay:
                            if (d.Stage == 1) b.Effect = Lock;
                            b.Actionable = d.Role == Role.Door && !d.Started;
                            b.Text = d.Stage == 0 ? "Откройте двери на " + Place(d.From) :
                                b.Actionable ? "Двери заклинило. Начните ремонт через J" :
                                (d.Role == Role.Delay ? "Посадка продолжается" : "Ремонт дверей") + wait;
                            break;
                        case Role.Reserve:
                        case Role.Rescue:
                        case Role.Evacuation:
                            bool blocked = d.Role == Role.Rescue && !duties[0].Done;
                            if (d.Stage > 0) destination = d.To;
                            b.Text = blocked ? "Дождитесь расчистки " + Place(d.From) :
                                (d.Stage == 0 ? "Посадка, " + Place(d.From) : "Высадка, " + Place(d.To)) +
                                " • откройте двери" + wait;
                            if (blocked && Stopped(Train(d.Owner), d.From)) b.Effect = Hold;
                            break;
                        case Role.Secure:
                            b.Text = "Остановитесь и закройте двери" + wait;
                            break;
                        case Role.Repair:
                            b.Actionable = !d.Started && DieselPoint < 0;
                            var crew = Train(d.Owner);
                            b.Text = DieselPoint >= 0 ? "Пересядьте в отмеченную АДМ-1.3" :
                                d.Started ? "Восстановление сети" + wait :
                                crew == null || !crew.Cab.Wire ? "Нужна АДМ-1.3 для ремонта контактной сети" :
                                "До обрыва " + Mathf.RoundToInt(DistanceToRepair(crew, d.From)) + " м • остановка в радиусе 35 м";
                            if (d.Started) b.Effect = Hold;
                            break;
                        case Role.Support:
                            if (d.TowFrom != null && d.Stage == 0) destination = d.TowFrom;
                            b.Text = d.TowFrom != null && d.Stage == 0 ? "Прицепите электропоезд на " + Place(d.TowFrom) :
                                (d.TowFrom != null ? "Буксируйте к " : "Дизельная помощь на ") + Place(d.From) + " • остановка" + wait;
                            break;
                        case Role.Freight:
                            if (d == duties[0]) b.Effect = Weak;
                            if (d.Stage == 0 && (d.MaxLoad > 0 || d.Collect))
                            {
                                b.Text = (d.Collect ? "Заберите вагонов: " + d.Load :
                                    "Отцепите вагонов: " + duties[1].Load + " • тяга 50%") + " • " + Place(d.From);
                                break;
                            }
                            if (rerouted) destination = d.To;
                            b.Text = "Вагонов с грузом: " + d.Load + " • " + (rerouted ? "объезд к " + Place(d.To) :
                                "курс на " + Place(d.From)) + (d == duties[0] ? " • тяга 50%" : "") +
                                (rerouted ? wait : "");
                            break;
                        case Role.Plow:
                            b.Text = "Очистите " + Place(d.From) + " • заносов: " + SnowLeft();
                            break;
                    }
                    if (destination != null)
                    {
                        b.Target = destination.Target;
                        b.TrackStart = destination.Low;
                        b.TrackEnd = destination.High;
                        b.Marker = destination.Repair ? "Место ремонта" : Place(destination);
                    }
                    if (d.Owner < 0) b.Text = "Нужна замена • " + b.Text;
                }
            }

            private readonly List<Snowdrift> drifts = new List<Snowdrift>();
            private int SnowLeft()
            {
                int count = 0;
                foreach (var o in drifts) if (o != null && o.gameObject.activeSelf && !o.IsClear()) count++;
                return count;
            }

            private void ClearSnow()
            {
                foreach (var o in drifts)
                    if (o != null && o.gameObject.activeSelf)
                    {
                        o.CleanAllVertex();
                        o.gameObject.SetActive(false);
                    }
                drifts.Clear();
            }

            private bool PlanSnow(List<int> ids)
            {
                var sd = Snowdrifts.SD;
                var pool = SdPoolField?.GetValue(sd) as Snowdrift[];
                if (pool == null || sd.generateSnowdrifts_running) return false;
                int count = 6 + people * 2;
                foreach (int plow in ids)
                {
                    var p = Train(plow).Cab;
                    if (!p.Plow) continue;
                    foreach (int passenger in ids)
                    {
                        var c = Train(passenger).Cab;
                        if (plow == passenger || !c.Passenger) continue;
                        var choices = routes.Choices(c, true);
                        var from = choices.Find(s => s.Length > count * 5 + 20 && routes.Reaches(p, s) &&
                            !s.Contains(p) && !s.Contains(c));
                        if (from == null) continue;
                        var to = choices.Find(s => s.Number != from.Number);
                        if (to == null) continue;
                        foreach (var item in pool)
                        {
                            if (item != null && !item.gameObject.activeSelf) drifts.Add(item);
                            if (drifts.Count == count) break;
                        }
                        if (drifts.Count < count) { drifts.Clear(); return false; }
                        var points = PathAnalizer.PA.points;
                        // Sample the track itself so the drifts also follow curved platforms.
                        int segment = from.Low;
                        float distance = (from.Length - (count - 1) * 4f) * .5f;
                        for (int i = 0; i < count; i++)
                        {
                            var o = drifts[i];
                            while (segment + 1 < from.High)
                            {
                                float length = Vector3.Distance(points[segment], points[segment + 1]);
                                if (distance <= length) break;
                                distance -= length;
                                segment++;
                            }
                            o.transform.position = Vector3.MoveTowards(points[segment], points[segment + 1], distance);
                            distance += 4;
                            o.SetOpacity(.9f);
                            o.gameObject.SetActive(true);
                            o.ReInit();
                            o.SetPos();
                        }
                        Give(Role.Plow, plow, from);
                        Give(Role.Rescue, passenger, from, to, 12);
                        lan.SyncRoadEventsHost(true);
                        return true;
                    }
                }
                return false;
            }
        }
    }
}
