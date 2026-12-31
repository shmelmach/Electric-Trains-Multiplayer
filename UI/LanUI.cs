using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using ElectricTrainsLan.Net;
using UnityEngine;

namespace ElectricTrainsLan
{
    /// <summary>
    /// F8 overlay: session setup, player list, ping and chat.
    /// </summary>
    [DefaultExecutionOrder(-500)]
    public partial class LanUI : MonoBehaviour
    {
        public static LanUI Instance;

        public bool OverlayOpen;
        private bool quickChat;
        private int chatOpenedFrame;
        private string quickText = "";
        private GUIStyle hudStyle, inputStyle, signalStyle;
        private float lastChatTime = -1f;

        private const int ActionNone = 0;
        private const int ActionHost = 1;
        private const int ActionJoin = 2;
        private const int ActionStop = 3;
        private const int ActionChat = 4;
        private const int ActionToggleAccess = 5;

        private string nameField = "Player";
        private string addressField = "127.0.0.1";
        private string portField = "27055";
        private string chatField = "";
        private string pendingChat = null;
        private int pendingAction = ActionNone;

        private Vector2 chatScroll;
        private int lastChatCount = -1;
        private bool initialized;
        private controls suppressedInput;
        private bool cursorSaved;
        private CursorLockMode savedLockMode;
        private bool savedCursorVisible;

        private GUIStyle panelStyle;
        private GUIStyle titleStyle;
        private GUIStyle headerStyle;
        private GUIStyle labelStyle;
        private GUIStyle smallStyle;
        private GUIStyle statusStyle;
        private GUIStyle chatStyle;
        private Texture2D panelTexture;
        private Texture2D lineTexture;
        private string localAddresses = "";
        internal string LocalAddresses => localAddresses;

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            Initialize();
        }

        private void OnDestroy()
        {
            CloseOverlay();
            if (Instance == this) Instance = null;
            if (panelTexture != null) Destroy(panelTexture);
            if (lineTexture != null) Destroy(lineTexture);
        }

        private void Update()
        {
            if (!initialized) Initialize();

            if (controls.CTRL == null)
            {
                CloseOverlay();
                return;
            }

            var lan = LanManager.Instance;
            if (lan == null) return;
            if ((quickChat || missionMenu || VoiceOpen) && (!lan.IsLevelReady || lan.Reconnecting)) CloseOverlay();
            if (Input.GetKeyDown(KeyCode.F8))
            {
                if (quickChat || missionMenu || VoiceOpen) CloseOverlay();
                ToggleOverlay();
            }
            else if (!quickChat && Input.GetKeyDown(KeyCode.J))
            {
                if (missionMenu) CloseOverlay();
                else if (!OverlayOpen && lan.IsLevelReady && !lan.Reconnecting &&
                    controls.CTRL.keyboard_input_enabled && !Game.LanPatches.IsGamePaused(controls.CTRL))
                {
                    ToggleOverlay();
                    missionMenu = true;
                }
            }
            else if (!OverlayOpen && !quickChat && lan.IsLevelReady && !lan.Reconnecting &&
                     controls.CTRL.keyboard_input_enabled && !Game.LanPatches.IsGamePaused(controls.CTRL) &&
                     Input.GetKeyDown(KeyCode.T))
            {
                quickChat = true;
                chatOpenedFrame = Time.frameCount;
                quickText = "";
            }

            if (OverlayOpen || quickChat || lan.Reconnecting) SuppressGameInput();
            else RestoreGameInput();
            if (OverlayOpen)
            {
                FreeCursor();
                if (missionMenu) HandleMissionClick(lan);
                else HandlePendingAction();
            }
            int count = lan.Chat.Count;
            float stamp = count == 0 ? -1f : lan.Chat[count - 1].Time;
            if (count != lastChatCount || lastChatTime != stamp)
            {
                lastChatTime = stamp;
                lastChatCount = count;
                chatScroll.y = float.MaxValue;
            }
        }

        private void Initialize()
        {
            initialized = true;
            LanManager manager = LanManager.Instance;
            if (manager == null) return;

            nameField = manager.PlayerName;
            addressField = manager.JoinAddress;
            portField = manager.Port.ToString();
            localAddresses = BuildLocalAddressList();
        }

