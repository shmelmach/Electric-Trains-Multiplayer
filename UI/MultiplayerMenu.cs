using System.Collections.Generic;
using ElectricTrainsLan.Net;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace ElectricTrainsLan
{
    [HarmonyPatch]
    internal static class MultiplayerMenuHooks
    {
        [HarmonyPostfix, HarmonyPatch(typeof(Panel_Menu), "Start")]
        private static void Install(Panel_Menu __instance)
        {
            var canvas = __instance.GetComponentInParent<MenuPlayerPrefs>();
            if (canvas == null || canvas.GetComponent<MultiplayerMenu>() != null) return;
            var panel = canvas.transform.Find("Panel_FreePlay_Menu") as RectTransform;
            var original = GameObject.Find("Button_FreePlay")?.GetComponent<Button>();
            var start = panel?.Find("Button_Start_FreePlay")?.GetComponent<Button>();
            if (original == null || start == null) return;
            canvas.gameObject.AddComponent<MultiplayerMenu>().Install(original, start, panel);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Main_menu), "onClick")]
        private static bool StartGame(Main_menu __instance)
        {
            if (__instance.name != "Button_Start_FreePlay") return true;
            var menu = __instance.GetComponentInParent<MultiplayerMenu>();
            return menu == null || menu.StartHost();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(LoadPanel), "Load")]
        private static bool LoadGame(LoadPanel __instance)
        {
            var menu = __instance.GetComponentInParent<MultiplayerMenu>();
            return menu == null || menu.StartHost();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Panel_Menu), "OnEnable")]
        private static void ReturnToMenu(Panel_Menu __instance)
        {
            __instance.GetComponentInParent<MultiplayerMenu>()?.Leave();
        }
    }

    // One instance per menu canvas. Use the actual free-play controls and their
    // normal validation, unlock checks, save selection and scene loading.
    public sealed class MultiplayerMenu : MonoBehaviour
    {
        private RectTransform freePlay, sidebar;
        private Texture2D panelGradient;
        private Button freeButton, startButton, fewer, more, access;
        private bool accessOpen = true;
        private Text accessText, startLabel, localIp;
        private string originalStart;
        private int originalStartSize, originalMin, originalMax;
        private bool originalBestFit;
        private string[] addresses;
        private int addressIndex;
        private InputField nickname, port, address;
        private Text capacity, feedback, joinText;
        private Font font;
        private Vector3 normalScale;
        private Vector2 normalPosition;
        private int maxPlayers;
        private bool open;
        private string error;
        private float openedAt;
        private Canvas canvas;
        private const float NetworkWidth = 325f, NetworkHeight = 537f;
        private readonly List<(RectTransform rect, Rect box, Text text, int size)> layoutItems =
            new List<(RectTransform, Rect, Text, int)>();
        private Vector2 lastSize;
        private float lastDensity;
        private static readonly Color Ink = new Color32(248, 255, 242, 255);
        private static readonly Color Gold = new Color32(255, 239, 51, 255);
        private static readonly Color Green = new Color32(0, 70, 32, 255);
        private static readonly Color FieldGreen = new Color32(0, 40, 20, 255);
        private static readonly Color ControlGreen = new Color32(17, 114, 28, 255);

        internal void Install(Button original, Button start, RectTransform panel)
        {
            freeButton = original;
            startButton = start;
            freePlay = panel;
            var source = original.GetComponentInChildren<Text>(true);
            font = source != null ? source.font : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var copy = Instantiate(original, original.transform.parent, false);
            copy.name = "Button_Multiplayer";
            copy.onClick = new Button.ButtonClickedEvent();
            copy.onClick.AddListener(Open);
            foreach (var script in copy.GetComponentsInChildren<Main_menu>(true)) Destroy(script);
            foreach (var locale in copy.GetComponentsInChildren<LocalizeText>(true)) Destroy(locale);
            var labels = copy.GetComponentsInChildren<Text>(true);
            if (labels.Length == 0)
            {
                var rect = (RectTransform)copy.transform;
                Label(rect, "Мультиплеер", 0, 0, rect.rect.width, rect.rect.height, 22, Ink, true, true);
            }
            foreach (var text in labels)
            {
                text.text = "Мультиплеер";
                text.resizeTextForBestFit = true;
                text.resizeTextMinSize = 10;
                text.resizeTextMaxSize = Mathf.Max(18, text.fontSize);
                text.horizontalOverflow = HorizontalWrapMode.Wrap;
            }
            copy.transform.SetSiblingIndex(original.transform.GetSiblingIndex() + 1);
            FitMenuButtons((RectTransform)original.transform, (RectTransform)copy.transform);
        }

        private static void FitMenuButtons(RectTransform original, RectTransform extra)
        {
            var layout = original.parent.GetComponent<LayoutGroup>();
            if (layout != null && layout.isActiveAndEnabled) return;
            // Keep the existing column's outer bounds, including on narrow screens.
            var column = new List<RectTransform> { original };
            foreach (Transform child in original.parent)
            {
                if (!(child is RectTransform item)) continue;
                if (!item.gameObject.activeSelf || (item.name != "Button_Missions" &&
                    item.name != "Button_Settings" && item.name != "Button_Exit")) continue;
                if (Mathf.Abs(item.localPosition.x - original.localPosition.x) < original.rect.width * 0.2f &&
                    Mathf.Abs(item.rect.height - original.rect.height) < original.rect.height * 0.4f)
                    column.Add(item);
            }
            column.Sort((a, b) => b.localPosition.y.CompareTo(a.localPosition.y));
            var top = column[0];
            var bottom = column[column.Count - 1];
            float y = top.localPosition.y + top.rect.yMax * top.localScale.y;
            float span = y - bottom.localPosition.y - bottom.rect.yMin * bottom.localScale.y;
            column.Insert(column.IndexOf(original) + 1, extra);
            float step = span / column.Count;
            foreach (var item in column)
            {
                float factor = Mathf.Min(1f, 0.92f * step / (item.rect.height * item.localScale.y));
                item.localScale *= factor;
                Vector3 pos = item.localPosition;
                pos.y = y - step / 2f - item.rect.center.y * item.localScale.y;
                item.localPosition = pos;
                y -= step;
            }
        }

        private void Open()
        {
            if (open || LanManager.Instance == null) return;
            freeButton.onClick.Invoke();
            if (!freePlay.gameObject.activeInHierarchy) return;
            normalScale = freePlay.localScale;
            normalPosition = freePlay.anchoredPosition;
            startLabel = startButton.GetComponentInChildren<Text>(true);
            if (startLabel != null)
            {
                originalStart = startLabel.text;
                originalStartSize = startLabel.fontSize;
                originalBestFit = startLabel.resizeTextForBestFit;
                originalMin = startLabel.resizeTextMinSize;
                originalMax = startLabel.resizeTextMaxSize;
                startLabel.resizeTextForBestFit = true;
                startLabel.resizeTextMinSize = 10;
                startLabel.resizeTextMaxSize = originalStartSize;
                startLabel.text = "Создать игру";
            }
            if (sidebar == null) BuildSidebar();
            lastSize = Vector2.zero;
            openedAt = Time.realtimeSinceStartup;
            error = null;
            open = true;
            sidebar.gameObject.SetActive(true);
            RefreshLayout();
        }

        internal void Leave()
        {
            if (!open) return;
            open = false;
            freePlay.localScale = normalScale;
            freePlay.anchoredPosition = normalPosition;
            if (startLabel != null)
            {
                startLabel.text = originalStart;
                startLabel.resizeTextForBestFit = originalBestFit;
                startLabel.resizeTextMinSize = originalMin;
                startLabel.resizeTextMaxSize = originalMax;
            }
            sidebar.gameObject.SetActive(false);
            if (LanManager.Instance != null && LanManager.Instance.IsConnected)
                LanManager.Instance.StopSession("Сессия закрыта");
        }

        private void RefreshLayout()
        {
            var parent = (RectTransform)transform;
            float width = parent.rect.width, height = parent.rect.height;
            if (width <= 0f || height <= 0f) return;
            float density = Mathf.Max(0.01f, canvas.scaleFactor);
            if (lastSize == parent.rect.size && lastDensity == density) return;
            lastSize = parent.rect.size;
            lastDensity = density;
            float Snap(float v) => Mathf.Round(v * density) / density;
            float reserved = Snap(Mathf.Clamp(height * NetworkWidth / (height * NetworkWidth + NetworkHeight * width),
                0.235f, 0.32f) * width);
            float factor = 1f - reserved / width;
            freePlay.localScale = normalScale * factor;
            Vector2 pivotPosition = (Vector2)freePlay.localPosition - freePlay.anchoredPosition + normalPosition;
            Vector2 left = new Vector2(parent.rect.xMin, parent.rect.center.y);
            freePlay.anchoredPosition = normalPosition + (left - pivotPosition) * (1f - factor);

            // Match the native panel's top and bottom. Lay out in canvas units so
            // InputField and its caret use the same physical pixels as the glyphs.
            float panelHeight = Snap(height * factor);
            sidebar.sizeDelta = new Vector2(reserved, panelHeight);
            sidebar.anchoredPosition = new Vector2(0, -Snap((height - panelHeight) / 2f));
            float sx = reserved / NetworkWidth, sy = panelHeight / NetworkHeight;
            foreach (var item in layoutItems)
            {
                Rect r = item.box;
                float x = Snap(r.x * sx), y = Snap(r.y * sy);
                item.rect.anchoredPosition = new Vector2(x, -y);
                item.rect.sizeDelta = new Vector2(Snap(r.xMax * sx) - x, Snap(r.yMax * sy) - y);
                if (item.text != null)
                    item.text.fontSize = Mathf.Max(1, Mathf.RoundToInt(item.size * Mathf.Min(sx, sy)));
            }
        }

        private bool Configure(bool connecting)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(nickname.text)) error = "Введите имя игрока.";
            else if (!int.TryParse(port.text, out int value) || value < 1 || value > 65535)
                error = "Укажите порт от 1 до 65535.";
            else if (connecting && string.IsNullOrWhiteSpace(address.text))
                error = "Введите IP-адрес хоста.";
            else
            {
                var lan = LanManager.Instance;
                lan.PlayerName = Protocol.SafeName(nickname.text.Trim());
                nickname.text = lan.PlayerName;
                lan.JoinAddress = address.text.Trim();
                lan.Port = value;
                lan.MaxPlayers = maxPlayers;
                return true;
            }
            return false;
        }

        internal bool StartHost()
        {
            if (!open) return true;
            var lan = LanManager.Instance;
            if (lan.Mode == LanManager.LanMode.Host) return true;
            if (lan.IsConnected || !Configure(false)) return false;
            if (lan.StartHost(accessOpen)) return true;
            error = lan.StatusText;
            return false;
        }

        private void Connect()
        {
            var lan = LanManager.Instance;
            if (lan.IsConnected)
            {
                lan.StopSession("Подключение отменено");
                return;
            }
            if (!Configure(true)) return;
            var menu = freePlay.GetComponent<FreePlay_Menu>();
            if (menu == null || menu.trains?.train == null || menu.train < 0 ||
                menu.train >= menu.trains.train.Length || !startButton.interactable)
            {
                error = "Выберите доступный поезд и окраску.";
                return;
            }
            if (!lan.StartClient(accessOpen, menu.trains.train[menu.train].name, menu.train_color_number))
                error = lan.StatusText;
        }

        private void LateUpdate()
        {
            if (!open) return;
            if (!freePlay.gameObject.activeSelf) { Leave(); return; }
            RefreshLayout();
            var lan = LanManager.Instance;
            bool idle = !lan.IsConnected;
            nickname.interactable = port.interactable = address.interactable = idle;
            fewer.interactable = idle && maxPlayers > 2;
            more.interactable = idle && maxPlayers < 8;
            if (startLabel != null && startLabel.text != "Создать игру") startLabel.text = "Создать игру";
            access.interactable = idle;
            accessText.text = accessOpen ? "Доступ к поезду открыт" : "Доступ к поезду закрыт";
            capacity.text = maxPlayers.ToString();
            joinText.text = idle ? "Подключиться" : "Отключиться";
            bool recent = lan.StatusTime > openedAt && Time.realtimeSinceStartup - lan.StatusTime < 12f;
            string message = error ?? (!idle || recent ? lan.StatusText : "");
            feedback.color = string.IsNullOrEmpty(message) ? Ink : Gold;
            feedback.text = string.IsNullOrEmpty(message) ? "Для входа укажите IP хоста" :
                (message.Length > 62 ? message.Substring(0, 61) + "…" : message);
        }

        private static RectTransform Box(Transform owner, string name, float x, float y, float w, float h)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(owner, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(w, h);
            return rect;
        }

        private RectTransform Tile(string name, float x, float y, float w, float h, Color color)
        {
            var rect = Box(sidebar, name, x, y, w, h);
            layoutItems.Add((rect, new Rect(x, y, w, h), null, 0));
            rect.gameObject.AddComponent<Image>().color = color;
            return rect;
        }

        private Text Label(RectTransform owner, string value, float x, float y, float w, float h,
            int size, Color color, bool bold = false, bool centre = false)
        {
            var rect = Box(owner, "Label", x, y, w, h);
            var label = rect.gameObject.AddComponent<Text>();
            if (sidebar != null) layoutItems.Add((rect, new Rect(x, y, w, h), label, size));
            label.font = font;
            label.fontSize = size;
            label.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            label.alignment = centre ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
            label.color = color;
            label.supportRichText = false;
            label.raycastTarget = false;
            label.text = value;
            return label;
        }

        private Button ActionButton(string caption, float x, float y, float w, float h, int size,
            UnityEngine.Events.UnityAction click, bool primary = false)
        {
            var rect = Tile(caption, x, y, w, h, primary ? Gold : ControlGreen);
            var image = rect.GetComponent<Image>();
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(click);
            var label = Label(rect, caption, 0, 0, w, h, size, primary ? Green : Gold, false, true);
            if (primary)
            {
                var source = startButton.targetGraphic as Image;
                if (source != null && source.sprite != null)
                {
                    image.sprite = source.sprite;
                    image.type = source.type;
                    image.color = source.color;
                    button.colors = startButton.colors;
                }
                if (startLabel != null)
                {
                    label.font = startLabel.font;
                    label.color = startLabel.color;
                }
            }
            return button;
        }

        private InputField Field(string title, string initial, float x, float y, float w, int limit)
        {
            var rect = Tile(title, x, y, w, 41, FieldGreen);
            Tile(title + "_Line", x, y + 40, w, 1, Gold).GetComponent<Image>().raycastTarget = false;
            var text = Label(rect, "", 9, 0, w - 18, 40, 21, Ink);
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            var field = rect.gameObject.AddComponent<InputField>();
            field.targetGraphic = rect.GetComponent<Image>();
            field.textComponent = text;
            field.characterLimit = limit;
            field.lineType = InputField.LineType.SingleLine;
            field.text = initial;
            field.onValueChanged.AddListener(_ => error = null);
            return field;
        }

        private void StepIp(int direction)
        {
            addressIndex = (addressIndex + addresses.Length + direction) % addresses.Length;
            localIp.text = addresses[addressIndex];
        }

        private void OnDestroy()
        {
            if (panelGradient != null) Destroy(panelGradient);
        }

        private void BuildSidebar()
        {
            var lan = LanManager.Instance;
            maxPlayers = lan.MaxPlayers;
            canvas = GetComponentInParent<Canvas>().rootCanvas;
            var description = freePlay.Find("Text_Description_FreePlay")?.GetComponent<Text>();
            var heading = freePlay.Find("Text_Name_FreePlay")?.GetComponent<Text>();
            if (description != null && description.font != null) font = description.font;
            sidebar = Box(transform, "Panel_Multiplayer", 0, 0, NetworkWidth, NetworkHeight);
            sidebar.SetSiblingIndex(freePlay.GetSiblingIndex() + 1);
            sidebar.anchorMin = sidebar.anchorMax = sidebar.pivot = Vector2.one;
            const int width = 129;
            panelGradient = new Texture2D(width, 1, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            var colors = new Color32[width];
            for (int x = 0; x < width; x++)
            {
                float distance = Mathf.Abs(2f * x / (width - 1) - 1f);
                colors[x] = Color32.Lerp(new Color32(4, 88, 34, 255), new Color32(0, 39, 15, 255),
                    Mathf.SmoothStep(0f, 1f, distance));
            }
            panelGradient.SetPixels32(colors);
            panelGradient.Apply(false, true);
            sidebar.gameObject.AddComponent<RawImage>().texture = panelGradient;
            Tile("Header", 0, 0, 325, 89, new Color32(4, 17, 4, 166));
            Tile("Divider", 0, 0, 2, 537, new Color32(1, 28, 12, 255));
            var title = Label(sidebar, "Мультиплеер", 6, 0, 313, 89, 36, Gold, true, true);
            if (heading != null)
            {
                title.font = heading.font;
                title.fontStyle = heading.fontStyle;
                title.color = heading.color;
            }

            Tile("Player", 12, 102, 194, 45, new Color32(255, 202, 36, 255));
            Tile("Port", 208, 102, 105, 45, new Color32(255, 202, 36, 255));
            Label(sidebar, "ИМЯ ИГРОКА", 12, 102, 194, 45, 19, Green, true, true);
            Label(sidebar, "ПОРТ", 208, 102, 105, 45, 19, Green, true, true);
            nickname = Field("Nickname", lan.PlayerName, 12, 148, 194, 24);
            port = Field("PortNumber", lan.Port.ToString(), 208, 148, 105, 5);
            port.characterValidation = InputField.CharacterValidation.Integer;

            Label(sidebar, "Лимит игроков", 14, 197, 161, 41, 19, Ink);
            fewer = ActionButton("−", 175, 197, 42, 41, 26, () => maxPlayers = Mathf.Max(2, maxPlayers - 1));
            capacity = Label(sidebar, "", 217, 197, 54, 41, 23, Gold, true, true);
            more = ActionButton("+", 271, 197, 42, 41, 26, () => maxPlayers = Mathf.Min(8, maxPlayers + 1));
            access = ActionButton("Доступ к поезду", 12, 245, 301, 44, 19, () => accessOpen = !accessOpen);
            accessText = access.GetComponentInChildren<Text>();

            Tile("HostAddress", 12, 302, 301, 45, Gold);
            Label(sidebar, "ВАШ IP", 17, 302, 80, 45, 17, Green, true, true);
            addresses = (LanUI.Instance?.LocalAddresses ?? "").Split(new[] { ", " },
                System.StringSplitOptions.RemoveEmptyEntries);
            localIp = Label(sidebar, addresses.Length > 0 ? addresses[0] : "—", 99, 302, 171, 45, 19, Green, true, true);
            if (addresses.Length > 1)
                ActionButton("›", 271, 302, 42, 45, 30, () => StepIp(1));

            Label(sidebar, "IP хоста", 14, 355, 93, 41, 19, Ink);
            address = Field("Host", lan.JoinAddress, 105, 355, 208, 64);
            feedback = Label(sidebar, "", 12, 397, 301, 51, 16, Ink, false, true);
            var join = ActionButton("Подключиться", 12, 450, 301, 70, 30, Connect, true);
            joinText = join.GetComponentInChildren<Text>();
        }
    }
}

