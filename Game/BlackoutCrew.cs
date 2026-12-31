using System.Collections.Generic;
using ElectricTrainsLan.Game;
using UnityEngine;
using Stop = ElectricTrainsLan.Game.MissionRoutes.Stop;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        private static int ParkedDieselPoint(FreeTrain train)
        {
            if (!IsFreeTrainSwitchable(train) || !train.allow_train_switch || train.Real_wagon_count < 1) return -1;
            var engine = train.maintrainMirror ?? train.GetComponent<MainTrain>();
            if (engine == null || !engine.overheadwirerepair_train || engine.is_electric || engine.train_disabled || engine.train_collided) return -1;
            return train.cur;
        }

        internal sealed partial class Dispatch
        {
            internal int DieselPoint { get; private set; } = -1;
            private float nextDieselCheck;

            private IEnumerable<(int point, int driver)> ParkedDiesels(int driver)
            {
                foreach (var ft in Object.FindObjectsOfType<FreeTrain>())
                {
                    if (lan.hiddenSceneFreeTrains.Contains(ft)) continue;
                    int point = ParkedDieselPoint(ft);
                    if (point < 0) continue;
                    bool owned = lan.ownedTrains.Contains(ft.maintrainMirror) || lan.IsUserAddedFreeTrain(ft);
                    yield return (point, owned && !lan.LocalAccessOpen ? 0 : driver);
                }
                foreach (var parked in lan.ghosts.LatestStates())
                {
                    if (parked.TrainSlot == 0 || !parked.Switchable || parked.DieselPoint < 0 ||
                        parked.Collided || lan.FindPlayer(parked.PlayerId)?.Away != false) continue;
                    yield return (parked.DieselPoint, parked.AccessOpen ? driver : parked.PlayerId);
                }
            }

            private bool PlanRepair(List<int> ids)
            {
                DieselPoint = -1;
                nextDieselCheck = 0;
                foreach (int id in ids)
                {
                    var cab = Train(id).Cab;
                    if (cab.Power != 0 || !cab.Wire) continue;
                    var site = routes.RandomWire(cab.Point, random);
                    if (site == null) continue;
                    Give(Role.Repair, id, site, null, 20);
                    return true;
                }
                foreach (var reserve in ParkedDiesels(ids[0]))
                {
                    if (!ids.Contains(reserve.driver)) continue;
                    var site = routes.RandomWire(reserve.point, random);
                    if (site == null) continue;
                    DieselPoint = reserve.point;
                    Give(Role.Repair, reserve.driver, site, null, 20);
                    return true;
                }
                return false;
            }

            private static float DistanceToRepair(PlayerSnapshot train, Stop site)
            {
                float best = float.MaxValue;
                Vector3 target = site.Target;
                foreach (var wagon in train.Wagons)
                    best = Mathf.Min(best, (wagon.Position - target).sqrMagnitude);
                return Mathf.Sqrt(best);
            }

            private void UpdateCrew(Duty repair, float now)
            {
                var current = Train(repair.Owner);
                if (current != null && repair.Key == current.Cab.Key && current.Cab.Wire && current.Cab.Power == 0 && DieselPoint < 0) return;

                // A switch changes the engine key. Preserve the same fault and
                // hand the work to the first driver who can actually get there.
                foreach (var p in lan.Players)
                {
                    var t = Train(p.Id);
                    if (t == null || !Suitable(repair, t.Cab)) continue;
                    var support = duties.Find(d => d.Owner == p.Id && d.Role == Role.Support);
                    if (support != null) support.Done = true;
                    var secure = duties.Find(d => d.Owner == p.Id && d.Role == Role.Secure);
                    if (secure != null) secure.Done = true;
                    DieselPoint = -1;
                    repair.Owner = p.Id;
                    repair.Key = t.Cab.Key;
                    repair.Seconds = 20;
                    repair.Work = 0;
                    repair.Started = false;
                    nextSync = 0;
                    Message("Ремонтная автомотриса • " + p.Name);
                    return;
                }
                if (now < nextDieselCheck && (current != null || DieselPoint < 0)) return;
                nextDieselCheck = now + 3;
                int driver = current != null ? repair.Owner : 0;
                foreach (var reserve in ParkedDiesels(driver))
                {
                    if (!routes.DieselRoute(reserve.point, repair.From.Low)) continue;
                    var t = Train(reserve.driver);
                    if (t == null || duties.Exists(d => d != repair && d.Owner == reserve.driver && !d.Done)) continue;
                    DieselPoint = reserve.point;
                    repair.Owner = reserve.driver;
                    repair.Key = t.Cab.Key;
                    repair.Started = false;
                    repair.Work = 0;
                    return;
                }
                DieselPoint = -1;
            }
        }
    }
}
