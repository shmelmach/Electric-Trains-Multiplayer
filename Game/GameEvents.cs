using System;
using ElectricTrainsLan.Game;
using ElectricTrainsLan.Net;
using UnityEngine;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        internal sealed partial class Dispatch
        {
            private const string NoSection = "На карте нет подходящего свободного участка пути.";
            private const string NoTrain = "Нужен исправный поезд. Проверьте состав и повторите попытку.";
            private readonly (int Token, Incident Kind, float Until)[] pendingFaults =
                new (int, Incident, float)[8];
            private int faultSequence;
            private bool clearingSnow, clearingDirt;

            internal bool InUse(Incident kind) =>
                (kind == Incident.Snow && (Current == Event.Snow || Current == Event.Blizzard || clearingSnow)) ||
                (kind == Incident.Dirt && clearingDirt);

            private void TriggerIncident(Incident kind, int requester)
            {
                if (lan.Mode != LanMode.Host || !lan.IsLevelReady) return;
                string error;
                if (!Layout()) error = "Дождитесь загрузки карты.";
                else if (kind == Incident.Engine || kind == Incident.Wheels)
                {
                    error = RequestFault(kind, requester);
                    // The owner confirms the actual breakdown before we announce it.
                    if (error == null) return;
                }
                else if (kind == Incident.Ai || kind == Incident.Derail)
                    error = DamageAi(kind == Incident.Derail);
                else
                {
                    switch (kind)
                    {
                        case Incident.Track:
                        case Incident.Wire: error = DamageLine(kind == Incident.Wire); break;
                        case Incident.Roughness: error = RoughenLine(); break;
                        case Incident.Snow:
                        case Incident.Dirt: error = ObstructLine(kind == Incident.Snow); break;
                        default: return;
                    }
                    if (error == null) lan.SyncRoadEventsHost(true);
                }
                if (error == null) Message(IncidentNames[(int)kind - (int)Incident.Track]);
                else if (requester >= 0) Message(error, requester);
            }

            private string RequestFault(Incident kind, int requester)
            {
                int id = -1, count = 0, key = 0;
                foreach (var member in lan.Players)
                {
                    if (requester >= 0 && requester != member.Id) continue;
                    var state = Train(member.Id);
                    if (state == null || state.Cab.Broken || pendingFaults[member.Id].Until > Time.realtimeSinceStartup ||
                        random.Next(++count) != 0) continue;
                    id = member.Id;
                    key = state.Cab.Key;
                }
                if (id < 0) return NoTrain;
                bool wheels = kind == Incident.Wheels;
                if (id == 0)
                {
                    if (!ApplyFault(key, wheels)) return NoTrain;
                    ReportFault(id, kind);
                    return null;
                }
                int token = ++faultSequence;
                pendingFaults[id] = (token, kind, Time.realtimeSinceStartup + 5);
                lan.SendToPlayer(id, Protocol.Build(Protocol.MsgCabFault, w =>
                {
                    w.Write(lan.FindPlayer(id).LoadId);
                    w.Write(token);
                    w.Write(key);
                    w.Write(wheels);
                }));
                return null;
            }

            private static bool ApplyFault(int key, bool wheels)
            {
                var t = controls.CTRL?.train;
                if (t == null || t.GetInstanceID() != key || !t.isActiveAndEnabled || t.train_collided ||
                    t.Real_wagon_count <= 0 || t.need_to_station || t.contains_broken_wheels_wagon) return false;
                if (wheels) t.BrakedownTrainWheels();
                else t.BrakedownTrain();
                return wheels ? t.contains_broken_wheels_wagon : t.need_to_station;
            }

            internal void ReceiveFault(int token, int key, bool wheels)
            {
                if (lan.Mode != LanMode.Client || lan.Reconnecting) return;
                bool applied = ApplyFault(key, wheels);
                lan.client?.Send(Protocol.Build(Protocol.MsgCabFault, w =>
                {
                    w.Write(lan.assignedLoadId);
                    w.Write(token);
                    w.Write(applied);
                }));
            }

            internal void ConfirmFault(int id, int token, bool applied)
            {
                if (lan.Mode != LanMode.Host || id <= 0 || id >= pendingFaults.Length) return;
                var pending = pendingFaults[id];
                if (pending.Token != token || pending.Until <= Time.realtimeSinceStartup) return;
                pendingFaults[id] = default;
                if (applied) ReportFault(id, pending.Kind);
                else Message(NoTrain, id);
            }

            private void ReportFault(int id, Incident kind) =>
                Message(IncidentNames[(int)kind - (int)Incident.Track] + "  •  " + lan.FindPlayer(id).Name);

            private bool NearPlayer(Vector3 position, float radius)
            {
                var points = PathAnalizer.PA.points;
                foreach (var member in lan.Players)
                {
                    var state = Train(member.Id);
                    if (state == null) continue;
                    int i = state.Cab.Point;
                    if (i >= 0 && i < points.Length && (points[i] - position).sqrMagnitude < radius * radius)
                        return true;
                }
                return false;
            }

            private string DamageAi(bool derail, MissionRoutes.Journey approach = null)
            {
                if (derail && !controls.CTRL.crane_mode) return "Для схода поезда нужен режим с краном.";
                DummyTrain selected = null;
                int count = 0;
                foreach (var dt in UnityEngine.Object.FindObjectsOfType<DummyTrain>())
                {
                    if (!dt.isActiveAndEnabled || dt.train_hidden || dt.train_collided || dt.brakedown_train_running ||
                        dt.near_main_status || dt.station || dt.speed < 20f || dt.Real_wagon_count <= 1 ||
                        dt.service_train || dt.wagon_tc[0] == null || dt.wagon[0] == null ||
                        NearPlayer(dt.wagon_pos[0], 1000f)) continue;
                    if (approach!=null && (dt.cur<0 || dt.cur>=approach.Distance.Length ||
                        float.IsInfinity(approach.Distance[dt.cur]))) continue;
                    if (random.Next(++count) == 0) selected = dt;
                }
                if (selected == null) return "Нужен движущийся поезд ИИ вдали от станций и игроков.";
                if (derail)
                {
                    if (Current == Event.Last) wreck = selected;
                    selected.wagon_tc[0].ForceCollideDummy();
                    selected.wagon[0].velocity = (selected.wagon_pos_2[0] - selected.wagon_pos[0]).normalized * 3f;
                }
                else selected.StartCoroutine(selected.BrakedownTrain());
                return null;
            }

            private string DamageLine(bool wire)
            {
                var pa = PathAnalizer.PA;
                var wires = wire ? Wires : null;
                var rails = !wire && TrackDamage.TD != null ? TdPoolField?.GetValue(TrackDamage.TD) as TrackDamageObj[] : null;
                if (wire ? wires == null || !Array.Exists(wires, o => o != null && !o.gameObject.activeSelf) :
                    rails == null || !Array.Exists(rails, o => o != null && !o.gameObject.activeSelf))
                    return "На этой карте нет свободного места для нового повреждения.";
                bool Wired(int i) => pa.electricity[i] > .05f && pa.electricity_type[i] != 3;
                // Bound the search even on small layouts with no overhead line.
                for (int attempt = 0; attempt < 512; attempt++)
                {
                    int i = random.Next(pa.points.Length);
                    if (pa.station_border[i] != 0 || pa.is_switch[i] >= 0 || (wire && !Wired(i))) continue;
                    int next = pa.get_next_point(i, 1);
                    if (next < 0 || next >= pa.points.Length || next == i || (wire && !Wired(next)) ||
                        pa.check_point_is_on_station(i, 3) || pa.checkoccupation_by_blocker_safe(i)) continue;
                    Vector3 pos = (pa.points[i] + pa.points[next]) * .5f;
                    if (NearPlayer(pos, 1500f) || !SafeSpan(pa, i, wire)) continue;
                    if (wire)
                    {
                        if (Array.Exists(wires, o => o != null && o.gameObject.activeSelf &&
                            (o.pos - pos).sqrMagnitude < 10000)) continue;
                        OverheadWireDamage.OWD.GenerateOverheadWireDamage(i, .5f);
                    }
                    else
                    {
                        if (Array.Exists(rails, o => o != null && o.gameObject.activeSelf &&
                            (o.pos - pos).sqrMagnitude < 10000)) continue;
                        TrackDamage.TD.GenerateTrackDamage(i, .5f);
                    }
                    return null;
                }
                return NoSection;
            }

            private string RoughenLine()
            {
                var tr = TrackRoughness.TR;
                if (tr == null || !tr.enabledTrackRoughness || tr.clusters == null || tr.clusters.Count == 0 ||
                    tr.trackRoughnessPool == null) return "Неровности пути недоступны на этой карте.";
                int slot = Array.FindIndex(tr.trackRoughnessPool, o => o != null && !o.gameObject.activeSelf);
                if (slot < 0) return "Сначала устраните существующие неровности.";
                for (int n = 0; n < 128; n++)
                {
                    int i = random.Next(tr.clusters.Count);
                    var section = tr.clusters[i];
                    if (section.points.Length == 0 || section.distance <= 0) continue;
                    int j = random.Next(section.points.Length);
                    if (NearPlayer(PathAnalizer.PA.points[section.points[j]], 1500f) ||
                        Array.Exists(tr.trackRoughnessPool, o => o != null && o.gameObject.activeSelf &&
                            o.cluster == i && o.clusterPoint == j)) continue;
                    tr.SetTrackRoughness(slot, i, j, section.distance * .5f, false, random.Next(1, 4));
                    return null;
                }
                return NoSection;
            }

            private string ObstructLine(bool snow)
            {
                var sd = Snowdrifts.SD;
                var rd = RailDirtGenerator.RDG;
                if (snow && (sd == null || sd.clusters == null || sd.clusters.Count == 0))
                    return "Для заносов нужна зимняя карта с осадками.";
                if (!snow && (rd == null || rd.clusters == null || rd.clusters.Count == 0))
                    return "Загрязнение рельсов недоступно на этой карте.";
                if (InUse(snow ? Incident.Snow : Incident.Dirt) ||
                    (snow ? sd.generateSnowdrifts_running : rd.generateRaildirt_running))
                    return "Уже идёт создание препятствий.";
                var drifts = snow ? SdPoolField?.GetValue(sd) as Snowdrift[] : null;
                var dirt = snow ? null : RdgPoolField?.GetValue(rd) as RailDirt[];
                if (snow ? drifts == null || drifts.Length == 0 || Array.Exists(drifts, o => o == null || !o.IsClear()) :
                    dirt == null || dirt.Length == 0 || Array.Exists(dirt, o => o == null || !o.IsClear()))
                    return "Сначала очистите предыдущий участок.";
                for (int n = 0; n < 128; n++)
                {
                    int i = random.Next(snow ? sd.clusters.Count : rd.clusters.Count);
                    var points = snow ? sd.clusters[i].points : rd.clusters[i].points;
                    if (points.Length == 0) continue;
                    int j = random.Next(points.Length);
                    int start = points[j];
                    if (PathAnalizer.PA.check_point_is_on_station(start, 4) ||
                        NearPlayer(PathAnalizer.PA.points[start], 1500f)) continue;
                    // Both generators take a contiguous range from the first free slot.
                    // Only reclaim cleared objects, never overwrite a live obstacle.
                    if (snow)
                    {
                        foreach (var o in drifts) if (o.gameObject.activeSelf) o.gameObject.SetActive(false);
                        var section = sd.clusters[i];
                        clearingSnow = true;
                        sd.StartCoroutine(sd.GenerateSnowdrifts(start, section.increment[j], section.between[j],
                            Math.Min(drifts.Length, 12), 0f));
                    }
                    else
                    {
                        foreach (var o in dirt) if (o.gameObject.activeSelf) o.gameObject.SetActive(false);
                        var section = rd.clusters[i];
                        clearingDirt = true;
                        rd.generationIncrement = section.increment[j];
                        rd.StartCoroutine(rd.GenerateRaildirt(start, section.increment[j], section.between[j],
                            Math.Min(dirt.Length, 12), 0f));
                    }
                    lan.StartCoroutine(TrackObstruction(lan.worldGeneration, drifts, dirt));
                    return null;
                }
                return NoSection;
            }

            // Vanilla generators normally set the cleanup target after the last
            // object is placed. Keep the same order when J starts a single batch.
            private System.Collections.IEnumerator TrackObstruction(int world, Snowdrift[] snow, RailDirt[] dirt)
            {
                bool winter = snow != null;
                bool CurrentWorld() => world == lan.worldGeneration && lan.Mode == LanMode.Host && lan.IsLevelReady;
                bool Busy() => winter ? Snowdrifts.SD != null && Snowdrifts.SD.generateSnowdrifts_running :
                    RailDirtGenerator.RDG != null && RailDirtGenerator.RDG.generateRaildirt_running;
                bool Obstructed() => winter ? Array.Exists(snow, o => o != null && !o.IsClear()) :
                    Array.Exists(dirt, o => o != null && !o.IsClear());
                try
                {
                    while (CurrentWorld() && Busy()) yield return null;
                    if (!CurrentWorld() || !Obstructed()) yield break;
                    lan.SyncRoadEventsHost(true);
                    var ctrl = controls.CTRL;
                    if (ctrl != null && ctrl.free_hunt_mode && ctrl.targets != null && ctrl.targets.Length >= 2)
                    {
                        if (winter) ctrl.generate_snow_clean_task();
                        else ctrl.generate_raildirt_clean_task();
                        lan.SyncTargetsHost(ctrl, true);
                    }
                    var delay = new WaitForSeconds(.5f);
                    while (CurrentWorld() && Obstructed()) yield return delay;
                }
                finally
                {
                    if (world == lan.worldGeneration)
                    {
                        if (winter) clearingSnow = false;
                        else clearingDirt = false;
                    }
                }
            }
        }
    }
}
