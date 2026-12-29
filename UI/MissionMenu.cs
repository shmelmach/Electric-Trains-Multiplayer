using UnityEngine;
using Dispatch = ElectricTrainsLan.LanManager.Dispatch;
using Incident = ElectricTrainsLan.LanManager.Dispatch.Incident;

namespace ElectricTrainsLan
{
    public partial class LanUI
    {
        private bool missionMenu;
        private bool gameEventsTab, editChances;
        private int missionClick = -1;
        private GUIStyle jobFont;
        private static readonly Color Yellow = new Color32(255, 239, 51, 255);
        private static readonly Color Pine = new Color32(0, 62, 28, 255);
        private static readonly Color Leaf = new Color32(17, 114, 28, 255);
        private static readonly Color DarkGreen = new Color32(0, 37, 19, 249);
        private static readonly string[] Requirements =
        {
            "", "Пассажирский поезд • остановка и ремонт",
            "Посадка дольше обычного на 30–60 секунд",
            "Резервный поезд между двумя станциями",
            "Вывоз пассажиров с общей станции",
            "На карте нужен доступный дизельный поезд",
            "Грузовые вагоны • смена получателя",
            "Зима, осадки, снегоочиститель и второй игрок"
        };
        private static readonly string[] GameRequirements =
        {
            "Ограничение скорости на перегоне",
            "Нужен электрифицированный участок",
            "Проверка и шлифовка рельсов",
            "Зимняя карта с осадками",
            "Участок для рельсоочистителя",
            "Только ваш состав",
            "Для схода нужен кран"
        };
        private static readonly int[] ChanceSteps = { -100, -10, -1, 1, 10, 100, 0 };
        private static readonly string[] ChanceButtons = { "−10", "−1", "−0,1", "+0,1", "+1", "+10", "Сброс" };
        private const int SelectJobs = 11, SelectGame = 12, EditOdds = 13, AdjustOdds = 100;

        private void HandleMissionClick(LanManager lan)
        {
            int code = missionClick;
            missionClick = -1;
            if (code == -1) return;
            if (code == 0) CloseOverlay();
            else if (code == 10) lan.Jobs.CycleMode();
            else if (code == SelectJobs || code == SelectGame) gameEventsTab = code == SelectGame;
            else if (code == EditOdds && lan.Mode == LanManager.LanMode.Host) editChances = !editChances;
            else if (code >= AdjustOdds && editChances)
            {
                int change = code - AdjustOdds;
                lan.Jobs.ChangeChance(change / ChanceSteps.Length, ChanceSteps[change % ChanceSteps.Length]);
            }
            else lan.Jobs.Ask((byte)code);
        }

