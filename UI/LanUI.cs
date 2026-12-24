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
    public class LanUI : MonoBehaviour
    {
        public static LanUI Instance;

        public bool OverlayOpen;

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
        private bool suppressedInput;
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

            if (Input.GetKeyDown(KeyCode.F8))
            {
                ToggleOverlay();
            }

            if (OverlayOpen)
            {
                SuppressGameInput();
                FreeCursor();
                HandlePendingAction();
            }
            else
            {
                RestoreGameInput();
            }

            if (LanManager.Instance != null && LanManager.Instance.Chat.Count != lastChatCount)
            {
                lastChatCount = LanManager.Instance.Chat.Count;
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
            if (!OverlayOpen) return;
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
                suppressedInput = true;
            }
        }

        private void RestoreGameInput()
        {
            if (!suppressedInput) return;
            suppressedInput = false;
            controls ctrl = controls.CTRL;
            if (ctrl != null) ctrl.keyboard_input_enabled = true;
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

            if (!OverlayOpen || manager == null) return;

            EnsureStyles();

            float scale = Mathf.Clamp(
                Mathf.Min(Screen.width / 1500f, Screen.height / 950f), 0.7f, 1.5f);

            Matrix4x4 oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity,
                new Vector3(scale, scale, 1f));

            Rect panel = new Rect(24f, 24f, 560f, 700f);
            GUI.DrawTexture(panel, panelTexture, ScaleMode.StretchToFill);
            GUI.Label(new Rect(panel.x + 20f, panel.y + 14f, panel.width - 40f, 32f),
                "Electric Trains — LAN", titleStyle);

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
            GUILayout.Label("F8 — закрыть меню. Игра ставится на паузу по вводу.", smallStyle);

            GUILayout.EndArea();
            GUI.matrix = oldMatrix;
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
            GUILayout.Label("Режим: " + mode + (manager.IsLevelReady ? " • мир готов" : " • ожидание мира"),
                headerStyle);

            if (manager.Mode == LanManager.LanMode.Host)
            {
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
                if (!player.Ready) tags += " [загрузка]";
                if (!player.AccessOpen) tags += " [доступ закрыт]";
                if (player.Id == manager.LocalPlayerId) tags += " [вы]";

                GUILayout.Label(player.Name + tags + "    " + ping, labelStyle);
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
            if (GUILayout.Button("Отключиться", GUILayout.Height(30f)))
            {
                pendingAction = ActionStop;
            }
        }

        private void DrawChat(LanManager manager)
        {
            GUILayout.Label("Чат", headerStyle);

            chatScroll = GUILayout.BeginScrollView(chatScroll, GUI.skin.box,
                GUILayout.Height(170f));
            for (int i = 0; i < manager.Chat.Count; i++)
            {
                LanChatLine line = manager.Chat[i];
                GUILayout.Label(line.Sender + ": " + line.Text, chatStyle);
            }
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            GUI.SetNextControlName("lan_chat");
            chatField = GUILayout.TextField(chatField, 200, GUILayout.Height(26f));

            bool enter = Event.current.type == EventType.KeyDown &&
                (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter) &&
                GUI.GetNameOfFocusedControl() == "lan_chat";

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

            chatStyle = new GUIStyle(GUI.skin.label);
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