        public void CloseOverlay()
        {
            VoiceOpen = false;
            if (LanManager.Instance?.Radio != null) LanManager.Instance.Radio.Monitor = false;
            missionMenu = false;
            editChances = gameEventsTab = scenarioTab = false;
            missionClick = -1;
            quickChat = false;
            pendingAction = ActionNone;
            OverlayOpen = false;
            RestoreGameInput();
            RestoreCursor();
        }

        private void ToggleOverlay()
        {
            OverlayOpen = !OverlayOpen;

            if (OverlayOpen)
            {
                var manager = LanManager.Instance;
                if (manager != null)
                {
                    nameField = manager.PlayerName;
                    portField = manager.Port.ToString();
                    addressField = manager.JoinAddress;
                }
                savedLockMode = Cursor.lockState;
                savedCursorVisible = Cursor.visible;
                cursorSaved = true;
                SuppressGameInput();
                FreeCursor();
            }
            else
            {
                RestoreGameInput();
                RestoreCursor();
            }
        }

        private void SuppressGameInput()
        {
            controls ctrl = controls.CTRL;
            if (ctrl == null) return;
            if (ctrl.keyboard_input_enabled)
            {
                ctrl.keyboard_input_enabled = false;
                suppressedInput = ctrl;
            }
        }

        private void RestoreGameInput()
        {
            if (suppressedInput != null && suppressedInput == controls.CTRL)
                suppressedInput.keyboard_input_enabled = true;
            suppressedInput = null;
        }

        private void FreeCursor()
        {
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
        }

        private void RestoreCursor()
        {
            if (!cursorSaved) return;
            cursorSaved = false;
            Cursor.visible = savedCursorVisible;
            Cursor.lockState = savedLockMode;
        }

        private void HandlePendingAction()
        {
            int action = pendingAction;
            pendingAction = ActionNone;

            LanManager manager = LanManager.Instance;
            if (manager == null) return;

            switch (action)
            {
                case ActionHost:
                {
                    ApplyFields(manager);
                    manager.StartHost();
                    break;
                }
                case ActionJoin:
                {
                    ApplyFields(manager);
                    manager.StartClient();
                    break;
                }
                case ActionStop:
                {
                    manager.StopSession("Сессия остановлена");
                    break;
                }
                case ActionChat:
                {
                    if (!string.IsNullOrEmpty(pendingChat))
                    {
                        manager.SendChat(pendingChat);
                    }
                    pendingChat = null;
                    break;
                }
                case ActionToggleAccess:
                {
                    manager.ToggleLocalTrainAccess();
                    break;
                }
            }
        }

        private void ApplyFields(LanManager manager)
        {
            manager.PlayerName = Protocol.SafeName(nameField);
            nameField = manager.PlayerName;

            string address = string.IsNullOrEmpty(addressField) ? "127.0.0.1" : addressField.Trim();
            manager.JoinAddress = address;
            addressField = address;

            int port;
            if (int.TryParse(portField, out port) && port > 0 && port <= 65535)
            {
                manager.Port = port;
            }
            portField = manager.Port.ToString();
        }

        private void OnGUI()
        {
            LanManager manager = LanManager.Instance;
            if (manager != null && manager.Ghosts != null)
            {
                manager.Ghosts.DrawNameTags();
            }

            if (manager == null || controls.CTRL == null) return;
            if (!OverlayOpen && !manager.IsConnected &&
                (string.IsNullOrEmpty(manager.StatusText) || Time.realtimeSinceStartup - manager.StatusTime > 7f)) return;

            EnsureStyles();

            float scale = Mathf.Clamp(
                Mathf.Min(Screen.width / 1500f, Screen.height / 950f), 0.7f, 1.5f);

            Matrix4x4 oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity,
                new Vector3(scale, scale, 1f));

