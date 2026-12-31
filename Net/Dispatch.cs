using System;
using System.Collections.Generic;
using System.IO;
using ElectricTrainsLan.Game;
using ElectricTrainsLan.Net;
using UnityEngine;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        internal sealed partial class Dispatch
        {
            internal enum Event : byte
            {
                None, Door, Delay, Cancelled, Evacuate, Blackout, Cargo, Snow,
                Fire, Grid, Blizzard, Lost, Mass, Fragile, Night, Last
            }
            internal static readonly string[] Titles = { "Свободная игра", "Неисправность дверей",
                "Задержка посадки", "Отмена рейса", "Эвакуация станции", "Энергетический кризис",
                "Сорванная поставка", "Снежный плен", "Огненный состав", "Блэкаут", "Снежная блокада",
                "Потерянные вагоны", "Массовая эвакуация", "Особо ценный груз", "Ночная смена", "Последняя смена" };
            internal bool Scenario => Current >= Event.Fire;
            internal const int ScenarioOffset = 22;
            internal const byte Action = 8, Cancel = 9;
            internal const byte Lock = 1, Weak = 2, Hold = 4;
            internal sealed class Brief
            {
                internal int Owner, Key;
                internal string Role, Text;
                internal string Marker;
                internal Vector3 Target;
                internal int TrackStart, TrackEnd;
                internal byte Effect;
                internal bool Done, Actionable;
            }

            private readonly LanManager lan;
            private readonly float[] requestAfter = new float[8];
            private float nextSync;
            private int revision;
            private bool manual;
            private readonly BepInEx.Configuration.ConfigEntry<bool> clientStarts;
            internal bool AllowClientStart { get; private set; }
            internal void ToggleClientStart()
            {
                if (lan.Mode != LanMode.Host) return;
                clientStarts.Value = AllowClientStart = !AllowClientStart;
                Send();
            }
            internal Event Current { get; private set; }
            internal int Remaining { get; private set; }
            internal int Points { get; private set; }
            internal string Notice { get; private set; }
            internal float NoticeUntil { get; private set; }
            internal readonly List<Brief> Board = new List<Brief>();
            internal bool Enabled => !lan.DisableRandomEvents || manual;
            internal bool Manual => manual;
            internal string ModeLabel => !lan.DisableRandomEvents ? (manual ? "События: авто + J" : "События: только авто") :
                manual ? "События: только J" : "События: выкл.";
            internal bool Dark => !Preparing && lan.IsLevelReady && (Current == Event.Blackout || Current == Event.Grid || outage);
            internal Brief Mine => Board.Find(b => b.Owner == lan.LocalPlayerId && !b.Done);
            internal byte Effect(MainTrain train)
            {
                if (Current == Event.None || train == null || controls.CTRL?.train != train) return 0;
                var b = Mine;
                return b != null && b.Key == train.GetInstanceID() ? b.Effect : (byte)0;
            }

            internal Dispatch(LanManager owner)
            {
                lan = owner;
                clientStarts = Plugin.Instance.Config.Bind("Game", "AllowClientScenarios", true, "Разрешить игрокам запуск сценариев через J.");
                AllowClientStart = clientStarts.Value;
                manual = Plugin.ManualMissions.Value;
                BindChances();
            }

            internal void CycleMode()
            {
                if (lan.Mode == LanMode.Client) return;
                if (!lan.DisableRandomEvents && manual) manual = false;
                else if (!lan.DisableRandomEvents) lan.DisableRandomEvents = true;
                else if (manual) lan.DisableRandomEvents = false;
                else manual = true;
                Plugin.DisableRandomEvents.Value = lan.DisableRandomEvents;
                Plugin.ManualMissions.Value = manual;
                if (!Enabled && Current != Event.None) End("События отключены", 0);
                if (lan.Mode == LanMode.Host && lan.IsLevelReady) Send();
            }

            internal void Reset()
            {
                AllowClientStart = clientStarts.Value;
                Preparing = false;
                ClearScenario();
                ClearFault();
                ClearSnow();
                lighting.Restore();
                duties.Clear();
                Board.Clear();
                routes = null;
                Current = Event.None;
                DieselPoint = -1;
                Points = Remaining = 0;
                nextSync = nextCheck = cooldown = 0;
                Notice = null;
                NoticeUntil = 0;
                Array.Clear(requestAfter, 0, requestAfter.Length);
                Array.Clear(openCab, 0, openCab.Length);
                Array.Clear(pendingFaults, 0, pendingFaults.Length);
                clearingSnow = clearingDirt = false;
                if (lan.Mode == LanMode.None)
                {
                    manual = Plugin.ManualMissions.Value;
                    lan.DisableRandomEvents = Plugin.DisableRandomEvents.Value;
                }
                revision++;
            }

            internal void Begin()
            {
                nextRoll = Time.realtimeSinceStartup;
            }

            internal void Notify(string message)
            {
                Notice = message;
                NoticeUntil = Time.realtimeSinceStartup + 7f;
            }

            private void Message(string text, int to = -1)
            {
                if (to <= 0) Notify(text);
                if (to == 0) return;
                var data = Protocol.Build(Protocol.MsgDutyNotice, w => w.Write(text));
                if (to < 0) lan.BroadcastToReady(data, -1);
                else lan.SendToPlayer(to, data);
            }

            internal void Ask(byte code)
            {
                if (!lan.IsLevelReady || lan.Reconnecting) return;
                if (code == AcceptTow && !TowStopped) { Notify("Сначала полностью остановите локомотив."); return; }
                if (lan.Mode == LanMode.Host) Request(0, code, revision);
                else lan.client?.Send(Protocol.Build(Protocol.MsgDutyRequest, w =>
                {
                    w.Write(lan.assignedLoadId); w.Write(code); w.Write(revision);
                }));
            }

            internal void Request(int player, byte code, int expected)
            {
                if (lan.Mode != LanMode.Host || !lan.IsLevelReady || player < 0 || player >= 8) return;
                float now = Time.realtimeSinceStartup;
                if (code != Cancel && now < requestAfter[player]) return;
                requestAfter[player] = now + .5f;
                if (expected != revision) { Message("Задание изменилось. Откройте список ещё раз.", player); return; }
                if (!Enabled) { Message("Хост отключил события.", player); return; }
                if (code == Cancel && player == 0 && Current != Event.None)
                {
                    End("Задание отменено хостом", 0);
                    return;
                }
                if (code == AcceptTow || code == SkipTow)
                {
                    ChooseFireTow(player, code, now);
                    return;
                }
                if (code == Action && Current != Event.None && !Preparing)
                {
                    if (Scenario) ScenarioAction(player);
                    else Activate(player);
                    return;
                }
                if (!manual) { Message("Включён только автоматический запуск.", player); return; }
                if (Current != Event.None) { Message("Сначала завершите текущее задание.", player); return; }
                if (code >= (byte)Incident.Track && code <= (byte)Incident.Derail)
                {
                    TriggerIncident((Incident)code, player);
                    return;
                }
                if (code >= 30 && code <= 37)
                {
                    if (player != 0 && !AllowClientStart) { Message("Сценарии запускает только хост.", player); return; }
                    code -= ScenarioOffset;
                }
                else if (code == 0 || code > (byte)Event.Snow) return;
                var kind = (Event)code;
                string reason = Start(kind, player, false, now);
                if (reason != null && !Prepare(kind, player, reason)) Message(reason, player);
            }


            internal void Send(int to = -1)
            {
                if (lan.Mode != LanMode.Host) return;
                if (Preparing) PreparationBoard();
                else if (Scenario) ScenarioBoard();
                else UpdateBoard();
                if (Current == Event.Lost && !Preparing) UpdateSearchCars();
                var packet = Protocol.Build(Protocol.MsgDispatch, w =>
                {
                    w.Write(revision); w.Write((byte)Current);
                    w.Write(lan.DisableRandomEvents); w.Write(manual);
                    w.Write(AllowClientStart); w.Write(Preparing);
                    w.Write(DieselPoint);
                    WriteScenario(w);
                    w.Write(Remaining); w.Write(Points); w.Write((byte)Board.Count);
                    foreach (var b in Board)
                    {
                        w.Write(b.Owner); w.Write(b.Key); w.Write(b.Role); w.Write(b.Text);
                        w.Write(b.Effect); w.Write(b.Done); w.Write(b.Actionable);
                        w.Write(b.Marker ?? "");
                        if (!string.IsNullOrEmpty(b.Marker))
                        {
                            WriteVector3(w, b.Target);
                            w.Write(b.TrackStart);
                            w.Write(b.TrackEnd);
                        }
                    }
                    WriteSearchCars(w);
                    WriteTow(w);
                });
                if (to < 0) lan.BroadcastToReady(packet, -1);
                else lan.SendToPlayer(to, packet);
            }

            internal void Receive(BinaryReader r)
            {
                int stamp = r.ReadInt32();
                var kind = (Event)r.ReadByte();
                bool disable = r.ReadBoolean(), byHand = r.ReadBoolean();
                AllowClientStart = r.ReadBoolean(); Preparing = r.ReadBoolean();
                int diesel = r.ReadInt32();
                ReadScenario(r);
                int left = r.ReadInt32(), points = r.ReadInt32();
                int count = r.ReadByte();
                if (kind > Event.Last || count > 8) throw new InvalidDataException("Mission");
                var items = new List<Brief>();
                for (int i = 0; i < count; i++)
                {
                    var item = new Brief
                    {
                        Owner = r.ReadInt32(),
                        Key = r.ReadInt32(),
                        Role = r.ReadString(),
                        Text = r.ReadString(),
                        Effect = r.ReadByte(),
                        Done = r.ReadBoolean(),
                        Actionable = r.ReadBoolean()
                    };
                    if (item.Owner < -1 || item.Owner > 7 || item.Text.Length > 300 || item.Role.Length > 64)
                        throw new InvalidDataException("Duty");
                    item.Marker = r.ReadString();
                    if (item.Marker.Length > 0)
                    {
                        item.Target = ReadVector3(r);
                        item.TrackStart = r.ReadInt32();
                        item.TrackEnd = r.ReadInt32();
                    }
                    items.Add(item);
                }
                ReadSearchCars(r, stamp, kind);
                ReadTow(r, stamp, kind);
                Board.Clear();
                Board.AddRange(items);
                revision = stamp;
                Current = kind;
                DieselPoint = diesel;
                lan.DisableRandomEvents = disable;
                manual = byHand;
                Remaining = left;
                Points = points;
            }
        }
    }
}