        private static string Clock(int seconds) => (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");

        private static void Back(Rect rect, Color tint)
        {
            var c = GUI.color;
            GUI.color = tint;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = c;
        }

        private void Print(Rect rect, string value, int size, Color color, bool left = false)
        {
            if (jobFont == null)
                jobFont = new GUIStyle(GUI.skin.label) { padding = new RectOffset(), wordWrap = false, richText = false,
                    fontStyle = FontStyle.Bold, clipping = TextClipping.Clip };
            jobFont.font = RosterFont != null ? RosterFont : GUI.skin.label.font;
            jobFont.fontSize = size;
            jobFont.normal.textColor = color;
            jobFont.alignment = left ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
            var content = new GUIContent(value);
            float needed = jobFont.CalcSize(content).x;
            if (needed > rect.width) jobFont.fontSize = Mathf.Max(13, Mathf.FloorToInt(size * rect.width / needed));
            GUI.Label(rect, content, jobFont);
        }

        private void JobButton(Rect rect, string label, int code, bool primary = false, bool enabled = true)
        {
            var hover = rect.Contains(Event.current.mousePosition);
            Back(rect, !enabled ? Pine : primary ? (hover ? new Color(1, .8f, .1f) : Yellow) : hover ? Pine : Leaf);
            Print(rect, label, 22, !enabled ? Color.gray : primary ? Pine : Yellow);
            if (enabled && GUI.Button(rect, GUIContent.none, GUIStyle.none)) missionClick = code;
        }

        private void DrawChanceRow(Dispatch jobs, int code, int y)
        {
            int command = AdjustOdds + code * ChanceSteps.Length;
            for (int i = 0; i < 3; i++)
                JobButton(new Rect(330 + i * 73, y + 6, 69, 47), ChanceButtons[i], command + i);
            Back(new Rect(549, y + 6, 126, 47), Yellow);
            Print(new Rect(552, y + 6, 120, 47), jobs.ChanceLabel(code), 23, Pine);
            for (int i = 3; i < 6; i++)
                JobButton(new Rect(679 + (i - 3) * 73, y + 6, 69, 47), ChanceButtons[i], command + i);
            JobButton(new Rect(915, y + 6, 105, 47), ChanceButtons[6], command + 6);
        }

        private void DrawEventList(Dispatch jobs, bool editing)
        {
            JobButton(new Rect(0, 75, 518, 48), "ЗАДАНИЯ LAN", SelectJobs, !gameEventsTab);
            JobButton(new Rect(522, 75, 518, 48), "СОБЫТИЯ ИГРЫ", SelectGame, gameEventsTab);
            string launch = !jobs.Enabled ? "Выкл." : jobs.Manual ? "Запустить" : "Авто";
            for (int row = 0; row < 7; row++)
            {
                int y = 131 + row * 62;
                int code = gameEventsTab ? (int)Incident.Track + row : row + 1;
                if (row % 2 == 0) Back(new Rect(0, y, 1040, 59), Pine);
                string title = gameEventsTab ? Dispatch.GroupName(code) : Dispatch.Titles[code];
                Print(new Rect(20, y, 301, 59), title, 22, Yellow, true);
                if (editing)
                {
                    DrawChanceRow(jobs, code, y);
                    continue;
                }
                bool pair = code == (int)Incident.Engine || code == (int)Incident.Ai;
                Print(new Rect(334, y, pair ? 330 : 513, 59),
                    gameEventsTab ? GameRequirements[row] : Requirements[code], 19, Color.white, true);
                if (pair)
                {
                    bool ai = code == (int)Incident.Ai;
                    JobButton(new Rect(680, y + 5, 170, 49), ai ? "Поломка" : "Двигатель", code, false, jobs.Manual);
                    JobButton(new Rect(861, y + 5, 159, 49), ai ? "Сход" : "Колёса",
                        (int)(ai ? Incident.Derail : Incident.Wheels), false, jobs.Manual);
                }
                else JobButton(new Rect(861, y + 5, 159, 49), launch, code, false, jobs.Manual);
            }
        }

        private void DrawMissionMap(LanManager lan, float width, float height)
        {
            var jobs = lan.Jobs;
            var camera = controls.CTRL.Minimapcamera;
            if (camera == null || jobs.Current == Dispatch.Event.None) return;
            var mine = jobs.Mine;
            var focus = mine != null && !string.IsNullOrEmpty(mine.Marker) ? mine :
                jobs.Board.Find(b => !b.Done && !string.IsNullOrEmpty(b.Marker));
            if (focus == null) return;
            bool pickup = jobs.DieselPoint >= 0 && PathAnalizer.PA?.points != null &&
                jobs.DieselPoint < PathAnalizer.PA.points.Length;
            DrawTargetTrack(camera, focus, width, height);
            MapPin(camera, focus.Target, focus.Marker, Yellow, width, height, false);
            if (pickup)
                MapPin(camera, PathAnalizer.PA.points[jobs.DieselPoint], "Дизельный поезд",
                    new Color32(82, 244, 255, 255), width, height, true);
        }

        private static Vector2 MapPoint(Camera camera, Vector3 target, float width, float height)
        {
            Vector3 screen = camera.WorldToScreenPoint(target);
            return new Vector2(screen.x * width / Screen.width, height - screen.y * height / Screen.height);
        }

        // Keep the pivot in the same logical coordinates as the labels. The
        // outer HUD matrix already applies the display scale.
        private static Matrix4x4 AtPoint(Matrix4x4 hud, Vector2 pivot, float angle) =>
            hud * Matrix4x4.TRS(pivot, Quaternion.Euler(0, 0, angle), Vector3.one);

        private static void DrawTargetTrack(Camera camera, Dispatch.Brief focus, float width, float height)
        {
            var pa = PathAnalizer.PA;
            var points = pa?.points;
            int first = focus.TrackStart, last = focus.TrackEnd;
            if (points == null || first < 0 || last < first || last >= points.Length) return;
            var matrix = GUI.matrix;
            void Segment(Vector2 start, Vector2 end)
            {
                var delta = end - start;
                float length = delta.magnitude;
                if (length <= .01f) return;
                GUI.matrix = AtPoint(matrix, start, Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg);
                Back(new Rect(-1, -6, length + 2, 12), new Color32(0, 54, 38, 175));
                Back(new Rect(-1, -4, length + 2, 8), Yellow);
                Back(new Rect(-1, -1, length + 2, 2), Color.white);
            }
            try
            {
                // A wire repair has a single anchor between stations. Follow
                // the rails on each side as far as the stopping tolerance.
                if (first == last)
                {
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        float remaining = Dispatch.RepairRadius;
                        int index = first, direction = sign;
                        for (int n = 0; n < 32 && remaining > 0; n++)
                        {
                            pa.get_next_point(index, direction, out int next, out int nextDir);
                            if (next < 0 || next >= points.Length || index == next) break;
                            var end = Vector3.MoveTowards(points[index], points[next], remaining);
                            Segment(MapPoint(camera, points[index], width, height), MapPoint(camera, end, width, height));
                            remaining -= Vector3.Distance(points[index], points[next]);
                            index = next;
                            direction = nextDir;
                        }
                    }
                    return;
                }
                var previous = MapPoint(camera, points[first], width, height);
                for (int i = first + 1; i <= last; i++)
                {
                    var end = MapPoint(camera, points[i], width, height);
                    Segment(previous, end);
                    previous = end;
                }
            }
            finally { GUI.matrix = matrix; }
        }

