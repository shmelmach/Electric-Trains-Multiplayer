using System.Collections.Generic;
using ElectricTrainsLan.Net;
using UnityEngine;
using UnityEngine.UI;

namespace ElectricTrainsLan
{
    public sealed partial class MultiplayerMenu
    {
        private sealed class RoomRow
        {
            internal Room Room;
            internal Button Select, Delete;
            internal Text Name, Endpoint, Detail;
        }

        private readonly LanDiscovery search = new LanDiscovery();
        private readonly RoomRow[] rows = new RoomRow[5];
        private RectTransform browser;
        private Button serversButton, historyButton, previous, next, liveTab, recentTab;
        private Text serverCount, empty, pageNumber;
        private bool history;
        private int page;
        private float refreshAt;

        private void OnDisable()
        {
            search.Dispose();
            CloseBrowser();
        }

        private void BuildBrowser()
        {
            serversButton = ActionButton("Серверы", 12, 762, 204, 49, 26, () => ShowBrowser(false));
            serverCount = serversButton.GetComponentInChildren<Text>();
            historyButton = ActionButton("История", 224, 762, 204, 49, 26, () => ShowBrowser(true));

            // Cover only the map. The native train selector and join controls stay accessible.
            browser = Tile("LAN_Rooms", -1368, 204, 712, 670, FieldGreen);
            liveTab = ActionButton("СЕРВЕРЫ LAN", 2, 2, 354, 72, 31, () => ShowBrowser(false), parent: browser);
            recentTab = ActionButton("ИСТОРИЯ", 358, 2, 352, 72, 31, () => ShowBrowser(true), parent: browser);
            empty = Label(browser, "", 42, 94, 628, 460, 32, Ink, false, true);

            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i] = new RoomRow();
                int y = 86 + i * 99;
                row.Select = ActionButton("", 12, y, 688, 92, 24, () => Pick(row.Room), parent: browser);
                var rect = (RectTransform)row.Select.transform;
                row.Name = Label(rect, "", 18, 3, 399, 46, 31, Gold, true);
                row.Endpoint = Label(rect, "", 18, 47, 399, 40, 26, Ink);
                row.Detail = Label(rect, "", 425, 5, 194, 82, 26, Ink, false, true);
                row.Delete = ActionButton("×", 642, y, 58, 92, 38, () =>
                {
                    ConnectionHistory.Forget(row.Room);
                    RefreshRows();
                }, parent: browser);
            }

            previous = ActionButton("‹", 12, 590, 74, 66, 42, () => { page--; RefreshRows(); }, parent: browser);
            pageNumber = Label(browser, "", 86, 590, 150, 66, 29, Ink, true, true);
            next = ActionButton("›", 236, 590, 74, 66, 42, () => { page++; RefreshRows(); }, parent: browser);
            ActionButton("К карте", 390, 590, 310, 66, 34, CloseBrowser, true, browser);
            CloseBrowser();
        }

        private void Pick(Room room)
        {
            if (room == null || LanManager.Instance.IsConnected) return;
            address.text = room.Address;
            port.text = room.Port.ToString();
            error = null;
            CloseBrowser();
        }

        private void CloseBrowser()
        {
            if (browser != null) browser.gameObject.SetActive(false);
        }

        private void ShowBrowser(bool recent)
        {
            history = recent;
            page = 0;
            browser.gameObject.SetActive(true);
            foreach (var tab in new[] { liveTab, recentTab })
            {
                bool active = (tab == recentTab) == history;
                tab.image.color = active ? Gold : ControlGreen;
                var text = tab.GetComponentInChildren<Text>();
                text.color = active ? Green : Gold;
                text.fontStyle = FontStyle.Bold;
            }
            RefreshRows();
        }

        private void UpdateBrowser(bool idle)
        {
            serversButton.interactable = historyButton.interactable = idle;
            if (!idle)
            {
                if (browser.gameObject.activeSelf) CloseBrowser();
                if (search.Available) search.Dispose();
                return;
            }
            float now = Time.realtimeSinceStartup;
            if (now < refreshAt) return;
            refreshAt = now + 0.25f;
            search.Search(now);
            serverCount.text = search.Rooms.Count == 0 ? "Серверы" : "Серверы (" + search.Rooms.Count + ")";
            if (browser.gameObject.activeSelf && !history) RefreshRows();
        }

        private void RefreshRows()
        {
            IReadOnlyList<Room> rooms = history ? ConnectionHistory.Rooms : search.Rooms;
            int pages = Mathf.Max(1, (rooms.Count + rows.Length - 1) / rows.Length);
            page = Mathf.Clamp(page, 0, pages - 1);
            previous.interactable = page > 0;
            next.interactable = page + 1 < pages;
            pageNumber.text = (page + 1) + " / " + pages;
            empty.text = rooms.Count != 0 ? "" : history
                ? "История пуста\n\nЗдесь появятся серверы, к которым вы подключались."
                : (search.Available ? "Идёт поиск в локальной сети…" : "Поиск недоступен") +
                    "\n\nЕсли сервер не появился, введите IP и порт хоста вручную.";
            for (int i = 0; i < rows.Length; i++)
            {
                int index = page * rows.Length + i;
                var row = rows[i];
                row.Room = index < rooms.Count ? rooms[index] : null;
                var room = row.Room;
                row.Select.gameObject.SetActive(room != null);
                row.Delete.gameObject.SetActive(room != null && history);
                if (room == null) continue;
                bool full = !history && room.Count >= room.Capacity;
                row.Select.interactable = !full;
                ((RectTransform)row.Select.transform).sizeDelta = new Vector2(history ? 622 : 688, 92);
                row.Detail.rectTransform.anchoredPosition = new Vector2(history ? 425 : 458, -5);
                row.Name.text = room.Host;
                row.Endpoint.text = room.Endpoint;
                row.Detail.text = history ? room.Visited.ToLocalTime().ToString("dd.MM.yyyy\nHH:mm") :
                    (full ? "Мест нет" : "Игроки") + "\n" + room.Count + " / " + room.Capacity;
            }
        }
    }
}