            if (VoiceOpen)
            {
                DrawVoice(manager, Screen.width / scale, Screen.height / scale);
                GUI.matrix = oldMatrix;
                return;
            }
            if (missionMenu)
            {
                DrawMissions(manager, Screen.width / scale, Screen.height / scale);
                GUI.matrix = oldMatrix;
                return;
            }
            if (!OverlayOpen)
            {
                DrawHud(manager, Screen.width / scale, Screen.height / scale);
                GUI.matrix = oldMatrix;
                return;
            }

            Rect panel = new Rect(24f, 24f, 560f, 700f);
            GUI.DrawTexture(panel, panelTexture, ScaleMode.StretchToFill);
            GUI.Label(new Rect(panel.x + 20f, panel.y + 14f, panel.width - 40f, 32f),
                "Electric Trains — LAN", titleStyle);
            if (manager.IsLevelReady && !manager.Reconnecting &&
                GUI.Button(new Rect(panel.x + 357, panel.y + 11, 184, 36), "Голосовой чат  •  K"))
                OpenVoice();

            GUILayout.BeginArea(new Rect(panel.x + 20f, panel.y + 56f,
                panel.width - 40f, panel.height - 76f));

            DrawStatus(manager);
            GUILayout.Space(6f);

            if (manager.Mode == LanManager.LanMode.None)
            {
                DrawSetup(manager);
            }
            else
            {
                DrawSession(manager);
            }

            GUILayout.FlexibleSpace();
            DrawChat(manager);

            GUILayout.Space(4f);
            GUILayout.Label("F8 — меню     J — события     Tab — игроки     T — чат", smallStyle);

