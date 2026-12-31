using System.Collections.Generic;
using UnityEngine;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        internal sealed partial class Dispatch
        {
            internal bool Preparing { get; private set; }
            private int requestedBy;
            private float retryAt;
            private string prepareText;

            private bool Prepare(Event kind, int player, string reason)
            {
                if (kind != Event.Blackout && (kind <= Event.Fire || kind == Event.Last || kind == Event.Night)) return false;
                if (!Layout() || kind == Event.Blizzard && Snowdrifts.SD == null && !WinterMap()) return false;
                var ready = new List<Game.PlayerSnapshot>();
                foreach (var p in lan.Players) if (Train(p.Id) is Game.PlayerSnapshot t) ready.Add(t);
                int max = kind == Event.Fire || kind == Event.Lost || kind == Event.Fragile ? 4 : kind == Event.Blizzard ? 6 : 8;
                if (ready.Count < (kind == Event.Blackout ? 1 : 2) || people > max) return false;
                bool missing = kind switch
                {
                    Event.Blackout => !ready.Exists(t => t.Cab.Wire && t.Cab.Power == 0) &&
                        System.Array.Exists(PathAnalizer.PA.electricity, e => e > .05f),
                    Event.Grid => !ready.Exists(t => t.Cab.Power == 0),
                    Event.Blizzard => Snowdrifts.SD == null || !ready.Exists(t => t.Cab.Plow) || !ready.Exists(t => t.Cab.Loco && !t.Cab.Plow && t.Cab.Power == 0 && t.Cab.CanCouple),
                    Event.Lost => !ready.Exists(t => t.Cab.Loco && !t.Cab.Passenger && t.Cab.CanCouple),
                    Event.Fragile => !ready.Exists(t => t.Cab.Freight),
                    Event.Mass => ready.FindAll(t => t.Cab.Passenger).Count < 2,
                    _ => false
                };
                if (!missing) return false;
                requestedBy = player;
                prepareText = reason;
                Current = kind;
                Preparing = true;
                Remaining = 0;
                revision++;
                retryAt = Time.realtimeSinceStartup + 2;
                Send();
                Message("Подготовка • " + reason);
                return true;
            }

            private void PreparationBoard()
            {
                Summary = prepareText;
                Board.Clear();
                foreach (var p in lan.Players)
                {
                    var t = Train(p.Id);
                    if (t == null) continue;
                    string hint = Current switch
                    {
                        Event.Blackout => "Пересядьте на АДМ-1.3 или добавьте её для ремонта сети",
                        Event.Lost => "Пересядьте на локомотив с возможностью сцепки",
                        Event.Fragile => "Возьмите гружёный состав или поезд сопровождения",
                        _ => prepareText
                    };
                    Board.Add(new Brief { Owner = p.Id, Key = t.Cab.Key, Role = "Подготовка", Text = hint });
                }
            }

            private void CheckPreparation(float now)
            {
                if (now < retryAt) return;
                retryAt = now + 3;
                string error = Start(Current, requestedBy, false, now);
                if (error != null) prepareText = error;
            }
        }
    }
}