        private void MapPin(Camera camera, Vector3 target, string label, Color tint, float width, float height, bool below)
        {
            Vector2 actual = MapPoint(camera, target, width, height);
            bool outside = actual.x < 0 || actual.x > width || actual.y < 0 || actual.y > height;
            Vector2 pin = outside ? new Vector2(Mathf.Clamp(actual.x, 23, width - 23),
                Mathf.Clamp(actual.y, 23, height - 23)) : actual;
            var matrix = GUI.matrix;
            try
            {
                if (outside)
                {
                    Vector2 dir = actual - pin;
                    GUI.matrix = AtPoint(matrix, pin, Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg);
                    for (int i = 0; i < 10; i++)
                        Back(new Rect(-9 + 2 * i, -11 + i, 2, 22 - 2 * i), tint);
                }
                else
                {
                    GUI.matrix = AtPoint(matrix, pin, 45f);
                    float radius = 13f + 2f * Mathf.Sin(Time.unscaledTime * 4f);
                    void Square(float r, Color color) => Back(new Rect(-r, -r, r * 2, r * 2), color);
                    Square(radius + 2, DarkGreen);
                    Square(radius, tint);
                    Square(radius - 4, DarkGreen);
                    Square(4, Color.white);
                }
            }
            finally { GUI.matrix = matrix; }
            bool down = pin.y < height * .105f + 100 || (below && pin.y < height - 70);
            float w = 184;
            var box = new Rect(Mathf.Clamp(pin.x - w / 2, 6, width - w - 6), pin.y + (down ? 26 : -59), w, 33);
            if (box.y < height * .105f + 41 && box.yMax > height * .105f &&
                Mathf.Abs(box.center.x - width / 2) < 445) box.y = height * .105f + 45;
            Back(box, DarkGreen);
            Back(new Rect(box.x, down ? box.y : box.yMax - 2, w, 2), tint);
            Print(new Rect(box.x + 5, box.y, w - 10, box.height), label, 18, tint);
        }

        private void DrawDutyHint(LanManager lan, float width, float height)
        {
            var jobs = lan.Jobs;
            bool notice = Time.realtimeSinceStartup < jobs.NoticeUntil && jobs.Notice != null;
            if (jobs.Current == Dispatch.Event.None && !notice) return;
            var rect = new Rect((width - 694) / 2, height * .105f, 694, 39);
            Back(rect, DarkGreen);
            Back(new Rect(rect.x, rect.y, 5, rect.height), Yellow);
            string hint = notice ? jobs.Notice : "J   •   " + (jobs.Mine?.Text ?? Dispatch.Titles[(int)jobs.Current]) +
                (jobs.Remaining > 0 ? "   " + Clock(jobs.Remaining) : "");
            Print(new Rect(rect.x + 14, rect.y, rect.width - 28, rect.height), hint, 18, Yellow);
        }

