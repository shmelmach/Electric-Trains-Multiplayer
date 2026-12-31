using System.Collections;
using System.IO;
using ElectricTrainsLan.Game;
using UnityEngine;
using Stop = ElectricTrainsLan.Game.MissionRoutes.Stop;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        internal sealed partial class Dispatch
        {
            private DummyTrain burningAi, towAi;
            private FreeTrain towStock, localTow;
            private byte towSlot;
            private int pickedStamp = -1;
            private float fireSpeed, waterProgress;
            private bool spraying;
            private Vector3 nozzle;
            internal bool OfferTow { get; private set; }
            internal const byte AcceptTow = 16, SkipTow = 17;
            private float towStartedAt;

            private static bool TowSlotAvailable() => controls.CTRL.freetrainpool != null &&
                System.Array.Exists(controls.CTRL.freetrainpool, ft => ft != null && !ft.enabled);

            // Same axle offsets and inter-car spacing as DummyTrain's route planner.
            private static float TowLength(DummyTrain train)
            {
                if (train.wagon_tc == null || train.Real_wagon_count > train.wagon_tc.Length)
                    return float.PositiveInfinity;
                float length = 0;
                for (int i = 0; i < train.Real_wagon_count; i++)
                {
                    var car = train.wagon_tc[i];
                    if (car == null) return float.PositiveInfinity;
                    length += car.first_axis + car.second_axis + car.third_axis + train.between_wagon_distance;
                }
                return length;
            }

            private void BeginTow(float now)
            {
                towStartedAt = now;
                towAi.StartCoroutine(towAi.BrakedownTrain());
            }

            internal static bool TowStopped => controls.CTRL?.train is MainTrain train &&
                !train.train_collided && Mathf.Abs(train.speed) < .01f;

            private void AdvanceFire(float now, float dt)
            {
                var site = crew[0].A;
                RefreshParticipants(Job.Water, site);
                foreach (var w in crew)
                {
                    var t = Train(w.Id);
                    if (t == null || t.Cab.Key != w.Key)
                    {
                        w.Active = false;
                        if (t != null) w.Key = t.Cab.Key;
                    }
                    if (w.Active && !WaterReady(t, site)) w.Active = false;
                    w.Wait = w.Active ? w.Wait + dt : 0;
                    w.Text = !Tank(t) ? "Добавьте цистерну РОМ-3М" : "Остановите цистерну до 100 м от огня • J";
                    if (!w.Active) continue;
                    if (w.Wait >= 20)
                    {
                        foreach (var member in crew) { member.Active = false; member.Done = true; }
                        OfferFireTow(now);
                        nextSync = 0;
                        return;
                    }
                    spraying = true;
                    waterProgress = w.Wait / 20f;
                    w.Text = "Тушение • " + Mathf.CeilToInt(20 - w.Wait) + " с";
                }
            }

            private void OfferFireTow(float now)
            {
                firePosition = Vector3.zero;
                OfferTow = true;
                deadline = Mathf.Max(deadline, now + 300);
                Message("Пожар потушен • в J можно взять поезд ИИ на буксир");
            }

            private void ChooseFireTow(int player, byte code, float now)
            {
                if (Current != Event.Fire || !OfferTow || Preparing) return;
                if (code == SkipTow)
                {
                    if (player != 0) return;
                    OfferTow = false;
                    burningAi = null;
                    nextSync = 0;
                    return;
                }
                if (crew.Exists(w => w.Id == player && !w.Done))
                {
                    Message("Сначала завершите своё задание.", player);
                    return;
                }
                var t = Train(player);
                if (t == null || !t.Cab.Loco || !t.Cab.CanCouple)
                {
                    Message("Нужен локомотив с возможностью сцепки.", player);
                    return;
                }
                if (!(Mathf.Abs(t.Speed) < .01f) || player == 0 && !TowStopped)
                {
                    Message("Для буксировки полностью остановите локомотив.", player);
                    return;
                }
                if (burningAi == null || Mathf.Abs(burningAi.speed) >= .01f || !burningAi.isActiveAndEnabled || burningAi.train_hidden ||
                    burningAi.train_collided || burningAi.brakedown_train_running || burningAi.convert_to_freetrain_running || !TowSlotAvailable())
                {
                    Message("Сейчас поезд недоступен для буксировки.", player);
                    return;
                }
                var cab = t.Cab;
                int count = burningAi.Real_wagon_count;
                int point = burningAi.cur;
                var approach = routes.From(cab);
                var haul = routes.From(cab, point);
                float requiredLength = cab.Length + TowLength(burningAi);
                var dest = routes.Local(cab).Find(s => !s.Contains(cab) && s.Length >= requiredLength &&
                    (s.Target - burningAi.pos).sqrMagnitude > 250000 && !float.IsInfinity(haul.To(s)));
                routes.ClearJourneys();
                if (count + t.Wagons.Length > 60 || dest == null || float.IsInfinity(approach.Distance[point]))
                {
                    Message("Нет маршрута для этого состава. Попробуйте короткий тепловоз.", player);
                    return;
                }
                var site = routes.Site(point);
                site.Target = burningAi.pos;
                crew.RemoveAll(w => w.Id == player && w.Done);
                Assign(Job.Pull, player, site, dest);
                OfferTow = false;
                towAi = burningAi;
                burningAi = null;
                deadline = Mathf.Max(deadline, now + 600 + (approach.Distance[point] + haul.To(dest)) / 15f);
                BeginTow(now);
                nextSync = 0;
                Message("Буксировка • " + lan.FindPlayer(player).Name + " • " + Place(dest));
            }

            internal bool BrakeForFire(DummyTrain train)
            {
                if (Current != Event.Fire || Preparing || train != burningAi) return false;
                fireSpeed = Mathf.MoveTowards(Mathf.Min(train.speed, fireSpeed), 0, 4f * Time.fixedDeltaTime);
                train.speed = fireSpeed;
                if (fireSpeed > .001f) return false;
                train.calc_speed = 0;
                return true;
            }

            private bool WaterReady(PlayerSnapshot t, Stop site)
            {
                if (!FireStop(t, site) || t.WagonVisualNames == null) return false;
                for (int i = 0; i < t.Wagons.Length && i < t.WagonVisualNames.Length; i++)
                    if (TankCar(t.WagonVisualNames[i]) && (t.Wagons[i].Position - site.Target).sqrMagnitude <= 10000)
                    {
                        nozzle = t.Wagons[i].Position;
                        return true;
                    }
                return false;
            }
            private bool FireStop(PlayerSnapshot t, Stop site) =>
                (burningAi == null || burningAi.speed < .15f) && Mathf.Abs(t.Speed) < .15f && CloseTo(t, site, 100);

            private static readonly System.Reflection.FieldInfo Season = HarmonyLib.AccessTools.Field(typeof(controls), "season");
            private static bool WinterMap() => controls.CTRL != null && Season?.GetValue(controls.CTRL) is int season && season == 2 &&
                GameObject.Find("objects")?.GetComponent<ObjectsGenerator>() is ObjectsGenerator obj &&
                Resources.Load<TextAsset>("terrain/" + obj.Level_name + "_snow_clusters") != null;

            internal void PrepareSnow()
            {
                if (Current == Event.Blizzard && Snowdrifts.SD == null && WinterMap())
                    controls.CTRL.gameObject.AddComponent<Snowdrifts>();
            }

            private bool UpdateRescue(float now)
            {
                if (Current == Event.Lost) DiscoverCars();
                if (Current == Event.Fire && crew.Exists(w => w.Type == Job.Water && !w.Done))
                {
                    if (burningAi != null && burningAi.isActiveAndEnabled && !burningAi.train_hidden)
                        firePosition = burningAi.near_main_status && burningAi.wagon_pos?.Length > 0
                            ? burningAi.wagon_pos[0] : burningAi.pos;
                    else { End("Горящий поезд был убран с карты", 0); return false; }
                    var site = crew[0].A;
                    site.Target = firePosition;
                    site.Low = site.High = burningAi.cur;
                }
                if (Current != Event.Blizzard && Current != Event.Fire) return true;
                var job = crew.Find(w => w.Type == Job.Pull);
                if (job == null || job.Pickup != null) return true;
                if (towAi != null)
                {
                    if (towAi.isActiveAndEnabled)
                    {
                        job.A.Target = towAi.pos;
                        job.A.Low = job.A.High = towAi.cur;
                    }
                    else
                    {
                        foreach (var ft in controls.CTRL.freetrainpool)
                        {
                            if (ft == null || !ft.isActiveAndEnabled || ft.Real_wagon_count < 1 ||
                                ft.wagon[0] != towAi.wagon[0]) continue;
                            lan.hiddenSceneFreeTrains.Remove(ft);
                            towStock = ft;
                            ft.allow_train_connect = true;
                            job.Pickup = GroupCars(ft);
                            job.A.Target = ft.wagon[0].position;
                            job.A.Low = job.A.High = ft.cur;
                            lan.nextParkedAt = nextSync = 0;
                            Message("Поезд остановлен • сцепитесь и доставьте на " + Place(job.B));
                            return true;
                        }
                    }
                }
                if (now - towStartedAt < 120) return true;
                End("Не удалось остановить поезд для буксировки", 0);
                return false;
            }

            private void FinishPickup(Work job)
            {
                if (job.Id != 0 && towStock != null && towStock.isActiveAndEnabled && towStock.Real_wagon_count > 0 &&
                    towAi != null && towStock.wagon[0] == towAi.wagon[0])
                {
                    // The client may have approached over a switch in a different
                    // position. Retire only the converted consist confirmed by the host.
                    var snapshot = lan.CaptureFreeTrainSnapshot(towStock, 0);
                    if (snapshot != null)
                        lan.TryHideSnapshotDuplicate(controls.CTRL, towStock, snapshot,
                            new System.Collections.Generic.HashSet<FreeTrain>());
                }
                towStock = null;
                nextSync = lan.nextParkedAt = 0;
            }

            private void ClearRescue()
            {
                spraying = false;
                burningAi = towAi = null;
                towStock = null;
                OfferTow = false;
                DropTowCopy();
                pickedStamp = -1;
            }

            // Only the assigned remote driver needs a native coupler. All other
            // clients continue to see the host's ordinary parked-train snapshot.
            private void WriteTow(BinaryWriter w)
            {
                var job = crew.Find(x => x.Type == Job.Pull && x.Stage == 0 && x.Id > 0);
                if (job == null || towStock == null || !towStock.isActiveAndEnabled || towAi == null)
                { w.Write((byte)0); return; }
                byte slot = lan.GetOrAssignSlot(towStock, 16, 199);
                if (slot == 0) { w.Write((byte)0); return; }
                w.Write((byte)job.Id);
                w.Write(slot);
                w.Write(towAi.name);
                w.Write(towStock.cur);
                w.Write(towStock.increment);
                WriteVector3(w, towStock.pos);
                w.Write(towStock.Real_wagon_count);
                for (int i = 0; i < towStock.Real_wagon_count; i++)
                {
                    var rb = towStock.wagon[i];
                    var tc = towStock.wagon_tc[i];
                    int version = lan.ResolveWagonTextureVersion(null, rb, tc, towStock.texture_version);
                    w.Write(lan.GetOrBuildWagonDescriptor(rb, rb.transform.GetChild(0), version, lan.ResolveWagonSourceName(rb, tc)));
                    w.Write(GetCargo(rb));
                    w.Write(tc.reversed_int < 0);
                }
            }

            internal bool HideTowGhost(PlayerSnapshot s) => towSlot != 0 && s.PlayerId == 0 && s.TrainSlot == towSlot;

            private void DropTowCopy()
            {
                towSlot = 0;
                var ft = localTow;
                localTow = null;
                if (ft == null || !ft.enabled || ft.Real_wagon_count <= 0 || lan.IsOwnedWagon(ft.wagon[0])) return;
                for (int i = 0; i < ft.Real_wagon_count; i++)
                    if (ft.wagon[i] != null) lan.towDescriptors.Remove(ft.wagon[i]);
                ClearTrainIdFromPathAnalizer(PathAnalizer.PA, ft.train_id);
                ft.gameObject.SetActive(false);
                Object.Destroy(ft.gameObject);
            }

            private void ReadTow(BinaryReader r, int stamp, Event kind)
            {
                int driver = r.ReadByte();
                if (driver == 0) { DropTowCopy(); return; }
                byte slot = r.ReadByte();
                string name = r.ReadString();
                int point = r.ReadInt32(), inc = r.ReadInt32();
                var pos = ReadVector3(r);
                int count = r.ReadInt32();
                if ((kind != Event.Blizzard && kind != Event.Fire) || driver >= 8 || point < 0 || point >= PathAnalizer.PA.points.Length ||
                    (inc != 1 && inc != -1) || count < 2 || count > 60 || slot < 16 || slot > 199 ||
                    !((pos - PathAnalizer.PA.points[point]).sqrMagnitude < 1000000)) throw new InvalidDataException("Tow");
                var cars = new (string descriptor, byte cargo, bool reversed)[count];
                for (int i = 0; i < count; i++)
                {
                    cars[i] = (r.ReadString(), r.ReadByte(), r.ReadBoolean());
                    if (cars[i].descriptor.Length > 1024) throw new InvalidDataException("Tow wagon");
                }
                if (driver != lan.LocalPlayerId) { DropTowCopy(); return; }
                if (pickedStamp == stamp || localTow != null && towSlot == slot) return;
                DropTowCopy();
                lan.aiSync.TryGetAi(name, out var dt);
                var templates = new Rigidbody[count];
                for (int i = 0; i < count; i++)
                {
                    var preferred = dt != null && dt.wagon != null && i < dt.wagon.Length ? dt.wagon[i] : null;
                    templates[i] = GhostTrain.TowTemplate(cars[i].descriptor, preferred);
                    // Keep the host ghost visible until the entire train can be built.
                    if (templates[i] == null) return;
                }
                var root = new GameObject("LAN_Tow_" + stamp);
                root.SetActive(false);
                for (int i = 0; i < count; i++)
                {
                    var copy = Object.Instantiate(templates[i].gameObject, root.transform);
                    copy.name = templates[i].name;
                    var car = copy.GetComponent<TrainCollisionMain>();
                    car.dt = null;
                    car.is_dt_train = false;
                    car.mtcur = null;
                    car.ftcur = null;
                    car.ft = null;
                    car.mt_this_train = null;
                    car.is_mt_train = false;
                    car.enabled = true;
                    var box = copy.GetComponent<BoxCollider>();
                    if (box != null) box.enabled = true;
                    car.need_to_station = true;
                    car.collided = false;
                    var body = copy.GetComponent<Rigidbody>();
                    // Until Start and setpos run, a clone is still at its template's position.
                    body.detectCollisions = false;
                    body.isKinematic = false;
                    copy.SetActive(true);
                    if (copy.transform.childCount > 0) copy.transform.GetChild(0).gameObject.SetActive(true);
                }
                localTow = root.AddComponent<FreeTrain>();
                localTow.allow_train_connect = true;
                localTow.start_cur = point;
                localTow.start_increment = inc;
                localTow.train_id = 400000 + (stamp & 65535);
                localTow.randomizeOrderAtStart = localTow.allow_random_wagon_reverse = false;
                root.SetActive(true);
                localTow.set_wagons_ids();
                for (int i = 0; i < count; i++) localTow.wagon_tc[i].ft = localTow;
                towSlot = slot;
                lan.ghosts.RemoveSlot(0, slot);
                lan.StartCoroutine(PlaceOnRail(localTow, point, inc, pos, templates, cars));
            }

            private IEnumerator PlaceOnRail(FreeTrain ft, int point, int inc, Vector3 pos,
                Rigidbody[] templates = null, (string descriptor, byte cargo, bool reversed)[] cars = null)
            {
                // Start initializes axle distances. Rebuild the passed-point ring
                // afterwards, as the game does for a freshly transferred train.
                yield return null;
                if (ft == null || !ft.isActiveAndEnabled || ft.Real_wagon_count == 0 || lan.IsOwnedWagon(ft.wagon[0])) yield break;
                ClearTrainIdFromPathAnalizer(PathAnalizer.PA, ft.train_id);
                if (cars != null)
                {
                    if (ft.Real_wagon_count != cars.Length) { DropTowCopy(); yield break; }
                    for (int i = 0; i < cars.Length; i++)
                    {
                        var tc = ft.wagon_tc[i];
                        if ((tc.reversed_int < 0) != cars[i].reversed)
                            FreeReverseByWagonMethod?.Invoke(ft, new object[] { i });
                        var rb = ft.wagon[i];
                        GhostTrain.ApplyTowVisual(templates[i], rb, cars[i].descriptor);
                        ApplyCargo(rb.transform.GetChild(0), cars[i].cargo);
                        lan.towDescriptors[rb] = cars[i].descriptor;
                    }
                }
                // MainTrain.connect checks the current FreeTrain on the hit
                // collider. A cloned AI car may still carry an old owner.
                ft.allow_train_connect = true;
                for (int i = 0; i < ft.Real_wagon_count; i++)
                {
                    var tc = ft.wagon_tc[i];
                    tc.ft = tc.ftcur = ft;
                    tc.collision_type = 1;
                    tc.index = i;
                    tc.enabled = true;
                }
                ft.speed = ft.calc_speed = 0;
                ft.cur = point;
                ft.pos = pos;
                ft.increment = inc;
                ft.reinit_passed_points();
                ft.setpos();
                ft.occupy_all_points();
                Physics.SyncTransforms();
                if (cars != null)
                    for (int i = 0; i < cars.Length; i++) ft.wagon[i].detectCollisions = true;
            }
        }
    }
}
