using System;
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
            private int stability, wave, incidentIndex;
            private int jammed = -1;
            private float nextIncident;
            private bool outage;
            private DummyTrain wreck;
            private readonly HashSet<int> crashes = new HashSet<int>();
            internal float DwellFactor => Current == Event.Last ? Mathf.Max(.35f, .9f - wave * .08f) : 1f;
            internal bool Jammed(int index) => Current == Event.Last && jammed >= 0 && index == jammed;
            internal bool NightFlicker => Current == Event.Night && Remaining % 37 < 4;
            internal bool NoPower(Vector3 pos)
            {
                if (!Dark) return false;
                if (Current != Event.Grid || restored == 0) return true;
                int closest = -1;
                float best = float.MaxValue;
                for (int i = 0; i < zones.Count; i++)
                {
                    float d = (zones[i].Target - pos).sqrMagnitude;
                    if (d >= best) continue;
                    best = d;
                    closest = i;
                }
                return closest < 0 || closest >= restored;
            }

            private static string TimeText(int seconds) => (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
            private string RecordShift()
            {
                int seconds = (int)(Time.realtimeSinceStartup - startedAt);
                Plugin.ShiftRecord.Value = Math.Max(seconds, Plugin.ShiftRecord.Value);
                return " • " + TimeText(seconds) + " • рекорд " + TimeText(Plugin.ShiftRecord.Value);
            }

            private void ClearScenario()
            {
                ClearRescue();
                ClearSearchCars();
                crew.Clear();
                groups.Clear();
                discovered.Clear();
                zones.Clear();
                crashes.Clear();
                routes?.ClearJourneys();
                Summary = "";
                nextSwap = 0;
                wave = restored = moved = required = switches = incidentIndex = 0;
                outage = false;
                jammed = -1;
                firePosition = Vector3.zero;
                wreck = null;
                visuals.Restore();
            }

            private void WriteScenario(BinaryWriter w)
            {
                w.Write(Summary);
                w.Write(OfferTow);
                w.Write(outage);
                w.Write(jammed);
                WriteVector3(w, firePosition);
                w.Write(spraying);
                if (spraying) { WriteVector3(w, nozzle); w.Write(waterProgress); }
                w.Write((byte)restored);
                w.Write((byte)zones.Count);
                foreach (var s in zones) WriteVector3(w, s.Target);
            }

            private void ReadScenario(BinaryReader r)
            {
                Summary = r.ReadString();
                OfferTow = r.ReadBoolean();
                outage = r.ReadBoolean();
                jammed = r.ReadInt32();
                firePosition = ReadVector3(r);
                spraying = r.ReadBoolean();
                if (spraying)
                {
                    nozzle = ReadVector3(r);
                    waterProgress = r.ReadSingle();
                    if (!((nozzle - firePosition).sqrMagnitude <= 10001 && waterProgress >= 0 && waterProgress <= 1))
                        throw new InvalidDataException("Fire hose");
                }
                restored = r.ReadByte();
                int n = r.ReadByte();
                if (n > 8 || restored > n || Summary.Length > 300) throw new InvalidDataException("Scenario");
                zones.Clear();
                for (int i = 0; i < n; i++) zones.Add(new Stop { Target = ReadVector3(r) });
            }

            private void BeginShift(float now)
            {
                stability = 100;
                nextIncident = now + 2;
                FillShift(now, 1);
                Summary = "Стабильность команды 100 • рекорд " + TimeText(Plugin.ShiftRecord.Value);
            }

            private bool WorkAtSite(Work w, PlayerSnapshot t) => RequiresWork(w) && (w.Type != Job.Blaze || Tank(t)) && t.Speed < .15f &&
                (w.A.Repair ? CloseTo(t, w.A, 65) : Stopped(t, w.A));
            private static bool RequiresWork(Work w) => w.Type == Job.Blaze || w.Type == Job.Power || w.Type == Job.Jam;

            private void NewIncident(float now, bool regular)
            {
                var ids = new List<int>();
                foreach (var p in lan.Players)
                    if (Train(p.Id) != null && !crew.Exists(w => w.Id == p.Id)) ids.Add(p.Id);
                if (ids.Count == 0) return;
                int start = random.Next(ids.Count);
                Job[] sequence = { Job.Run, Job.Jam, Job.Engine, Job.Blaze, Job.Wreck, Job.Power };
                var type = regular ? Job.Run : sequence[incidentIndex++ % Mathf.Min(sequence.Length, wave + 1)];
                if (crew.Exists(w => w.Type == type)) type = Job.Run;
                for (int attempt = 0; attempt < 2; attempt++, type = Job.Run)
                    for (int i = 0; i < ids.Count; i++)
                    {
                        int id = ids[(i + start) % ids.Count];
                        var t = Train(id);
                        var c = t.Cab;
                        if (outage && c.Power != 0 || type == Job.Power && (c.Power != 0 || crew.Exists(x => Train(x.Id)?.Cab.Power != 0))) continue;
                        var tree = routes.From(c);
                        var site = routes.Local(c, null, type == Job.Power).Find(s => !s.Contains(c) &&
                            !crew.Exists(x => x.A == s) && (type != Job.Jam || Array.Exists(tree.Path(Mid(s)),
                            point => PathAnalizer.PA.is_switch[point] >= 0)));
                        if (site == null && type == Job.Run && attempt == 1)
                            site = routes.Local(c).Find(s => !s.Contains(c));
                        if (site == null) continue;
                        if (type == Job.Jam)
                        {
                            var test = new Work();
                            AddSwitches(test, tree.Path(Mid(site)));
                            if (test.Switches.Count == 0) continue;
                            int point = test.Switches[0].point;
                            jammed = PathAnalizer.PA.is_switch[point];
                            site = routes.Site(point);
                        }
                        if (type == Job.Engine)
                        {
                            if (c.Broken || RequestFault(Incident.Wheels, id) != null) continue;
                        }
                        if (type == Job.Wreck)
                        {
                            if (DamageAi(true, tree) != null || wreck == null) continue;
                            site = routes.Site(wreck.cur);
                        }
                        if (type == Job.Power) outage = true;
                        if (type == Job.Blaze) firePosition = site.Target;
                        var w = Assign(type, id, site);
                        float distance = tree.To(site);
                        w.Due = now + (type == Job.Blaze && !Tank(t) ? 300 : 0) + Mathf.Max(80, 210 - 12 * wave) + (float.IsInfinity(distance) ? 180 : distance / 22);
                        w.Text = JobNames[(int)type];
                        Message("Новый вызов • " + w.Text + " • " + lan.FindPlayer(id).Name);
                        routes.ClearJourneys();
                        nextSync = 0;
                        return;
                    }
                routes.ClearJourneys();
            }

            private void FillShift(float now, int capacity)
            {
                // Limit simultaneous emergencies independently of the number of drivers.
                crew.RemoveAll(w => w.Id < 0 && w.Type == Job.Run);
                for (int i = crew.Count; i < Mathf.Min(8, people); i++)
                {
                    int before = crew.Count;
                    NewIncident(now, crew.FindAll(w => w.Type != Job.Run).Count >= capacity);
                    if (crew.Count == before) break;
                }
            }

            private void AdvanceShift(float now, float dt)
            {
                int seconds = (int)(now - startedAt);
                int level = seconds / 300;
                if (level > wave) { wave = level; nextIncident = now; incidentIndex = wave % 6; }
                ReplaceCrew(now);
                foreach (var p in lan.Players)
                {
                    if (lan.ActiveTrain(p.Id)?.Collided == true)
                    {
                        if (crashes.Add(p.Id)) stability -= 12;
                    }
                    else crashes.Remove(p.Id);
                }
                int capacity = wave < 6 ? 1 : Mathf.Min(8, 2 + (wave - 6) / 2);
                if (now >= nextIncident)
                {
                    nextIncident = now + 2;
                    FillShift(now, capacity);
                }
                for (int i = crew.Count - 1; i >= 0; i--)
                {
                    var w = crew[i];
                    var t = Train(w.Id);
                    int left = Mathf.CeilToInt(w.Due - now);
                    if (t != null && t.Cab.Key == w.Key)
                    {
                        if (RequiresWork(w))
                        {
                            if (!WorkAtSite(w, t)) w.Active = false;
                            w.Wait = w.Active ? w.Wait + dt : 0;
                            w.Done = w.Wait >= 12;
                            w.Text = w.Type == Job.Blaze && !Tank(t) ? "Пригоните цистерну РОМ-3М • " + Place(w.A) :
                                (w.Type == Job.Jam ? "Стрелка №" + jammed + " • до 65 м" : Place(w.A)) +
                                (w.Active ? " • работа " + Mathf.CeilToInt(12 - w.Wait) + " с" : " • остановка и J");
                        }
                        else if (w.Type == Job.Engine)
                        {
                            w.Seen |= t.Cab.Broken;
                            w.Done = w.Seen && !t.Cab.Broken;
                            w.Goal = null;
                            w.Text = "Устраните поломку колёс";
                            if (!w.Seen && now - w.Created > 6)
                            {
                                w.Type = Job.Run;
                                w.Goal = w.A;
                                w.Text = "Резервный рейс • " + Place(w.A);
                            }
                        }
                        else if (w.Type == Job.Wreck)
                        {
                            w.Seen |= wreck != null && wreck.train_collided;
                            if (!w.Seen && now - w.Created > 8)
                            {
                                w.Type = Job.Run;
                                w.A = w.Goal = routes.Local(t.Cab).Find(s => !s.Contains(t.Cab));
                                routes.ClearJourneys();
                                wreck = null;
                                if (w.A == null) { crew.RemoveAt(i); continue; }
                            }
                            w.Done = w.Seen && (wreck == null || !wreck.train_collided || wreck.train_hidden);
                            w.Text = "Восстановите сошедший поезд ИИ краном";
                        }
                        else
                        {
                            w.Done = Stopped(t, w.A);
                            w.Text = "Остановка на " + Place(w.A);
                        }
                        w.Text += " • " + TimeText(Mathf.Max(0, left));
                    }
                    if (!w.Done && left > 0) continue;
                    if (w.Type == Job.Power) outage = false;
                    if (w.Type == Job.Jam) jammed = -1;
                    if (w.Type == Job.Blaze) firePosition = Vector3.zero;
                    if (w.Type == Job.Wreck) wreck = null;
                    int delta = w.Done ? 8 : -Mathf.Min(40, 18 + wave * 2);
                    stability = Mathf.Clamp(stability + delta, 0, 100);
                    Message(JobNames[(int)w.Type] + (w.Done ? " • выполнено +8" : " • время вышло " + delta));
                    crew.RemoveAt(i);
                    nextSync = 0;
                }
                Summary = "Смена " + TimeText(seconds) + " • уровень " + (wave + 1) + " • стабильность команды " + stability +
                    "/100 • рекорд " + TimeText(Plugin.ShiftRecord.Value);
                if (stability <= 0) End("Стабильность исчерпана", 0);
            }
        }
    }
}
