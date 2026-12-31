using BepInEx.Configuration;
using UnityEngine;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        internal sealed partial class Dispatch
        {
            // Game event codes are also request IDs. The last two generators
            // each have two possible outcomes, selectable separately in J.
            internal enum Incident : byte { Track = 20, Wire, Roughness, Snow, Dirt, Engine, Ai, Wheels, Derail }
            internal static readonly string[] IncidentNames = {
                "Повреждение пути", "Обрыв контактной сети", "Неровности пути",
                "Снежные заносы", "Загрязнение рельсов", "Поломка двигателя",
                "Поломка поезда ИИ", "Поломка колёс", "Сход поезда ИИ"
            };
            private readonly ConfigEntry<float>[] chances = new ConfigEntry<float>[(int)Incident.Ai + 1];

            private void BindChances()
            {
                void Bind(int code, string key, string title)
                {
                    chances[code] = Plugin.Instance.Config.Bind("EventChances", key, -1f,
                        new ConfigDescription(title + ". Проценты за " + (code <= 2 ? "открытие дверей" : "минуту") +
                            ". Значение -1 возвращает стандартные настройки.", new AcceptableValueRange<float>(-1, 100)));
                }
                for (int i = 1; i < Titles.Length; i++) Bind(i, ((Event)i).ToString(), Titles[i]);
                for (int i = (int)Incident.Track; i <= (int)Incident.Ai; i++)
                    Bind(i, "Game" + (Incident)i, GroupName(i));
            }

            internal static string GroupName(int code) => code == (int)Incident.Engine ? "Поломка своего поезда" :
                code == (int)Incident.Ai ? "Происшествие с ИИ" : IncidentNames[code - (int)Incident.Track];

            private float Chance(int code)
            {
                float value = chances[code].Value;
                if (value >= 0f) return value;
                switch ((Event)code)
                {
                    case Event.Door: return .5f;
                    case Event.Delay: return 5 + 5 * Scale;
                    case Event.Cancelled: return 4;
                    case Event.Evacuate: return .2f + 2.8f * Scale;
                    case Event.Blackout: return 5;
                    case Event.Cargo: return 3;
                    case Event.Snow: return 5;
                    default: return code < (int)Incident.Track ? random.Next(10, 51) / 10f : -1;
                }
            }

            internal bool Overrides(Incident kind) => chances[(int)kind].Value >= 0f;

            internal string ChanceLabel(int code)
            {
                if (code >= (int)Event.Fire && code <= (int)Event.Last && chances[code].Value < 0) return "1–5% *";
                float chance = Chance(code);
                if (chance < 0) return "Игра";
                string label = chance.ToString("0.#").Replace('.', ',') + "%";
                return chances[code].Value < 0 ? label + " *" : label;
            }

            internal void ChangeChance(int code, int tenths)
            {
                if (lan.Mode != LanMode.Host || code < 1 || code >= chances.Length || chances[code] == null) return;
                float initial = code >= (int)Event.Fire && code <= (int)Event.Last && chances[code].Value < 0 ?
                    3 : Mathf.Max(0, Chance(code));
                chances[code].Value = tenths == 0 ? -1f : Mathf.Clamp(Mathf.RoundToInt(initial * 10) + tenths, 0, 1000) / 10f;
            }

            private void RollGameEvents()
            {
                for (int code = (int)Incident.Track; code <= (int)Incident.Ai; code++)
                {
                    var kind = (Incident)code;
                    if (!Overrides(kind) || !Roll(Chance(code))) continue;
                    if (kind == Incident.Engine && random.Next(2) == 1) kind = Incident.Wheels;
                    if (kind == Incident.Ai && controls.CTRL.crane_mode && random.Next(2) == 1) kind = Incident.Derail;
                    TriggerIncident(kind, -1);
                }
            }
        }
    }
}
