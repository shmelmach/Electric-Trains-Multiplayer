using System;
using System.Collections.Generic;
using System.IO;
using ElectricTrainsLan.Game;
using ElectricTrainsLan.Net;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ElectricTrainsLan
{
    public class LanPlayer
    {
        public int Id;
        public string Name = "";
        public bool IsHost;
        public bool Ready;
        public bool HelloReceived;
        public bool SaveSent;
        public int PingMs = -1;
        public float LastStateAt;
    }

    public class LanChatLine
    {
        public string Sender;
        public string Text;
        public float Time;
    }

    /// <summary>
    /// Main-thread coordinator: owns the sockets, turns network events into game
    /// actions, captures/sends train snapshots and drives the ghost trains.
    /// </summary>
    public class LanManager : MonoBehaviour
    {
        public enum LanMode
        {
            None,
            Host,
            Client
        }

        private class PingWait
        {
            public int Sequence;
            public float SentAt;
        }

        public static LanManager Instance;
        public static Action<string> LogAction;

        public LanMode Mode = LanMode.None;
        public int LocalPlayerId = -1;

        public string PlayerName = "Player";
        public string JoinAddress = "127.0.0.1";
        public int Port = 27055;
        public int MaxPlayers = 4;
        public int SnapshotRate = 20;
        public int AiSnapshotRate = 20;
        public float InterpolationDelay = 0.15f;
        public bool ShowNameTags = true;
        public bool Verbose;

        public readonly List<LanPlayer> Players = new List<LanPlayer>();
        public readonly List<LanChatLine> Chat = new List<LanChatLine>();

        public string StatusText { get; private set; }
        public float StatusTime { get; private set; }

        private NetServer server;
        private NetClient client;
        private GhostManager ghosts;
        private AiTrainSync aiSync;

        private bool levelReady;
        private bool readySent;
        private bool loadingLevel;
        private bool worldLoaded;
        private string sessionLevel;
        private float sceneLoadedAt;
        private float readyAt;
        private float nextSnapshotAt;
        private float nextAiSnapshotAt;
        private float nextParkedAt;
        private float nextTimeSyncAt;
        private float nextPingAt;
        private int pingSequence;

        private static readonly System.Reflection.FieldInfo TimeOfDayField =
            typeof(controls).GetField("timeOfDay", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo AddedTrainsField =
            typeof(controls).GetField("addedTrainsDictionary", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        private readonly List<MainTrain> ownedTrains = new List<MainTrain>();
        private readonly Dictionary<UnityEngine.Object, byte> assignedSlots = new Dictionary<UnityEngine.Object, byte>();
        private readonly HashSet<byte> activeSentSlots = new HashSet<byte>();
        private readonly Dictionary<Rigidbody, string> knownWagonSource = new Dictionary<Rigidbody, string>();
        private readonly Dictionary<Rigidbody, int> knownWagonTexVersion = new Dictionary<Rigidbody, int>();
        private MainTrain lastActiveTrain;
        private int lastAddedTrainCount;
        private int lastAliveTrackedCount;
        private PingWait hostPing;
        private readonly Dictionary<int, PingWait> clientPings = new Dictionary<int, PingWait>();

        public GhostManager Ghosts
        {
            get { return ghosts; }
        }

        public bool IsConnected
        {
            get { return Mode != LanMode.None; }
        }

        public bool IsLevelReady
        {
            get { return levelReady; }
        }

        private void Awake()
        {
            Instance = this;
            ghosts = new GhostManager();
            ghosts.InterpolationDelay = InterpolationDelay;
            ghosts.ShowNameTags = ShowNameTags;
            aiSync = new AiTrainSync();
        }

        private void OnEnable()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        private void OnDestroy()
        {
            StopSession(null);
            if (Instance == this) Instance = null;
        }

        private void OnApplicationQuit()
        {
            StopSession(null);
        }

        // ------------------------------------------------------------------ public API

        public bool StartHost()
        {
            StopSession(null);

            NetServer newServer = new NetServer();
            newServer.Logger = Log;

            string error;
            if (!newServer.Start(Port, out error))
            {
                SetStatus("Не удалось запустить сервер: " + error);
                return false;
            }

            server = newServer;
            Mode = LanMode.Host;
            LocalPlayerId = 0;
            Application.runInBackground = true;

            levelReady = false;
            readySent = false;
            loadingLevel = false;
            worldLoaded = false;
            sessionLevel = null;
            readyAt = 0f;
            nextSnapshotAt = 0f;
            nextAiSnapshotAt = 0f;
            nextPingAt = 0f;
            hostPing = null;
            clientPings.Clear();
            Players.Clear();
            Chat.Clear();
            ghosts.Clear();
            if (aiSync != null) aiSync.Clear();

            Players.Add(new LanPlayer
            {
                Id = 0,
                Name = Protocol.SafeName(PlayerName),
                IsHost = true,
                Ready = false,
                HelloReceived = true
            });

            SetStatus("Сервер запущен на порту " + Port + ". Запустите фриплей.");
            return true;
        }

        public bool StartClient()
        {
            if (controls.CTRL != null && controls.CTRL.train != null)
            {
                SetStatus("Сначала вернитесь в главное меню, затем подключитесь.");
                return false;
            }

            StopSession(null);

            NetClient newClient = new NetClient();
            newClient.Logger = Log;

            string error;
            if (!newClient.Connect(JoinAddress, Port, 4000, out error))
            {
                SetStatus("Не удалось подключиться: " + error);
                return false;
            }

            client = newClient;
            Mode = LanMode.Client;
            LocalPlayerId = -1;
            Application.runInBackground = true;

            levelReady = false;
            readySent = false;
            loadingLevel = false;
            worldLoaded = false;
            sessionLevel = null;
            readyAt = 0f;
            nextSnapshotAt = 0f;
            nextAiSnapshotAt = 0f;
            nextPingAt = 0f;
            hostPing = null;
            clientPings.Clear();
            Players.Clear();
            Chat.Clear();
            ghosts.Clear();
            if (aiSync != null) aiSync.Clear();

            client.Send(Protocol.Hello(PlayerName));
            SetStatus("Подключение к " + JoinAddress + ":" + Port + "...");
            return true;
        }

        public void StopSession(string reason)
        {
            NetServer oldServer = server;
            server = null;
            if (oldServer != null)
            {
                try { oldServer.Stop(); } catch { }
            }

            NetClient oldClient = client;
            client = null;
            if (oldClient != null)
            {
                try { oldClient.Stop(); } catch { }
            }

            Mode = LanMode.None;
            LocalPlayerId = -1;
            levelReady = false;
            readySent = false;
            loadingLevel = false;
            worldLoaded = false;
            sessionLevel = null;
            readyAt = 0f;
            hostPing = null;
            clientPings.Clear();
            Players.Clear();
            ownedTrains.Clear();
            assignedSlots.Clear();
            activeSentSlots.Clear();
            knownWagonSource.Clear();
            knownWagonTexVersion.Clear();
            lastActiveTrain = null;
            lastAddedTrainCount = 0;
            lastAliveTrackedCount = 0;
            if (ghosts != null) ghosts.Clear();
            if (aiSync != null) aiSync.Clear();

            if (!string.IsNullOrEmpty(reason))
            {
                SetStatus(reason);
            }
        }

        public void SendChat(string text)
        {
            text = Protocol.SafeChat(text);
            if (string.IsNullOrEmpty(text)) return;

            if (Mode == LanMode.Host && server != null)
            {
                string name = Protocol.SafeName(PlayerName);
                AddChat(name, text);
                server.Broadcast(Protocol.Chat(0, name, text));
            }
            else if (Mode == LanMode.Client && client != null)
            {
                string name = Protocol.SafeName(PlayerName);
                AddChat(name, text);
                client.Send(Protocol.Chat(LocalPlayerId, name, text));
            }
        }

        public List<LanPlayer> GetPlayersSorted()
        {
            List<LanPlayer> list = new List<LanPlayer>(Players);
            list.Sort((a, b) => a.Id.CompareTo(b.Id));
            return list;
        }

        public void SetStatus(string text)
        {
            StatusText = text;
            StatusTime = Time.realtimeSinceStartup;
            Log(text);
        }

        // ------------------------------------------------------------------ update

        private void Update()
        {
            if (ghosts == null) return;

            ghosts.InterpolationDelay = InterpolationDelay;
            ghosts.ShowNameTags = ShowNameTags;

            if (Mode == LanMode.None) return;

            ProcessNetworkEvents();
            if (Mode == LanMode.None) return;

            if (!levelReady && CheckLevelReady())
            {
                levelReady = true;
                readyAt = Time.realtimeSinceStartup;
                sessionLevel = SceneManager.GetActiveScene().name;
                nextSnapshotAt = readyAt;
                nextPingAt = readyAt + 1f;
                OnLevelReady();
            }

            if (!levelReady) return;

            controls ctrl = controls.CTRL;
            MainTrain train = ctrl != null ? ctrl.train : null;
            if (train != null)
            {
                ghosts.SetTemplate(train);
                if (!ownedTrains.Contains(train) && ownedTrains.Count < 16)
                {
                    ownedTrains.Add(train);
                }
            }

            if (Mode == LanMode.Host)
            {
                UpdateHostSaves();
            }

            float now = Time.realtimeSinceStartup;
            if (now >= nextSnapshotAt)
            {
                nextSnapshotAt = now + 1f / Mathf.Max(1, SnapshotRate);
                PlayerSnapshot snapshot = CaptureTrainSnapshot(train, 0);
                if (snapshot != null) SendSnapshot(snapshot);
            }

            if (now >= nextParkedAt || ShouldSyncParkedNow(ctrl, train))
            {
                nextParkedAt = now + 1f;
                lastActiveTrain = train;
                SyncParkedAndSpawnedTrains(ctrl, train);
            }

            if (Mode == LanMode.Host && ctrl != null && now >= nextAiSnapshotAt)
            {
                nextAiSnapshotAt = now + 1f / Mathf.Max(1, AiSnapshotRate);
                if (aiSync != null)
                {
                    List<AiTrainSample> batch = aiSync.CaptureHostBatch();
                    if (batch.Count > 0)
                    {
                        BroadcastToReady(Protocol.AiTrains(now, batch), -1);
                    }
                }
            }

            if (Mode == LanMode.Host && ctrl != null && now >= nextTimeSyncAt)
            {
                nextTimeSyncAt = now + 1f;
                float tod = TimeOfDayField != null ? (float)TimeOfDayField.GetValue(ctrl) : 0f;
                BroadcastToReady(Protocol.TimeSync(ctrl.timer, tod), -1);
            }

            if (now >= nextPingAt)
            {
                nextPingAt = now + 2f;
                SendPings();
            }

            ghosts.Update();
            if (Mode == LanMode.Client && aiSync != null)
            {
                aiSync.UpdateClient(InterpolationDelay);
            }
        }

        private bool CheckLevelReady()
        {
            controls ctrl = controls.CTRL;
            if (ctrl == null) return false;

            MainTrain train = ctrl.train;
            if (train == null || train.wagon == null) return false;
            if (train.Real_wagon_count <= 0) return false;

            if (loadingLevel && Time.realtimeSinceStartup - sceneLoadedAt < 3f) return false;

            if (!ctrl.keyboard_input_enabled)
            {
                LanUI ui = LanUI.Instance;
                if (ui == null || !ui.OverlayOpen) return false;
            }
            return true;
        }

        private void OnLevelReady()
        {
            if (Mode == LanMode.Host)
            {
                LanPlayer host = FindPlayer(0);
                if (host != null) host.Ready = true;
                SetStatus("Мир готов. Клиенты могут подключаться.");
            }
            else if (Mode == LanMode.Client)
            {
                loadingLevel = false;
                LanPlayer self = FindPlayer(LocalPlayerId);
                if (self != null) self.Ready = true;
                if (!readySent && client != null)
                {
                    client.Send(Protocol.Ready());
                    readySent = true;
                }
                SetStatus("Мир загружен. Вы в игре.");
            }
        }

        private void UpdateHostSaves()
        {
            if (server == null) return;
            if (Time.realtimeSinceStartup - readyAt < 1.5f) return;

            for (int i = 0; i < Players.Count; i++)
            {
                LanPlayer player = Players[i];
                if (player.IsHost || !player.HelloReceived || player.SaveSent) continue;
                SendSaveTo(player);
            }
        }

        // ------------------------------------------------------------------ snapshots

        private Dictionary<string, FreeTrain> GetAddedTrains(controls ctrl)
        {
            if (ctrl == null || AddedTrainsField == null) return null;
            return AddedTrainsField.GetValue(ctrl) as Dictionary<string, FreeTrain>;
        }

        private static bool IsTrainAlive(MainTrain mt)
        {
            return mt != null && mt.gameObject.activeInHierarchy &&
                mt.wagon != null && mt.Real_wagon_count > 0 &&
                mt.wagon[0] != null && mt.wagon[0].gameObject.activeInHierarchy;
        }

        private static bool IsFreeTrainAlive(FreeTrain ft)
        {
            return ft != null && ft.enabled && ft.gameObject.activeInHierarchy &&
                ft.wagon != null && ft.Real_wagon_count > 0 &&
                ft.wagon[0] != null && ft.wagon[0].gameObject.activeInHierarchy;
        }

        private bool ShouldSyncParkedNow(controls ctrl, MainTrain activeTrain)
        {
            if (activeTrain != lastActiveTrain) return true;
            Dictionary<string, FreeTrain> added = GetAddedTrains(ctrl);
            int count = added != null ? added.Count : 0;
            if (count != lastAddedTrainCount) return true;

            int aliveCount = 0;
            for (int i = 0; i < ownedTrains.Count; i++)
            {
                if (IsTrainAlive(ownedTrains[i])) aliveCount++;
            }
            if (added != null)
            {
                foreach (FreeTrain ft in added.Values)
                {
                    if (IsFreeTrainAlive(ft)) aliveCount++;
                }
            }
            if (aliveCount != lastAliveTrackedCount) return true;
            return false;
        }

        private byte GetOrAssignSlot(UnityEngine.Object trainObj, byte minSlot, byte maxSlot)
        {
            byte existing;
            if (assignedSlots.TryGetValue(trainObj, out existing))
            {
                return existing;
            }
            HashSet<byte> used = new HashSet<byte>(assignedSlots.Values);
            for (byte candidate = minSlot; candidate <= maxSlot; candidate++)
            {
                if (!used.Contains(candidate))
                {
                    assignedSlots[trainObj] = candidate;
                    return candidate;
                }
            }
            return 0;
        }

        private void SyncParkedAndSpawnedTrains(controls ctrl, MainTrain activeTrain)
        {
            HashSet<byte> currentSlots = new HashSet<byte>();
            int aliveCount = 0;

            for (int i = ownedTrains.Count - 1; i >= 0; i--)
            {
                MainTrain parked = ownedTrains[i];
                if (!IsTrainAlive(parked))
                {
                    if (parked != null) assignedSlots.Remove(parked);
                    ownedTrains.RemoveAt(i);
                    continue;
                }
                aliveCount++;
                if (parked == activeTrain) continue;

                byte slot = GetOrAssignSlot(parked, 1, 15);
                if (slot == 0) continue;
                currentSlots.Add(slot);
                PlayerSnapshot parkedSnap = CaptureTrainSnapshot(parked, slot);
                if (parkedSnap != null) SendSnapshot(parkedSnap);
            }

            Dictionary<string, FreeTrain> added = GetAddedTrains(ctrl);
            lastAddedTrainCount = added != null ? added.Count : 0;
            if (added != null)
            {
                foreach (FreeTrain ft in added.Values)
                {
                    if (!IsFreeTrainAlive(ft))
                    {
                        if (ft != null) assignedSlots.Remove(ft);
                        continue;
                    }
                    aliveCount++;

                    int max = Mathf.Min(ft.Real_wagon_count, ft.wagon.Length);
                    for (int i = 0; i < max; i++)
                    {
                        Rigidbody rb = ft.wagon[i];
                        if (rb == null) continue;
                        if (!string.IsNullOrEmpty(ft.sourceName)) knownWagonSource[rb] = ft.sourceName;
                        if (ft.texture_version != 0) knownWagonTexVersion[rb] = ft.texture_version;
                    }

                    if (IsOwnedWagon(ft.wagon[0])) continue;

                    byte slot = GetOrAssignSlot(ft, 16, 63);
                    if (slot == 0) continue;
                    currentSlots.Add(slot);
                    PlayerSnapshot snap = CaptureFreeTrainSnapshot(ft, slot);
                    if (snap != null) SendSnapshot(snap);
                }
            }

            lastAliveTrackedCount = aliveCount;

            foreach (byte prevSlot in activeSentSlots)
            {
                if (!currentSlots.Contains(prevSlot))
                {
                    SendRemoveSlot(prevSlot);
                }
            }

            activeSentSlots.Clear();
            foreach (byte s in currentSlots)
            {
                activeSentSlots.Add(s);
            }
        }

        private void SendRemoveSlot(byte slot)
        {
            if (LocalPlayerId < 0) return;
            SendToSession(Protocol.RemoveSlot(LocalPlayerId, slot));
        }

        private void SendToSession(byte[] message)
        {
            if (Mode == LanMode.Host)
            {
                BroadcastToReady(message, -1);
            }
            else if (Mode == LanMode.Client && client != null)
            {
                client.Send(message);
            }
        }

        private bool IsOwnedWagon(Rigidbody rb)
        {
            if (rb == null) return false;
            for (int i = 0; i < ownedTrains.Count; i++)
            {
                MainTrain mt = ownedTrains[i];
                if (mt == null || mt.wagon == null) continue;
                int count = Mathf.Min(mt.Real_wagon_count, mt.wagon.Length);
                for (int j = 0; j < count; j++)
                {
                    if (mt.wagon[j] == rb) return true;
                }
            }
            return false;
        }

        private PlayerSnapshot CaptureFreeTrainSnapshot(FreeTrain ft, byte trainSlot)
        {
            if (ft == null || ft.wagon == null || ft.Real_wagon_count <= 0) return null;

            List<WagonTransform> wagons;
            List<string> visualNames;
            BuildWagonsAndDescriptors(ft.wagon, ft.wagon_tc, ft.Real_wagon_count, null, ft.texture_version, ft.sourceName ?? "", out wagons, out visualNames);
            if (wagons.Count == 0) return null;

            return new PlayerSnapshot
            {
                PlayerId = LocalPlayerId,
                TrainSlot = trainSlot,
                SenderTime = Time.realtimeSinceStartup,
                Speed = ft.speed,
                Headlights = ft.headlight_status,
                InsideLights = ft.insidelight_status,
                Doors = ft.doors_status,
                Collided = ft.train_collided,
                Reversed = (ft.wagon_tc != null && ft.wagon_tc.Length > 0 && ft.wagon_tc[0] != null)
                    ? (ft.wagon_tc[0].reversed_int == -1)
                    : ft.reversed,
                TrainName = ft.sourceName ?? "",
                WagonVisualNames = visualNames.ToArray(),
                Wagons = wagons.ToArray()
            };
        }

        private PlayerSnapshot CaptureTrainSnapshot(MainTrain train, byte trainSlot)
        {
            if (train == null || train.wagon == null || train.Real_wagon_count <= 0) return null;

            List<WagonTransform> wagons;
            List<string> visualNames;
            BuildWagonsAndDescriptors(train.wagon, train.wagon_tc, train.Real_wagon_count, train, train.texture_version, null, out wagons, out visualNames);
            if (wagons.Count == 0) return null;

            string trainName = "";
            if (train.wagon_tc != null && train.wagon_tc.Length > 0)
            {
                trainName = ResolveWagonSourceName(train.wagon[0], train.wagon_tc[0]);
            }
            if (string.IsNullOrEmpty(trainName))
            {
                trainName = GhostTrain.CleanVisualName(train.gameObject.name);
            }

            return new PlayerSnapshot
            {
                PlayerId = LocalPlayerId,
                TrainSlot = trainSlot,
                SenderTime = Time.realtimeSinceStartup,
                Speed = train.speed,
                Headlights = train.headlight_status,
                InsideLights = train.insidelight_status,
                Doors = train.doors_status,
                Collided = train.train_collided,
                Reversed = (train.wagon_tc != null && train.wagon_tc.Length > 0 && train.wagon_tc[0] != null)
                    ? (train.wagon_tc[0].reversed_int == -1)
                    : train.reversed,
                TrainName = trainName,
                WagonVisualNames = visualNames.ToArray(),
                Wagons = wagons.ToArray()
            };
        }

        private void BuildWagonsAndDescriptors(
            Rigidbody[] bodies,
            TrainCollisionMain[] tcs,
            int realCount,
            MainTrain mainTrain,
            int defaultTexVersion,
            string fixedSourceName,
            out List<WagonTransform> wagons,
            out List<string> visualNames)
        {
            int max = Mathf.Min(realCount, bodies.Length);
            wagons = new List<WagonTransform>(max);
            visualNames = new List<string>(max);

            for (int i = 0; i < max; i++)
            {
                Rigidbody body = bodies[i];
                if (body == null) break;
                Transform visual = body.transform.childCount > 0 ? body.transform.GetChild(0) : body.transform;
                TrainCollisionMain tc = (tcs != null && i < tcs.Length)
                    ? tcs[i]
                    : body.GetComponent<TrainCollisionMain>();

                int texVersion = mainTrain != null
                    ? ResolveWagonTextureVersion(mainTrain, body, tc)
                    : ((tc != null && tc.force_texture_version >= 0) ? tc.force_texture_version : defaultTexVersion);
                string source = fixedSourceName ?? ResolveWagonSourceName(body, tc);

                wagons.Add(new WagonTransform
                {
                    Position = visual.position,
                    Rotation = visual.rotation
                });
                visualNames.Add(GhostTrain.BuildWagonDescriptor(body, visual, texVersion, source));
            }
        }

        private string ResolveWagonSourceName(Rigidbody body, TrainCollisionMain tc)
        {
            if (body != null)
            {
                string cached;
                if (knownWagonSource.TryGetValue(body, out cached) && !string.IsNullOrEmpty(cached))
                {
                    return cached;
                }
            }
            if (tc != null && tc.ft != null && !string.IsNullOrEmpty(tc.ft.sourceName))
            {
                return tc.ft.sourceName;
            }
            if (body != null)
            {
                FreeTrain parentFt = body.GetComponentInParent<FreeTrain>(true);
                if (parentFt != null && !string.IsNullOrEmpty(parentFt.sourceName))
                {
                    return parentFt.sourceName;
                }
            }
            return "";
        }

        private int ResolveWagonTextureVersion(MainTrain train, Rigidbody body, TrainCollisionMain tc)
        {
            if (tc != null && tc.force_texture_version >= 0)
            {
                return tc.force_texture_version;
            }
            if (body != null)
            {
                int cached;
                if (knownWagonTexVersion.TryGetValue(body, out cached) && cached != 0)
                {
                    return cached;
                }
                FreeTrain parentFt = body.GetComponentInParent<FreeTrain>(true);
                if (parentFt != null && parentFt.texture_version != 0)
                {
                    return parentFt.texture_version;
                }
            }
            if (tc != null && tc.ft != null && tc.ft.texture_version != 0)
            {
                return tc.ft.texture_version;
            }
            return train != null ? train.texture_version : 0;
        }

        private void SendSnapshot(PlayerSnapshot snapshot)
        {
            SendToSession(Protocol.State(snapshot));
        }

        // ------------------------------------------------------------------ networking

        private void ProcessNetworkEvents()
        {
            if (Mode == LanMode.Host)
            {
                NetServer currentServer = server;
                if (currentServer == null) return;

                ServerEvent ev;
                int guard = 0;
                while (guard++ < 2000 && currentServer.TryDequeue(out ev))
                {
                    if (server != currentServer || Mode != LanMode.Host) return;
                    HandleServerEvent(currentServer, ev);
                }
            }
            else if (Mode == LanMode.Client)
            {
                NetClient currentClient = client;
                if (currentClient == null) return;

                ClientEvent ev;
                int guard = 0;
                while (guard++ < 2000 && currentClient.TryDequeue(out ev))
                {
                    if (client != currentClient || Mode != LanMode.Client) return;
                    HandleClientEvent(currentClient, ev);
                }
            }
        }

        private void HandleServerEvent(NetServer s, ServerEvent ev)
        {
            switch (ev.Type)
            {
                case ServerEventType.Connected:
                {
                    if (Players.Count >= MaxPlayers)
                    {
                        s.Send(ev.PlayerId, Protocol.Error("Сервер заполнен"));
                        s.Disconnect(ev.PlayerId);
                        return;
                    }
                    Players.Add(new LanPlayer
                    {
                        Id = ev.PlayerId,
                        Name = "Player " + ev.PlayerId,
                        IsHost = false
                    });
                    break;
                }
                case ServerEventType.Disconnected:
                {
                    HandleHostPlayerLeft(s, ev.PlayerId);
                    break;
                }
                case ServerEventType.Message:
                {
                    HandleHostMessage(s, ev.PlayerId, ev.Payload);
                    break;
                }
            }
        }

        private void HandleHostPlayerLeft(NetServer s, int playerId)
        {
            LanPlayer player = FindPlayer(playerId);
            if (player == null) return;

            bool announced = player.Ready;
            string name = player.Name;
            Players.Remove(player);
            ghosts.Remove(playerId);
            clientPings.Remove(playerId);

            if (announced && s != null)
            {
                s.Broadcast(Protocol.PlayerLeft(playerId));
            }
            SetStatus((string.IsNullOrEmpty(name) ? ("Игрок " + playerId) : name) + " отключился");
        }

        private void HandleHostMessage(NetServer s, int playerId, byte[] payload)
        {
            byte type = Protocol.TypeOf(payload);
            BinaryReader reader = Protocol.Open(payload);
            try
            {
                switch (type)
                {
                    case Protocol.MsgHello:
                    {
                        byte version = reader.ReadByte();
                        string name = Protocol.SafeName(reader.ReadString());

                        if (version != Protocol.Version)
                        {
                            s.Send(playerId, Protocol.Error("Версия мода не совпадает с хостом"));
                            s.Disconnect(playerId);
                            return;
                        }

                        LanPlayer player = FindPlayer(playerId);
                        if (player == null) return;

                        player.Name = name;
                        player.HelloReceived = true;

                        ClientConnection connection = s.GetClient(playerId);
                        if (connection != null) connection.Name = name;

                        s.Send(playerId, Protocol.Welcome(playerId, Protocol.SafeName(PlayerName)));
                        s.Send(playerId, Protocol.PlayerJoined(0, Protocol.SafeName(PlayerName), true));

                        for (int i = 0; i < Players.Count; i++)
                        {
                            LanPlayer other = Players[i];
                            if (other.Id == playerId || !other.HelloReceived) continue;
                            s.Send(playerId, Protocol.PlayerJoined(other.Id, other.Name, other.IsHost));
                        }

                        SetStatus(name + " подключился");

                        if (levelReady) SendSaveTo(player);
                        break;
                    }
                    case Protocol.MsgReady:
                    {
                        LanPlayer player = FindPlayer(playerId);
                        if (player == null || player.Ready) return;

                        player.Ready = true;
                        s.Broadcast(Protocol.PlayerJoined(playerId, player.Name, false), playerId);
                        SetStatus(player.Name + " в игре");

                        if (levelReady) SendSaveTo(player);
                        break;
                    }
                    case Protocol.MsgState:
                    {
                        LanPlayer player = FindPlayer(playerId);
                        if (player == null || !player.Ready) return;

                        PlayerSnapshot snapshot = Protocol.ParseState(reader);
                        snapshot.PlayerId = playerId;
                        snapshot.ReceivedAt = Time.realtimeSinceStartup;
                        player.LastStateAt = snapshot.ReceivedAt;

                        ghosts.Apply(snapshot, player.Name);
                        BroadcastToReady(Protocol.State(snapshot), playerId);
                        break;
                    }
                    case Protocol.MsgChat:
                    {
                        reader.ReadInt32(); // sender id
                        reader.ReadString(); // sender name (untrusted)
                        string text = Protocol.SafeChat(reader.ReadString());
                        if (string.IsNullOrEmpty(text)) return;

                        LanPlayer player = FindPlayer(playerId);
                        string name = player != null ? player.Name : ("Player " + playerId);

                        AddChat(name, text);
                        s.Broadcast(Protocol.Chat(playerId, name, text), playerId);
                        break;
                    }
                    case Protocol.MsgPing:
                    {
                        int sequence = reader.ReadInt32();
                        s.Send(playerId, Protocol.Pong(sequence));
                        break;
                    }
                    case Protocol.MsgPong:
                    {
                        int sequence = reader.ReadInt32();
                        PingWait wait;
                        if (!clientPings.TryGetValue(playerId, out wait) || wait == null) return;
                        if (wait.Sequence != sequence) return;

                        clientPings.Remove(playerId);
                        LanPlayer player = FindPlayer(playerId);
                        if (player != null)
                        {
                            player.PingMs = Mathf.RoundToInt(
                                (Time.realtimeSinceStartup - wait.SentAt) * 1000f);
                        }
                        break;
                    }
                    case Protocol.MsgRemoveSlot:
                    {
                        reader.ReadInt32(); // untrusted sender id
                        byte slot = reader.ReadByte();
                        if (slot == 0) return;
                        ghosts.RemoveSlot(playerId, slot);
                        BroadcastToReady(Protocol.RemoveSlot(playerId, slot), playerId);
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Bad message from client " + playerId + ": " + ex.Message);
            }
            finally
            {
                reader.Dispose();
            }
        }

        private void HandleClientEvent(NetClient c, ClientEvent ev)
        {
            if (ev.Type == ClientEventType.Disconnected)
            {
                StopSession(string.IsNullOrEmpty(ev.Error) ? "Соединение с хостом потеряно" : ev.Error);
                return;
            }

            byte type = Protocol.TypeOf(ev.Payload);
            BinaryReader reader = Protocol.Open(ev.Payload);
            try
            {
                switch (type)
                {
                    case Protocol.MsgWelcome:
                    {
                        int playerId = reader.ReadInt32();
                        string hostName = Protocol.SafeName(reader.ReadString());
                        byte version = reader.ReadByte();

                        if (version != Protocol.Version)
                        {
                            StopSession("Версия мода не совпадает с хостом");
                            return;
                        }

                        LocalPlayerId = playerId;
                        Players.Clear();
                        Players.Add(new LanPlayer
                        {
                            Id = 0,
                            Name = hostName,
                            IsHost = true,
                            Ready = true
                        });
                        Players.Add(new LanPlayer
                        {
                            Id = playerId,
                            Name = Protocol.SafeName(PlayerName),
                            IsHost = false,
                            Ready = false
                        });
                        SetStatus("Подключено к " + hostName + ". Ожидание мира...");
                        break;
                    }
                    case Protocol.MsgSave:
                    {
                        if (loadingLevel || worldLoaded) return;

                        int remaining = (int)(reader.BaseStream.Length - reader.BaseStream.Position);
                        byte[] save = reader.ReadBytes(remaining);

                        string level;
                        string error;
                        if (!SaveSync.Apply(save, out level, out error))
                        {
                            SetStatus("Не удалось загрузить мир: " + error);
                            c.Send(Protocol.Error("Клиент не смог загрузить мир: " + error));
                            return;
                        }

                        loadingLevel = true;
                        worldLoaded = true;
                        sessionLevel = level;
                        sceneLoadedAt = Time.realtimeSinceStartup;
                        levelReady = false;
                        readySent = false;
                        ghosts.Clear();
                        SetStatus("Загрузка мира хоста: " + level);
                        break;
                    }
                    case Protocol.MsgPlayerJoined:
                    {
                        int playerId = reader.ReadInt32();
                        string name = Protocol.SafeName(reader.ReadString());
                        bool isHost = reader.ReadBoolean();

                        LanPlayer player = FindPlayer(playerId);
                        if (player == null)
                        {
                            player = new LanPlayer();
                            Players.Add(player);
                        }
                        player.Id = playerId;
                        player.Name = name;
                        player.IsHost = isHost;
                        if (isHost) player.Ready = true;
                        ghosts.UpdatePlayerName(playerId, name);
                        break;
                    }
                    case Protocol.MsgPlayerLeft:
                    {
                        int playerId = reader.ReadInt32();
                        LanPlayer player = FindPlayer(playerId);
                        if (player != null) Players.Remove(player);
                        ghosts.Remove(playerId);
                        break;
                    }
                    case Protocol.MsgState:
                    {
                        PlayerSnapshot snapshot = Protocol.ParseState(reader);
                        if (snapshot.PlayerId == LocalPlayerId) return;
                        if (snapshot.Wagons == null || snapshot.Wagons.Length == 0) return;

                        snapshot.ReceivedAt = Time.realtimeSinceStartup;

                        LanPlayer player = FindPlayer(snapshot.PlayerId);
                        if (player == null)
                        {
                            player = new LanPlayer
                            {
                                Id = snapshot.PlayerId,
                                Name = "Player " + snapshot.PlayerId
                            };
                            Players.Add(player);
                        }
                        player.LastStateAt = snapshot.ReceivedAt;

                        ghosts.Apply(snapshot, player.Name);
                        break;
                    }
                    case Protocol.MsgChat:
                    {
                        reader.ReadInt32();
                        string name = Protocol.SafeName(reader.ReadString());
                        string text = Protocol.SafeChat(reader.ReadString());
                        AddChat(name, text);
                        break;
                    }
                    case Protocol.MsgPing:
                    {
                        int sequence = reader.ReadInt32();
                        c.Send(Protocol.Pong(sequence));
                        break;
                    }
                    case Protocol.MsgPong:
                    {
                        int sequence = reader.ReadInt32();
                        if (hostPing == null || hostPing.Sequence != sequence) return;

                        int ping = Mathf.RoundToInt((Time.realtimeSinceStartup - hostPing.SentAt) * 1000f);
                        hostPing = null;

                        LanPlayer host = FindPlayer(0);
                        if (host != null) host.PingMs = ping;
                        break;
                    }
                    case Protocol.MsgError:
                    {
                        string text = Protocol.SafeChat(reader.ReadString());
                        SetStatus("Хост: " + text);
                        break;
                    }
                    case Protocol.MsgTimeSync:
                    {
                        float hostTimer = reader.ReadSingle();
                        float hostTimeOfDay = reader.ReadSingle();
                        controls ctrl = controls.CTRL;
                        if (ctrl != null)
                        {
                            if (Mathf.Abs(ctrl.timer - hostTimer) > 0.5f)
                            {
                                ctrl.timerDouble = hostTimer;
                                ctrl.timer = hostTimer;
                            }
                            if (TimeOfDayField != null)
                            {
                                TimeOfDayField.SetValue(ctrl, hostTimeOfDay);
                            }
                        }
                        break;
                    }
                    case Protocol.MsgRemoveSlot:
                    {
                        int playerId = reader.ReadInt32();
                        byte slot = reader.ReadByte();
                        if (playerId == LocalPlayerId) return;
                        ghosts.RemoveSlot(playerId, slot);
                        break;
                    }
                    case Protocol.MsgAiTrains:
                    {
                        float senderTime;
                        List<AiTrainSample> batch = Protocol.ParseAiTrains(reader, out senderTime);
                        if (aiSync != null) aiSync.ReceiveClientBatch(senderTime, batch);
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Bad message from host: " + ex.Message);
            }
            finally
            {
                reader.Dispose();
            }
        }

        // ------------------------------------------------------------------ helpers

        private void SendSaveTo(LanPlayer player)
        {
            if (server == null || player == null || player.IsHost || player.SaveSent) return;
            if (!levelReady) return;
            if (Time.realtimeSinceStartup - readyAt < 1f) return;

            string level;
            string error;
            byte[] save = SaveSync.Build(out level, out error);
            if (save == null)
            {
                SetStatus("Не удалось собрать мир: " + error);
                server.Send(player.Id, Protocol.Error("Хост не смог собрать мир: " + error));
                return;
            }

            server.Send(player.Id, Protocol.Save(save));
            player.SaveSent = true;
            SetStatus("Мир отправлен игроку " + player.Name);
        }

        private void BroadcastToReady(byte[] message, int exceptId)
        {
            if (server == null) return;
            for (int i = 0; i < Players.Count; i++)
            {
                LanPlayer player = Players[i];
                if (player.IsHost || player.Id == exceptId || !player.Ready) continue;
                server.Send(player.Id, message);
            }
        }

        private void SendPings()
        {
            pingSequence++;

            if (Mode == LanMode.Host && server != null)
            {
                for (int i = 0; i < Players.Count; i++)
                {
                    LanPlayer player = Players[i];
                    if (player.IsHost || !player.Ready) continue;

                    PingWait existing;
                    if (clientPings.TryGetValue(player.Id, out existing) && existing != null)
                    {
                        if (Time.realtimeSinceStartup - existing.SentAt < 5f) continue;
                        clientPings.Remove(player.Id);
                    }

                    PingWait wait = new PingWait();
                    wait.Sequence = pingSequence;
                    wait.SentAt = Time.realtimeSinceStartup;
                    clientPings[player.Id] = wait;
                    server.Send(player.Id, Protocol.Ping(wait.Sequence));
                }
            }
            else if (Mode == LanMode.Client && client != null)
            {
                if (hostPing != null && Time.realtimeSinceStartup - hostPing.SentAt > 5f)
                {
                    hostPing = null;
                }
                if (hostPing != null) return;

                hostPing = new PingWait();
                hostPing.Sequence = pingSequence;
                hostPing.SentAt = Time.realtimeSinceStartup;
                client.Send(Protocol.Ping(hostPing.Sequence));
            }
        }

        private LanPlayer FindPlayer(int id)
        {
            for (int i = 0; i < Players.Count; i++)
            {
                if (Players[i].Id == id) return Players[i];
            }
            return null;
        }

        private void AddChat(string sender, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Chat.Add(new LanChatLine
            {
                Sender = Protocol.SafeName(sender),
                Text = text,
                Time = Time.realtimeSinceStartup
            });
            if (Chat.Count > 100)
            {
                Chat.RemoveRange(0, Chat.Count - 100);
            }
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (ghosts != null) ghosts.Clear();
            if (aiSync != null) aiSync.Clear();
            ownedTrains.Clear();
            assignedSlots.Clear();
            activeSentSlots.Clear();
            knownWagonSource.Clear();
            knownWagonTexVersion.Clear();
            lastActiveTrain = null;
            lastAddedTrainCount = 0;
            lastAliveTrackedCount = 0;
            levelReady = false;
            readySent = false;
            readyAt = 0f;
            sceneLoadedAt = Time.realtimeSinceStartup;

            if (Mode == LanMode.None) return;
            if (mode != LoadSceneMode.Single) return;

            if (sessionLevel != null && scene.name != sessionLevel)
            {
                StopSession("Игровой уровень закрыт — сессия остановлена");
            }
        }

        private void Log(string message)
        {
            if (!Verbose) return;
            if (LogAction != null) LogAction(message);
            else Debug.Log("[ET-LAN] " + message);
        }
    }
}