        private void DrawMissions(LanManager lan, float width, float height)
        {
            var jobs = lan.Jobs;
            bool host = lan.Mode == LanManager.LanMode.Host;
            bool editing = host && editChances;
            bool active = !editing && jobs.Current != Dispatch.Event.None;
            var old = GUI.matrix;
            const int w = 1040, h = 704;
            float k = Mathf.Min(1, width * .94f / w, height * .91f / h);
            GUI.matrix *= Matrix4x4.TRS(new Vector3((width - w * k) / 2, (height - h * k) / 2, 0),
                Quaternion.identity, new Vector3(k, k, 1));
            try
            {
                Back(new Rect(0, 0, w, h), DarkGreen);
                Back(new Rect(0, 0, w, 3), Yellow);
                Print(new Rect(24, 4, 713, 70), editing ? "Вероятности событий" :
                    active ? Dispatch.Titles[(int)jobs.Current] : "Задания и события", 38, Yellow, true);
                Print(new Rect(750, 4, 274, 70), "Очки команды   " + jobs.Points, 23, Color.white);
                if (!active) DrawEventList(jobs, editing);
                else
                {
                    Back(new Rect(0, 75, w, 48), new Color32(255, 207, 42, 255));
                    Print(new Rect(22, 75, 980, 48), "ОБЯЗАННОСТИ" +
                        (jobs.Remaining > 0 ? "    •    " + Clock(jobs.Remaining) : "    •    ДО ВОССТАНОВЛЕНИЯ СЕТИ"),
                        24, Pine, true);
                    int y = 131;
                    foreach (var b in jobs.Board)
                    {
                        var p = lan.Players.Find(m => m.Id == b.Owner);
                        bool mine = b.Owner == lan.LocalPlayerId;
                        Back(new Rect(0, y, w, 51), mine ? Leaf : Pine);
                        Print(new Rect(20, y, 193, 51), p == null ? "Свободно" : p.Name + (mine ? " • Вы" : ""),
                            20, PlayerColors.For(b.Owner), true);
                        Print(new Rect(224, y, 208, 51), b.Role, 19, Yellow, true);
                        Print(new Rect(441, y, 580, 51), b.Text, 19, b.Done ? Color.green : Color.white, true);
                        y += 55;
                    }
                }
                string info = editing ? (gameEventsTab ?
                    "Шанс за минуту   •   «Игра» — штатная частота   •   0% отключает автозапуск" :
                    "Первые два шанса — при открытии дверей, остальные — за минуту.  * По умолчанию") :
                    !jobs.Enabled ? "События отключены хостом. Свободная игра." :
                    active && jobs.Board.Exists(b => b.Owner < 0 && !b.Done) ? "Для замены перейдите в подходящий поезд. Хост назначит роль автоматически." :
                    active ? "Обязанности назначаются автоматически по доступным поездам." :
                    !jobs.Manual ? "Только автоматические события. Здесь появятся ваши обязанности." :
                    "Запуск доступен любому участнику. Условия проверит хост.";
                if (!editing && jobs.Notice != null && Time.realtimeSinceStartup < jobs.NoticeUntil) info = jobs.Notice;
                Print(new Rect(20, 574, 1000, 46), info, 21, Yellow);
                JobButton(new Rect(20, 629, 229, 56), "Закрыть   J", 0, true);
                if (!active)
                {
                    if (host) JobButton(new Rect(269, 629, 396, 56), editing ? "Готово" : "Вероятности событий", EditOdds, editing);
                    JobButton(new Rect(685, 629, 335, 56), jobs.ModeLabel, 10, false, host);
                }
                else
                {
                    if (host) JobButton(new Rect(264, 629, 212, 56), "Вероятности", EditOdds);
                    if (jobs.Mine?.Actionable == true) JobButton(new Rect(491, 629, 230, 56), "Начать ремонт", Dispatch.Action, true);
                    if (host) JobButton(new Rect(736, 629, 284, 56), "Отменить задание", Dispatch.Cancel);
                }
            }
            finally { GUI.matrix = old; }
        }
    }
}
