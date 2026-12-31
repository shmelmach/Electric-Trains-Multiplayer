using UnityEngine;

namespace ElectricTrainsLan
{
    public partial class LanUI
    {
        private GUIStyle rosterStyle;
        internal Font RosterFont;

        private void DrawPlayers(LanManager lan, float width, float height)
        {
            if (rosterStyle == null)
                rosterStyle = new GUIStyle(GUI.skin.label)
                {
                    richText = false, wordWrap = false, clipping = TextClipping.Clip,
                    padding = new RectOffset(), fontStyle = FontStyle.Bold
                };

            rosterStyle.font = RosterFont != null ? RosterFont : GUI.skin.label.font;
            var players = lan.GetPlayersSorted();
            const int wide = 1000, row = 66;
            int tall = 109 + players.Count * row;
            var oldMatrix = GUI.matrix;
            var oldColor = GUI.color;
            float scale = Mathf.Min(1f, width * .92f / wide, height * .74f / tall);
            GUI.matrix *= Matrix4x4.TRS(new Vector3((width - wide * scale) / 2f,
                (height - tall * scale) / 2f, 0), Quaternion.identity, new Vector3(scale, scale, 1));
            Color gold = new Color32(255, 239, 51, 255);
            Color green = new Color32(0, 70, 32, 255);
            Color pale = new Color32(203, 236, 205, 255);
            Color warning = new Color32(255, 155, 95, 255);

            void Fill(float x, float y, float w, float h, Color color)
            {
                GUI.color = color;
                GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
                GUI.color = Color.white;
            }

            void Cell(float x, float y, float w, float h, string value, Color color, int size, bool left = false)
            {
                rosterStyle.alignment = left ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
                rosterStyle.normal.textColor = color;
                rosterStyle.fontSize = size;
                var text = new GUIContent(value.Replace('\n', ' ').Replace('\r', ' '));
                float need = rosterStyle.CalcSize(text).x;
                if (need > w) rosterStyle.fontSize = Mathf.Max(15, Mathf.FloorToInt(size * w / need));
                GUI.Label(new Rect(x, y, w, h), text, rosterStyle);
            }

            try
            {
                Fill(0, 0, wide, tall, new Color32(0, 36, 16, 246));
                Fill(0, 0, wide, 3, gold);
                Cell(24, 3, 780, 61, "ИГРОКИ  •  " + players.Count, gold, 32, true);
                Cell(850, 3, 150, 61, "TAB", pale, 19);
                Fill(0, 64, wide, 43, new Color32(255, 204, 36, 255));
                Cell(24, 64, 272, 43, "ИГРОК", green, 20, true);
                Cell(300, 64, 225, 43, "ПОЕЗД", green, 20);
                Cell(525, 64, 130, 43, "КМ/Ч", green, 20);
                Cell(655, 64, 205, 43, "ДОСТУП", green, 20);
                Cell(860, 64, 140, 43, "ПИНГ", green, 20);

                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    int y = 107 + i * row;
                    bool local = p.Id == lan.LocalPlayerId;
                    bool late = !local && (p.IsHost ? lan.HostSilence > 3f :
                        lan.Mode == LanManager.LanMode.Host && Time.realtimeSinceStartup - p.LastPacketAt > 3f);
                    var train = lan.ActiveTrain(p.Id);
                    var color = PlayerColors.For(p.Id);
                    if (local) Fill(0, y, wide, row, green);
                    else if (i % 2 == 1) Fill(0, y, wide, row, new Color32(0, 53, 24, 255));
                    Fill(0, y + 6, 6, row - 12, color);
                    Cell(24, y + 3, 266, 34, (lan.Radio.Speaking(p.Id) ? "K • " : "") + p.Name, color, 23, true);
                    string role = p.IsHost ? "Хост" : "Игрок";
                    if (local) role += "  •  Вы";
                    Cell(24, y + 35, 266, 26, role, pale, 16, true);
                    Cell(305, y, 215, row, string.IsNullOrEmpty(train?.TrainName) ? "—" : train.TrainName, Color.white, 21);
                    Cell(525, y, 130, row, train == null || p.Away ? "—" :
                        ((int)(Mathf.Abs(train.Speed) * 1.8f)).ToString(), Color.white, 23);
                    string access = p.Away ? "Нет связи" : !p.Ready ? "Загрузка…" : late ? "Задержка" :
                        p.AccessOpen ? "Открыт" : "Закрыт";
                    Cell(655, y, 205, row, access, p.Away || late ? warning : pale, 20);
                    int ping = p.IsHost || p.Away || late ? -1 : p.PingMs;
                    if (local && !p.IsHost && ping < 0) ping = players.Find(m => m.IsHost)?.PingMs ?? -1;
                    Cell(860, y, 140, row, ping < 0 ? "—" : ping + " мс",
                        ping >= 200 ? warning : ping >= 90 ? gold : pale, 20);
                }
                Fill(0, tall - 2, wide, 2, gold);
            }
            finally
            {
                GUI.color = oldColor;
                GUI.matrix = oldMatrix;
            }
        }
    }
}