            GUILayout.EndArea();
            GUI.matrix = oldMatrix;
        }

        private static string FormatLine(LanChatLine line)
        {
            // Only our colour tag may be interpreted as markup.
            string color = ColorUtility.ToHtmlStringRGB(PlayerColors.For(line.PlayerId));
            return "<color=#" + color + ">" + line.Sender.Replace('<', '‹') + "</color>  " +
                line.Text.Replace('<', '‹');
        }

        private void DrawHud(LanManager lan, float width, float height)
        {
            float now = Time.realtimeSinceStartup;
            if (!lan.IsConnected)
            {
                DrawBanner(width, lan.StatusText, new Color(1f, 0.75f, 0.4f));
                return;
            }
            if (lan.Reconnecting)
            {
                DrawBanner(width, "Нет связи  •  Переподключение  " + Mathf.CeilToInt(lan.RetrySeconds) +
                    " с  •  F8 — отменить через меню", new Color(1f, 0.5f, 0.4f));
                return;
            }
            if (!lan.IsLevelReady) return;
            int ping = -1;
            float silence = 0f;
            bool host = lan.Mode == LanManager.LanMode.Host;
            string absent = null;
            foreach (var member in lan.Players)
            {
                if (member.Away) { absent = member.Name; continue; }
                if (!member.Ready || member.Id == lan.LocalPlayerId || (!host && !member.IsHost)) continue;
                silence = Mathf.Max(silence, host ? now - member.LastPacketAt : lan.HostSilence);
                ping = Mathf.Max(ping, member.PingMs);
            }

            int quality = silence > 3f ? 0 : ping < 0 ? -1 : ping < 90 ? 3 : ping < 200 ? 2 : 1;
            Color tint = quality < 0 ? Color.white : quality == 3 ? new Color(0.52f, 0.96f, 0.65f) :
                quality == 2 ? new Color(1f, 0.82f, 0.35f) : new Color(1f, 0.45f, 0.37f);
            string label = host ? "Хост" : "LAN";
            label += quality == 0 ? "  •  Нет ответа" : ping >= 0 ? "  •  " + ping + " мс" : "  •  —";
            DrawSignal(label, quality, tint, Screen.width / width);
            DrawSpeakers(lan, width, height);
            if (absent != null) DrawBanner(width, absent + " потерял связь", new Color(1f, 0.65f, 0.45f));

            if (!quickChat && Input.GetKey(KeyCode.Tab) && controls.CTRL.keyboard_input_enabled &&
                !Game.LanPatches.IsGamePaused(controls.CTRL))
            {
                if (Event.current.type == EventType.Repaint) DrawPlayers(lan, width, height);
                return;
            }

            if (controls.CTRL.minimap_enabled && Event.current.type == EventType.Repaint)
                DrawMissionMap(lan, width, height);
            if (!quickChat) DrawDutyHint(lan, width, height);
            const float size = 515f;
            float bottom = height - 108f;
            if (quickChat)
            {
                var e = Event.current;
                if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Escape ||
                    e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
                {
                    if (e.keyCode != KeyCode.Escape && !string.IsNullOrWhiteSpace(quickText))
                        lan.SendChat(quickText.Trim());
                    e.Use();
                    GUI.FocusControl(null);
                    quickChat = false;
                    return;
                }
                GUI.DrawTexture(new Rect(20, bottom, size, 68), panelTexture);
                GUI.SetNextControlName("lan_quick_chat");
                quickText = GUI.TextField(new Rect(29, bottom + 7, size - 18, 31), quickText, 200, inputStyle);
                if (Time.frameCount > chatOpenedFrame || e.type == EventType.Repaint)
                    GUI.FocusControl("lan_quick_chat");
                GUI.Label(new Rect(30, bottom + 41, size - 20, 23), "Enter — отправить     Esc — отменить", smallStyle);
            }
            for (int i = lan.Chat.Count - 1; i >= 0 && i >= lan.Chat.Count - 4; i--)
            {
                var line = lan.Chat[i];
                if (!quickChat && now - line.Time > 8f) break;
                var text = new GUIContent(FormatLine(line));
                float row = chatStyle.CalcHeight(text, size - 20f) + 8f;
                bottom -= row;
                GUI.DrawTexture(new Rect(20, bottom, size, row), panelTexture);
                GUI.Label(new Rect(30, bottom + 4, size - 20, row - 4), text, chatStyle);
            }
        }

        private void DrawSignal(string label, int quality, Color tint, float scale)
        {
            // Work in physical pixels so all three bars have identical widths and gaps.
            int Px(float units) => Mathf.RoundToInt(units * scale);
            var matrix = GUI.matrix;
            var color = GUI.color;
            GUI.matrix = Matrix4x4.identity;
            try
            {
                signalStyle.fontSize = Px(16);
                signalStyle.normal.textColor = tint;
                var text = new GUIContent(label);
                int textWidth = Mathf.CeilToInt(signalStyle.CalcSize(text).x);
                int bar = Px(4), step = bar + Px(2), gap = Px(9), pad = Px(12);
                int width = pad * 2 + step * 2 + bar + gap + textWidth;
                int x = Screen.width - Px(19) - width;
                int y = Mathf.RoundToInt(Screen.height * 0.08f);
                int half = Px(17);
                GUI.DrawTexture(new Rect(x, y, width, half * 2), panelTexture);
                int baseline = y + half + Px(8);
                for (int i = 0; i < 3; i++)
                {
                    int h = i == 2 ? Px(8) * 2 : Px(6 + i * 5);
                    GUI.color = i < quality ? tint : Color.gray;
                    GUI.DrawTexture(new Rect(x + pad + i * step, baseline - h, bar, h), Texture2D.whiteTexture);
                }
                GUI.color = color;
                GUI.Label(new Rect(x + width - pad - textWidth, y, textWidth, half * 2), text, signalStyle);
            }
            finally
            {
                GUI.color = color;
                GUI.matrix = matrix;
            }
        }

        private void DrawBanner(float width, string message, Color tint)
        {
            var box = new Rect(width * 0.5f - 275f, 18f, 550f, 41f);
            GUI.DrawTexture(box, panelTexture);
            hudStyle.normal.textColor = tint;
            GUI.Label(box, message, hudStyle);
        }

        private void DrawStatus(LanManager manager)
        {
            if (string.IsNullOrEmpty(manager.StatusText)) return;

            float age = Time.realtimeSinceStartup - manager.StatusTime;
            if (age > 20f) return;

            GUILayout.Label(manager.StatusText, statusStyle);
        }

        private void DrawSetup(LanManager manager)
        {
            GUILayout.Label("Настройки", headerStyle);

            GUILayout.BeginHorizontal();
            GUILayout.Label("Имя:", labelStyle, GUILayout.Width(80f));
            nameField = GUILayout.TextField(nameField, 24, GUILayout.Height(26f));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("IP хоста:", labelStyle, GUILayout.Width(80f));
            addressField = GUILayout.TextField(addressField, 64, GUILayout.Height(26f));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Порт:", labelStyle, GUILayout.Width(80f));
            portField = GUILayout.TextField(portField, 6, GUILayout.Height(26f));
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(localAddresses))
            {
                GUILayout.Label("Мой IP: " + localAddresses, smallStyle);
            }

            if (GUILayout.Button(manager.Jobs.ModeLabel)) manager.Jobs.CycleMode();

            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Создать игру", GUILayout.Height(34f)))
            {
                pendingAction = ActionHost;
            }
            if (GUILayout.Button("Подключиться", GUILayout.Height(34f)))
            {
                pendingAction = ActionJoin;
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);
            GUILayout.Label(
                "Хост: нажмите «Создать игру», затем запустите фриплей. " +
                "Клиент: подключитесь из главного меню — мир хоста загрузится автоматически.",
                smallStyle);
        }

        private void DrawSession(LanManager manager)
        {
            string mode = manager.Mode == LanManager.LanMode.Host ? "Хост" : "Клиент";
            string state = manager.Reconnecting ? "нет связи, повторное подключение " +
                Mathf.CeilToInt(manager.RetrySeconds) + " с" : manager.IsLevelReady ? "мир готов" : "ожидание мира";
            GUILayout.Label(mode + "  •  " + state, headerStyle);

            if (manager.Mode == LanManager.LanMode.Host)
            {
                if (manager.IsLevelReady && GUILayout.Button("Настройки событий   •   Вероятности", GUILayout.Height(28f)))
                {
                    missionMenu = editChances = true;
                    gameEventsTab = false;
                }
                if (!string.IsNullOrEmpty(localAddresses))
                {
                    GUILayout.Label("Ваш IP: " + localAddresses + "  порт " + manager.Port, smallStyle);
                }
            }
            else
            {
                GUILayout.Label("Хост: " + manager.JoinAddress + ":" + manager.Port, smallStyle);
            }

            GUILayout.Space(6f);
            GUILayout.Label("Игроки", headerStyle);

            List<LanPlayer> players = manager.GetPlayersSorted();
            for (int i = 0; i < players.Count; i++)
            {
                LanPlayer player = players[i];
                string ping = player.PingMs >= 0 ? (player.PingMs + " мс") : "—";
                string tags = player.IsHost ? " [хост]" : "";
                if (player.Away) tags += " [нет связи]";
                else if (!player.Ready) tags += " [загрузка]";
                else if (manager.Mode == LanManager.LanMode.Host && !player.IsHost &&
                    Time.realtimeSinceStartup - player.LastPacketAt > 3f) tags += " [задержка]";
                if (!player.AccessOpen) tags += " [доступ закрыт]";
                if (player.Id == manager.LocalPlayerId) tags += " [вы]";

                var original = labelStyle.normal.textColor;
                labelStyle.normal.textColor = PlayerColors.For(player.Id);
                GUILayout.Label(player.Name + tags + "    " + ping, labelStyle);
                labelStyle.normal.textColor = original;
            }

            GUILayout.Space(8f);
            string accessLabel = manager.LocalAccessOpen
                ? "Доступ к поезду: Открыт (Open Train)"
                : "Доступ к поезду: Закрыт (Close Train)";
            if (GUILayout.Button(accessLabel, GUILayout.Height(28f)))
            {
                pendingAction = ActionToggleAccess;
            }
            GUILayout.Space(4f);
            if (GUILayout.Button(manager.Reconnecting ? "Отменить переподключение" : "Отключиться", GUILayout.Height(30f)))
            {
                pendingAction = ActionStop;
            }
        }

        private void DrawChat(LanManager manager)
        {
            GUILayout.Label("Чат", headerStyle);

            chatScroll = GUILayout.BeginScrollView(chatScroll, GUI.skin.box,
                GUILayout.Height(manager.Players.Count > 5 ? 116f : 170f));
            for (int i = 0; i < manager.Chat.Count; i++)
            {
                LanChatLine line = manager.Chat[i];
                GUILayout.Label(FormatLine(line), chatStyle);
            }
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && manager.IsConnected && !manager.Reconnecting;
            GUI.SetNextControlName("lan_chat");
            bool enter = GUI.enabled && Event.current.type == EventType.KeyDown &&
                (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter) &&
                GUI.GetNameOfFocusedControl() == "lan_chat";
            if (enter) Event.current.Use();
            chatField = GUILayout.TextField(chatField, 200, GUILayout.Height(26f));

            if (GUILayout.Button("Отправить", GUILayout.Width(110f), GUILayout.Height(26f)) || enter)
            {
                if (!string.IsNullOrEmpty(chatField))
                {
                    pendingChat = chatField;
                    pendingAction = ActionChat;
                    chatField = "";
                    GUI.FocusControl(null);
                }
            }
            GUI.enabled = enabled;
            GUILayout.EndHorizontal();
        }

        private void EnsureStyles()
        {
            if (panelStyle != null) return;

            panelTexture = MakeTexture(new Color(0.06f, 0.08f, 0.11f, 0.94f));
            lineTexture = MakeTexture(new Color(0.35f, 0.55f, 0.85f, 0.35f));

            panelStyle = new GUIStyle(GUI.skin.box);
            panelStyle.normal.background = panelTexture;

            titleStyle = new GUIStyle(GUI.skin.label);
            titleStyle.fontSize = 22;
            titleStyle.fontStyle = FontStyle.Bold;
            titleStyle.normal.textColor = new Color(0.92f, 0.95f, 1f);

            headerStyle = new GUIStyle(GUI.skin.label);
            headerStyle.fontSize = 16;
            headerStyle.fontStyle = FontStyle.Bold;
            headerStyle.normal.textColor = new Color(0.72f, 0.86f, 1f);

            labelStyle = new GUIStyle(GUI.skin.label);
            labelStyle.fontSize = 14;
            labelStyle.normal.textColor = new Color(0.92f, 0.94f, 0.98f);

            smallStyle = new GUIStyle(GUI.skin.label);
            smallStyle.fontSize = 12;
            smallStyle.wordWrap = true;
            smallStyle.normal.textColor = new Color(0.70f, 0.74f, 0.80f);

            statusStyle = new GUIStyle(GUI.skin.label);
            statusStyle.fontSize = 13;
            statusStyle.wordWrap = true;
            statusStyle.normal.textColor = new Color(1f, 0.85f, 0.45f);

            hudStyle = new GUIStyle(headerStyle) { alignment = TextAnchor.MiddleCenter, richText = false };
            signalStyle = new GUIStyle(hudStyle) { padding = new RectOffset(), wordWrap = false };
            inputStyle = new GUIStyle(GUI.skin.textField) { fontSize = 17, alignment = TextAnchor.MiddleLeft };
            labelStyle.richText = statusStyle.richText = false;
            chatStyle = new GUIStyle(GUI.skin.label) { richText = true };
            chatStyle.fontSize = 13;
            chatStyle.wordWrap = true;
            chatStyle.normal.textColor = new Color(0.88f, 0.91f, 0.96f);
        }

        private static Texture2D MakeTexture(Color color)
        {
            Texture2D texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.SetPixel(0, 0, color);
            texture.SetPixel(1, 0, color);
            texture.SetPixel(0, 1, color);
            texture.SetPixel(1, 1, color);
            texture.Apply();
            return texture;
        }

        private static string BuildLocalAddressList()
        {
            try
            {
                List<string> addresses = new List<string>();
                IPHostEntry entry = Dns.GetHostEntry(Dns.GetHostName());
                for (int i = 0; i < entry.AddressList.Length; i++)
                {
                    IPAddress address = entry.AddressList[i];
                    if (address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(address)) continue;
                    addresses.Add(address.ToString());
                }
                return string.Join(", ", addresses.ToArray());
            }
            catch
            {
                return "";
            }
        }
    }
}
