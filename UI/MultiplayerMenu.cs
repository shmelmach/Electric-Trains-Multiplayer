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
    public sealed partial class MultiplayerMenu : MonoBehaviour
    {
        private RectTransform freePlay, sidebar;
        private readonly List<System.Action> restoreLayout = new List<System.Action>();
        private Button freeButton, startButton, fewer, more, access, eventsButton;
        private bool accessOpen = true;
        private Text accessText, eventsText, startLabel, localIp;
        private string originalStart;
        private string[] addresses;
        private int addressIndex;
        private InputField nickname, port, address;
        private Text capacity, feedback, joinText;
        private Font font;
        private int maxPlayers;
        private bool open, opening;
        private string error;
        private float openedAt;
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
            if (open || opening || LanManager.Instance == null) return;
            opening = true;
            freeButton.onClick.Invoke();
            StartCoroutine(FinishOpening());
        }

        private System.Collections.IEnumerator FinishOpening()
        {
            // The native panel may activate asynchronously. Let Start initialize
            // the train selection and labels before applying the LAN layout.
            float timeout = Time.realtimeSinceStartup + 4f;
            do { yield return null; }
            while (opening && !freePlay.gameObject.activeInHierarchy && Time.realtimeSinceStartup < timeout);
            if (!opening) yield break;
            opening = false;
            if (!freePlay.gameObject.activeInHierarchy || LanManager.Instance == null) yield break;
            var menu = freePlay.GetComponent<FreePlay_Menu>();
            if (menu?.trains?.train != null)
            {
                foreach (var model in menu.trains.train)
                {
                    int original = model.missioncomplete;
                    restoreLayout.Add(() => model.missioncomplete = original);
                    model.missioncomplete = 0;
                }
                menu.check_lock();
            }
            startLabel = startButton.GetComponentInChildren<Text>(true);
            if (startLabel != null)
            {
                originalStart = startLabel.text;
                startLabel.text = "Создать игру";
            }
            if (sidebar == null) BuildSidebar();
            FitFreePlay();
            openedAt = Time.realtimeSinceStartup;
            error = null;
            open = true;
            sidebar.gameObject.SetActive(true);
        }

        internal void Leave()
        {
            opening = false;
            if (!open) return;
            open = false;
            CloseBrowser();
            search.Dispose();
            if (startLabel != null) startLabel.text = originalStart;
            for (int i = restoreLayout.Count - 1; i >= 0; i--) restoreLayout[i]();
            restoreLayout.Clear();
            freePlay.GetComponent<FreePlay_Menu>()?.check_lock();
            sidebar.gameObject.SetActive(false);
            if (LanManager.Instance != null && LanManager.Instance.IsConnected)
                LanManager.Instance.StopSession("Сессия закрыта");
        }

        // Panel_FreePlay_Menu is the native 1920 x 1080 reference rectangle.
        // Its image already contains the header, map border and both gold bands.
        // Keep it intact. All coordinates below share its Canvas scaling and pivot.
        private RectTransform Place(string name, float x, float width = 0f, float scale = 1f)
        {
            var rect = freePlay.Find(name) as RectTransform;
            if (rect == null) return null;
            var oldPosition = rect.anchoredPosition;
            var oldSize = rect.sizeDelta;
            var oldScale = rect.localScale;
            var image = rect.GetComponent<Image>();
            bool preserve = image != null && image.preserveAspect;
            if (width > 0 && preserve) image.preserveAspect = false;
            restoreLayout.Add(() =>
            {
                if (rect == null) return;
                rect.sizeDelta = oldSize;
                rect.anchoredPosition = oldPosition;
                rect.localScale = oldScale;
                if (image != null) image.preserveAspect = preserve;
            });
            if (width > 0) rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            rect.localScale = oldScale * scale;
            var pos = rect.localPosition;
            pos.x = freePlay.rect.xMin + x;
            rect.localPosition = pos;
            return rect;
        }

        private void FitLabel(Text text, int maxSize)
        {
            if (text == null) return;
            bool fit = text.resizeTextForBestFit;
            int min = text.resizeTextMinSize, max = text.resizeTextMaxSize;
            restoreLayout.Add(() =>
            {
                if (text == null) return;
                text.resizeTextForBestFit = fit;
                text.resizeTextMinSize = min;
                text.resizeTextMaxSize = max;
            });
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = 12;
            text.resizeTextMaxSize = maxSize;
        }

        private void FitFreePlay()
        {
            var title = Place("Text_Name_FreePlay", 722, 1110);
            if (title != null)
            {
                title.anchoredPosition += Vector2.down * 13f;
                FitLabel(title.GetComponent<Text>(), 113);
            }
            Place("Button_Next_FreePlay", 1328);
            Place("Text_Task", 1096, 472);
            Place("Text_Train", 1096, 472);
            Place("Button_Next_Task", 1364);
            Place("Button_Next_Train", 1364);
            FitLabel(Place("Text_Description_FreePlay", 1096, 614)?.GetComponent<Text>(), 36);
            Place("Image_Train_FreePlay", 1096, scale: 0.61f);
            Place("Image_Train_FreePlay_Lock", 1096);
            Place("Image_ASSET_LOAD", 1096);
            Place("Button_Buy_Train", 1096, 614);
            FitLabel(Place("Text_Unlock_by_Points", 1096, 614)?.GetComponent<Text>(), 28);

            int i = 0;
            foreach (string part in new[] { "Speed", "Power", "Brake" })
            {
                float x = 825 + i++ * 100;
                FitLabel(Place("Text_" + part, x + 4, 94)?.GetComponent<Text>(), 18);
                Place("Slider_" + part, x, 90);
            }
            FitLabel(Place("Text_Color", 1246, 330)?.GetComponent<Text>(), 18);
            var selection = freePlay.Find("Image_Button_Color_Select") as RectTransform;
            int picked = -1;
            // Keep the user's current colour when leaving for normal free play.
            restoreLayout.Add(() =>
            {
                if (picked >= 0 && selection != null)
                    selection.position = freePlay.Find("Button_Color_" + (picked + 1)).position;
            });
            int selected = 0;
            for (i = 0; i < 8; i++)
            {
                string name = "Button_Color_" + (i + 1);
                var button = freePlay.Find(name) as RectTransform;
                if (button != null && selection != null &&
                    Mathf.Abs(button.localPosition.x - selection.localPosition.x) < 1f) selected = i;
                Place(name, 1099 + i * 42, 37);
            }
            Place("Image_Button_Color_Select", 1099 + selected * 42, 37);
            restoreLayout.Add(() =>
            {
                if (selection != null) picked = Mathf.Clamp(Mathf.RoundToInt(
                    (selection.localPosition.x - freePlay.rect.xMin - 1099f) / 42f), 0, 7);
            });

            // Five actions on the same baseline with 12-unit gaps.
            FitLabel(Place("Button_Back_from_FreePlay", 198, 280)?.GetComponentInChildren<Text>(true), 54);
            FitLabel(Place("Button_Options_FreePlay", 509, 318)?.GetComponentInChildren<Text>(true), 54);
            FitLabel(Place("Button_Load_FreePlay", 832, 304)?.GetComponentInChildren<Text>(true), 54);
            Place("Button_Start_FreePlay", 1204, 416);
            FitLabel(startLabel, 54);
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
            var lan = LanManager.Instance;
            bool idle = !lan.IsConnected;
            UpdateBrowser(idle);
            nickname.interactable = port.interactable = address.interactable = idle;
            fewer.interactable = idle && maxPlayers > 2;
            more.interactable = idle && maxPlayers < 8;
            if (startLabel != null && startLabel.text != "Создать игру") startLabel.text = "Создать игру";
            access.interactable = eventsButton.interactable = idle;
            eventsText.text = lan.Jobs.ModeLabel;
            accessText.text = accessOpen ? "Доступ к поезду открыт" : "Доступ к поезду закрыт";
            capacity.text = maxPlayers.ToString();
            joinText.text = idle ? "Подключиться" : "Отключиться";
            bool recent = lan.StatusTime > openedAt && Time.realtimeSinceStartup - lan.StatusTime < 12f;
            string message = error ?? (!idle || recent ? lan.StatusText : "");
            feedback.color = string.IsNullOrEmpty(message) ? Ink : Gold;
            feedback.text = string.IsNullOrEmpty(message) ? "Выберите сервер или введите IP" :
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

        private RectTransform Tile(string name, float x, float y, float w, float h, Color color, Transform parent = null)
        {
            var rect = Box(parent ?? sidebar, name, x, y, w, h);
            rect.gameObject.AddComponent<Image>().color = color;
            return rect;
        }

        private Text Label(RectTransform owner, string value, float x, float y, float w, float h,
            int size, Color color, bool bold = false, bool centre = false)
        {
            var rect = Box(owner, "Label", x, y, w, h);
            var label = rect.gameObject.AddComponent<Text>();
            label.font = font;
            label.fontSize = size;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = Mathf.Max(12, size / 2);
            label.resizeTextMaxSize = size;
            label.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            label.alignment = centre ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
            label.color = color;
            label.supportRichText = false;
            label.raycastTarget = false;
            label.text = value;
            return label;
        }

        private Button ActionButton(string caption, float x, float y, float w, float h, int size,
            UnityEngine.Events.UnityAction click, bool primary = false, Transform parent = null)
        {
            var rect = Tile(caption, x, y, w, h, primary ? Gold : ControlGreen, parent);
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
            var rect = Tile(title, x, y, w, 49, FieldGreen);
            Tile(title + "_Line", x, y + 47, w, 2, Gold).GetComponent<Image>().raycastTarget = false;
            var text = Label(rect, "", 10, 0, w - 20, 46, 30, Ink);
            text.resizeTextForBestFit = false;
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

        private void BuildSidebar()
        {
            var lan = LanManager.Instance;
            maxPlayers = lan.MaxPlayers;
            var description = freePlay.Find("Text_Description_FreePlay")?.GetComponent<Text>();
            var heading = freePlay.Find("Text_Name_FreePlay")?.GetComponent<Text>();
            if (description != null && description.font != null) font = description.font;
            if (LanUI.Instance != null) LanUI.Instance.RosterFont = font;
            sidebar = Box(freePlay, "Panel_Multiplayer", 1424, 0, 440, 1080);
            var title = Label(sidebar, "Мультиплеер", 0, 0, 440, 184, 70, Gold, true, true);
            if (heading != null)
            {
                title.font = heading.font;
                title.fontStyle = heading.fontStyle;
                title.color = heading.color;
            }

            // Native arrow hit boxes extend beyond their icons. Keep clicks in
            // the LAN column off those buttons, leaving the difficulty row clear.
            Tile("PlayerInputArea", 0, 204, 440, 333, Color.clear);
            Tile("HostInputArea", 0, 607, 440, 267, Color.clear);
            Color rule = new Color32(0, 55, 22, 135);
            Tile("TaskDivider", 0, 204, 2, 333, rule);
            Tile("TrainDivider", 0, 607, 2, 267, rule);
            Tile("PortDivider", 286, 204, 2, 92, rule);
            Label(sidebar, "ИМЯ ИГРОКА", 8, 204, 270, 92, 33, Green, true, true);
            Label(sidebar, "ПОРТ", 290, 204, 150, 92, 33, Green, true, true);
            nickname = Field("Nickname", lan.PlayerName, 12, 305, 268, 24);
            port = Field("PortNumber", lan.Port.ToString(), 292, 305, 136, 5);
            port.characterValidation = InputField.CharacterValidation.Integer;

            Label(sidebar, "Лимит игроков", 16, 360, 238, 50, 29, Ink);
            fewer = ActionButton("−", 260, 360, 50, 50, 34, () => maxPlayers = Mathf.Max(2, maxPlayers - 1));
            capacity = Label(sidebar, "", 310, 360, 68, 50, 33, Gold, true, true);
            more = ActionButton("+", 378, 360, 50, 50, 34, () => maxPlayers = Mathf.Min(8, maxPlayers + 1));
            access = ActionButton("Доступ к поезду", 12, 416, 416, 51, 28, () => accessOpen = !accessOpen);
            accessText = access.GetComponentInChildren<Text>();
            eventsButton = ActionButton("Случайные события", 12, 473, 416, 51, 28, () =>
            {
                lan.Jobs.CycleMode();
            });
            eventsText = eventsButton.GetComponentInChildren<Text>();

            Label(sidebar, "ВАШ IP", 9, 607, 113, 92, 28, Green, true, true);
            addresses = (LanUI.Instance?.LocalAddresses ?? "").Split(new[] { ", " },
                System.StringSplitOptions.RemoveEmptyEntries);
            localIp = Label(sidebar, addresses.Length > 0 ? addresses[0] : "—", 124, 607,
                addresses.Length > 1 ? 249 : 308, 92, 31, Green, true, true);
            if (addresses.Length > 1) ActionButton("›", 378, 627, 50, 52, 40, () => StepIp(1));

            Label(sidebar, "IP хоста", 16, 706, 123, 49, 29, Ink);
            address = Field("Host", lan.JoinAddress, 143, 706, 285, 64);
            BuildBrowser();
            feedback = Label(sidebar, "", 12, 812, 416, 62, 24, Ink, false, true);
            var join = ActionButton("Подключиться", 0, 904, 438, 142, 54, Connect, true);
            joinText = join.GetComponentInChildren<Text>();
        }
    }
}
