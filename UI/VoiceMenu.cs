using UnityEngine;

namespace ElectricTrainsLan
{
    public partial class LanUI
    {
        internal bool VoiceOpen { get; private set; }
        internal bool CanTalk => !quickChat && !OverlayOpen && controls.CTRL != null && controls.CTRL.keyboard_input_enabled;
        private string[] microphones;
        private void OpenVoice()
        {
            VoiceOpen = true;
            microphones = Microphone.devices;
        }

        private void DrawSpeakers(LanManager lan, float width, float height)
        {
            int y = (int)(height * .13f);
            foreach (var p in lan.Players)
            {
                if (!lan.Radio.Speaking(p.Id)) continue;
                var box = new Rect(width - 231, y, 215, 30);
                Back(box, DarkGreen);
                Print(box, "K  •  " + p.Name, 18, PlayerColors.For(p.Id));
                y += 32;
            }
            if (lan.Radio.Error != null && Input.GetKey(KeyCode.K))
                Print(new Rect(width - 460, y, 445, 35), lan.Radio.Error, 17, Yellow);
        }

        private void DrawVoice(LanManager lan, float width, float height)
        {
            var v = lan.Radio;
            float k = Mathf.Min(1, width * .94f / 870, height * .92f / 744);
            GUI.matrix *= Matrix4x4.TRS(new Vector3((width - 870 * k) / 2, (height - 744 * k) / 2), Quaternion.identity,
                new Vector3(k, k, 1));
            bool Button(int x, int y, int w, string text, bool on = false)
            {
                var rect = new Rect(x, y, w, 42);
                Back(rect, on ? Yellow : rect.Contains(Event.current.mousePosition) ? Pine : Leaf);
                Print(rect, text, 20, on ? Pine : Yellow);
                return GUI.Button(rect, GUIContent.none, GUIStyle.none);
            }
            int Level(int y, string title, int value, Color color)
            {
                Print(new Rect(30, y, 355, 42), title, 21, color, true);
                int change = Button(400, y, 64, "−") ? -10 : 0;
                if (Button(775, y, 64, "+")) change = 10;
                Back(new Rect(476, y + 17, 195, 9), Pine);
                Back(new Rect(476, y + 17, 195 * value / 200f, 9), Yellow);
                Print(new Rect(679, y, 90, 42), value == 0 ? "Выкл." : value + "%", 20, Color.white);
                return Mathf.Clamp(value + change, 0, 200);
            }
            Back(new Rect(0, 0, 870, 744), DarkGreen);
            Back(new Rect(0, 0, 870, 3), Yellow);
            Print(new Rect(25, 6, 820, 60), "Голосовой чат   •   Удерживайте K в игре", 30, Yellow);
            int index = System.Array.IndexOf(microphones, v.Device) + 1;
            bool next = Button(779, 72, 60, "▶");
            if (Button(30, 72, 60, "◀") || next)
            {
                int n = microphones.Length + 1;
                index = (index + (next ? 1 : n - 1)) % n;
                v.Select(index == 0 ? "" : microphones[index - 1]);
            }
            Print(new Rect(100, 72, 670, 42), v.Device.Length == 0 ? "Системный микрофон" : v.Device, 21, Color.white);
            if (Button(30, 125, 287, "Эффект • " + new[] { "Нет", "Рация", "Телефон" }[v.Effect.Value]))
                v.Effect.Value = (v.Effect.Value + 1) % 3;
            if (Button(329, 125, 340, v.Monitor ? "Остановить прослушивание" : "Прослушать себя", v.Monitor))
                v.Monitor = !v.Monitor;
            if (Button(680, 125, 159, "Обновить")) OpenVoice();
            v.Gain.Value = Level(178, "Микрофон", v.Gain.Value, Yellow);
            v.Volume.Value = Level(226, "Громкость голосов", v.Volume.Value, Yellow);
            Back(new Rect(30, 276, 809, 5), Pine);
            Back(new Rect(30, 276, 809 * v.Peak, 5), Yellow);
            Print(new Rect(30, 285, 809, 39), v.Error ?? (v.Monitor ? "Слышите только вы. Используйте наушники." :
                "Громкость отдельных игроков"), 20, Yellow);
            int y = 327;
            foreach (var p in lan.GetPlayersSorted())
            {
                if (p.Id == lan.LocalPlayerId || p.Id < 0 || p.Id >= 8) continue;
                v.Levels[p.Id] = Level(y, p.Name, v.Levels[p.Id], PlayerColors.For(p.Id));
                y += 48;
            }
            if (Button(30, 684, 809, "Назад   •   F8", true))
            {
                v.Monitor = false;
                VoiceOpen = false;
            }
        }
    }
}
