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
        private float nextSwitchSyncAt;
        private float lastClaimAt = -10f;
        private int pingSequence;
        private int nextTransferredTrainSeq = 1;

        private static readonly System.Reflection.FieldInfo TimeOfDayField =
            typeof(controls).GetField("timeOfDay", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo AddedTrainsField =
            typeof(controls).GetField("addedTrainsDictionary", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo WagonTcDictField =
            typeof(controls).GetField("wagon_tc_dictionary", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo AudioManagerField =
            typeof(controls).GetField("audiomanager", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo LocomotiveIndField =
            typeof(controls).GetField("locomotive_indicator", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo DisconnectIndField =
            typeof(controls).GetField("disconnect_indicator", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo DisableFarField =
            typeof(controls).GetField("disablefarobjects", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.MethodInfo SwitchMainEverywhereMethod =
            typeof(controls).GetMethod("Switch_main_train_everywhere", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.MethodInfo MinimapMethod =
            typeof(controls).GetMethod("minimap", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.MethodInfo HighlightPathMethod =
            typeof(PathAnalizer).GetMethod("highlight_path", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo SwitchStateField =
            typeof(PathAnalizer).GetField("switch_state", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo FreeTrainMoveRunningField =
            typeof(MainTrain).GetField("freetrain_move_to_right_distance_running", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo CruiseControlEnabledField =
            typeof(controls).GetField("cruise_control_enabled", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.MethodInfo FreeReverseByWagonMethod =
            typeof(FreeTrain).GetMethod("reverseByWagon", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo AddedAiTrainsField =
            typeof(controls).GetField("addedAITrainsDictionary", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo TrainsField =
            typeof(controls).GetField("trains", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo OgPanelField =
            typeof(ObjectsGenerator).GetField("panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo FreeTrainTempField =
            typeof(controls).GetField("freetrain_temp", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo PositionalSourcesField =
            typeof(AudioManager).GetField("Positional_Sound", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.MethodInfo ResetFreetrainSelMethod =
            typeof(controls).GetMethod("ResetFreetrainSelection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.MethodInfo CloseDialogV2Method =
            typeof(controls).GetMethod("close_dialog_window_v2", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        private controls cachedCtrl;
        private Dictionary<string, FreeTrain> cachedAddedTrains;
        private readonly List<MainTrain> ownedTrains = new List<MainTrain>();
        private readonly Dictionary<UnityEngine.Object, byte> assignedSlots = new Dictionary<UnityEngine.Object, byte>();
        private readonly HashSet<byte> activeSentSlots = new HashSet<byte>();
        private readonly Dictionary<Rigidbody, string> knownWagonSource = new Dictionary<Rigidbody, string>();
        private readonly Dictionary<Rigidbody, int> knownWagonTexVersion = new Dictionary<Rigidbody, int>();
        private readonly Dictionary<FreeTrain, Vector3> sceneFreeInitialPos = new Dictionary<FreeTrain, Vector3>();
        private readonly HashSet<FreeTrain> dirtySceneFreeTrains = new HashSet<FreeTrain>();
        private readonly HashSet<FreeTrain> hiddenSceneFreeTrains = new HashSet<FreeTrain>();
        private readonly Dictionary<int, string> cachedWagonDescriptors = new Dictionary<int, string>();
        private readonly Dictionary<int, int> cachedWagonDescriptorTexVer = new Dictionary<int, int>();
        private readonly Dictionary<int, string> cachedWagonDescriptorSource = new Dictionary<int, string>();
        private readonly System.Collections.Concurrent.ConcurrentQueue<System.Action> mainThreadQueue =
            new System.Collections.Concurrent.ConcurrentQueue<System.Action>();
        private byte[] lastSwitchStates;
        private bool hasMovingParkedTrains;
        private float nextMovingParkedAt;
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
            remoteRecoveryRunning = false;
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
            sceneFreeInitialPos.Clear();
            dirtySceneFreeTrains.Clear();
            hiddenSceneFreeTrains.Clear();
            cachedWagonDescriptors.Clear();
            cachedWagonDescriptorTexVer.Clear();
            cachedWagonDescriptorSource.Clear();
            LanPatches.ClearSwitchTracking();
            cachedCtrl = null;
            cachedAddedTrains = null;
            lastSwitchStates = null;
            hasMovingParkedTrains = false;
            lastActiveTrain = null;
            lastAddedTrainCount = 0;
            lastAliveTrackedCount = 0;
            while (mainThreadQueue.TryDequeue(out _)) { }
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

            System.Action queuedAction;
            while (mainThreadQueue.TryDequeue(out queuedAction))
            {
                try { if (queuedAction != null) queuedAction(); } catch { }
            }

            ProcessNetworkEvents();
            if (Mode == LanMode.None) return;

            float now = Time.realtimeSinceStartup;
            if (now >= nextPingAt && (Mode == LanMode.Host || LocalPlayerId >= 0))
            {
                nextPingAt = now + 2f;
                SendPings();
            }

            if (!levelReady && CheckLevelReady())
            {
                levelReady = true;
                readyAt = Time.realtimeSinceStartup;
                sessionLevel = SceneManager.GetActiveScene().name;
                nextSnapshotAt = readyAt;
                nextParkedAt = readyAt;
                nextMovingParkedAt = readyAt;
                nextSwitchSyncAt = readyAt + 0.5f;
                nextPingAt = readyAt + 1f;
                OnLevelReady();
            }

            if (!levelReady) return;

            controls ctrl = controls.CTRL;
            MainTrain train = ctrl != null ? ctrl.train : null;
            if (train != null)
            {
                if (train != lastActiveTrain)
                {
                    if (lastActiveTrain != null && !ownedTrains.Contains(lastActiveTrain) && ownedTrains.Count < 16)
                    {
                        ownedTrains.Add(lastActiveTrain);
                    }
                    LanPatches.EnsureMainTrainRuntimeRefs(train);
                    ghosts.DisarmCollidersNear(train);
                }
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

            now = Time.realtimeSinceStartup;
            float snapInterval = 1f / Mathf.Max(1, SnapshotRate);
            if (now >= nextSnapshotAt)
            {
                nextSnapshotAt += snapInterval;
                if (now - nextSnapshotAt > snapInterval * 2f) nextSnapshotAt = now + snapInterval;

                PlayerSnapshot snapshot = CaptureTrainSnapshot(train, 0);
                if (snapshot != null) SendSnapshot(snapshot);
            }

            bool includeStationary = now >= nextParkedAt || ShouldSyncParkedNow(ctrl, train);
            bool syncParked = includeStationary || (hasMovingParkedTrains && now >= nextMovingParkedAt);
            if (syncParked)
            {
                if (includeStationary) nextParkedAt = now + 1f;
                nextMovingParkedAt = now + snapInterval;
                lastActiveTrain = train;
                SyncParkedAndSpawnedTrains(ctrl, train, includeStationary);
            }

            if (Mode == LanMode.Host && ctrl != null && now >= nextAiSnapshotAt)
            {
                nextAiSnapshotAt += 1f / Mathf.Max(1, AiSnapshotRate);
                if (now - nextAiSnapshotAt > 0.25f) nextAiSnapshotAt = now + 1f / Mathf.Max(1, AiSnapshotRate);

                if (aiSync != null)
                {
                    List<AiTrainSample> batch = aiSync.CaptureHostBatch();
                    List<AiSpawnData> newSpawns = aiSync.DrainPendingSpawns();
                    if (newSpawns != null)
                    {
                        for (int s = 0; s < newSpawns.Count; s++)
                        {
                            BroadcastToReady(Protocol.AiSpawn(newSpawns[s]), -1);
                        }
                    }
                    if (batch.Count > 0)
                    {
                        BroadcastToReady(Protocol.AiTrains(now, batch), -1);
                    }
                }
            }

            if (Mode == LanMode.Host && now >= nextSwitchSyncAt)
            {
                nextSwitchSyncAt = now + 0.12f;
                SyncSwitchesHost();
            }

            if (Mode == LanMode.Host && ctrl != null && now >= nextTimeSyncAt)
            {
                nextTimeSyncAt = now + 1f;
                float tod = TimeOfDayField != null ? (float)TimeOfDayField.GetValue(ctrl) : 0f;
                BroadcastToReady(Protocol.TimeSync(ctrl.timer, tod), -1);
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

            if (ObjectsGenerator.OG != null && OgPanelField != null)
            {
                GameObject loadPanel = OgPanelField.GetValue(ObjectsGenerator.OG) as GameObject;
                if (loadPanel != null && loadPanel.activeSelf) return false;
            }

            if (!ctrl.keyboard_input_enabled)
            {
                LanUI ui = LanUI.Instance;
                if (ui == null || !ui.OverlayOpen) return false;
            }
            return true;
        }

        private void OnLevelReady()
        {
            SeedSceneTrainsAndInitialPositions();
            if (Mode == LanMode.Host)
            {
                LanPlayer host = FindPlayer(0);
                if (host != null) host.Ready = true;
                InitSwitchSnapshotHost();
                SetStatus("Мир готов. Клиенты могут подключаться.");
            }
            else if (Mode == LanMode.Client)
            {
                loadingLevel = false;
                CleanupClientDuplicateAddedTrains();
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

        public void NotifyLocalTrainSwitched(MainTrain oldTrain, MainTrain newTrain)
        {
            if (oldTrain != null && !ownedTrains.Contains(oldTrain) && ownedTrains.Count < 16)
            {
                ownedTrains.Add(oldTrain);
            }
            if (newTrain != null && !ownedTrains.Contains(newTrain) && ownedTrains.Count < 16)
            {
                ownedTrains.Add(newTrain);
            }
            if (newTrain != null && newTrain.freetrainMirror != null)
            {
                dirtySceneFreeTrains.Remove(newTrain.freetrainMirror);
                byte oldFreeSlot;
                if (assignedSlots.TryGetValue(newTrain.freetrainMirror, out oldFreeSlot))
                {
                    assignedSlots.Remove(newTrain.freetrainMirror);
                    activeSentSlots.Remove(oldFreeSlot);
                    if (oldFreeSlot != 0) SendRemoveSlot(oldFreeSlot);
                }
            }
            if (newTrain != null && ghosts != null)
            {
                ghosts.DisarmCollidersNear(newTrain);
            }
            lastActiveTrain = newTrain;
        }

        private static GameObject[] GetSceneTrains(controls ctrl)
        {
            if (ctrl == null || TrainsField == null) return null;
            return TrainsField.GetValue(ctrl) as GameObject[];
        }

        private void SeedSceneTrainsAndInitialPositions()
        {
            try
            {
                controls ctrl = controls.CTRL;
                if (ctrl == null) return;

                sceneFreeInitialPos.Clear();
                dirtySceneFreeTrains.Clear();
                hiddenSceneFreeTrains.Clear();

                string baseTrainModel = (ObjectsGenerator.OG != null && !string.IsNullOrEmpty(ObjectsGenerator.OG.Main_train_name))
                    ? ObjectsGenerator.OG.Main_train_name
                    : "";

                MainTrain[] allMts = UnityEngine.Object.FindObjectsOfType<MainTrain>(true);
                for (int i = 0; i < allMts.Length; i++)
                {
                    MainTrain mt = allMts[i];
                    if (mt == null || mt.wagon == null) continue;
                    string src = ResolveBaseTrainName(mt.gameObject);
                    if (string.IsNullOrEmpty(src) && mt.base_train) src = baseTrainModel;
                    if (!string.IsNullOrEmpty(src))
                    {
                        SeedKnownWagonMetadata(mt.wagon, mt.wagon_tc, mt.Real_wagon_count, src, mt.texture_version, mt);
                    }
                }

                GameObject[] sceneTrains = GetSceneTrains(ctrl);
                if (sceneTrains != null)
                {
                    for (int i = 0; i < sceneTrains.Length; i++)
                    {
                        GameObject go = sceneTrains[i];
                        if (go == null) continue;
                        FreeTrain ft = go.GetComponent<FreeTrain>();
                        if (ft == null) continue;
                        string src = !string.IsNullOrEmpty(ft.sourceName) ? ft.sourceName : ResolveBaseTrainName(go);
                        if (!string.IsNullOrEmpty(src))
                        {
                            SeedKnownWagonMetadata(ft.wagon, ft.wagon_tc, ft.Real_wagon_count, src, ft.texture_version, null);
                        }
                        if (!ft.base_train && ft.wagon != null && ft.Real_wagon_count > 0 && ft.wagon[0] != null)
                        {
                            sceneFreeInitialPos[ft] = ft.wagon[0].transform.position;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log("SeedSceneTrainsAndInitialPositions warning: " + ex.Message);
            }
        }

        private void CleanupClientDuplicateAddedTrains()
        {
            controls ctrl = controls.CTRL;
            Dictionary<string, FreeTrain> added = GetAddedTrains(ctrl);
            if (ctrl == null || added == null || added.Count == 0) return;

            MainTrain active = ctrl.train;
            if (active != null && !ownedTrains.Contains(active))
            {
                ownedTrains.Add(active);
            }

            Dictionary<int, TrainCollisionMain> tcDict =
                WagonTcDictField != null ? (WagonTcDictField.GetValue(ctrl) as Dictionary<int, TrainCollisionMain>) : null;
            PathAnalizer pa = PathAnalizer.PA;

            Dictionary<string, DummyTrain> addedAi =
                AddedAiTrainsField != null ? (AddedAiTrainsField.GetValue(ctrl) as Dictionary<string, DummyTrain>) : null;
            List<string> toRemove = new List<string>();
            foreach (KeyValuePair<string, FreeTrain> kv in added)
            {
                FreeTrain ft = kv.Value;
                if (ft == null)
                {
                    toRemove.Add(kv.Key);
                    continue;
                }
                if (ft.wagon != null && ft.Real_wagon_count > 0 && IsOwnedWagon(ft.wagon[0]))
                {
                    continue;
                }
                bool usedByAi = addedAi != null && addedAi.ContainsKey("D_" + kv.Key);
                if (!usedByAi && ft.wagon_tc != null)
                {
                    for (int w = 0; w < ft.Real_wagon_count && w < ft.wagon_tc.Length; w++)
                    {
                        if (ft.wagon_tc[w] != null && ft.wagon_tc[w].dt != null)
                        {
                            usedByAi = true;
                            break;
                        }
                    }
                }
                if (usedByAi)
                {
                    continue;
                }

                toRemove.Add(kv.Key);
                if (pa != null)
                {
                    ClearTrainIdFromPathAnalizer(pa, ft.train_id);
                }
                if (tcDict != null)
                {
                    try { ft.RemoveWagonsFromDictionary(ref tcDict); } catch { }
                }
                UnityEngine.Object.Destroy(ft.gameObject);
            }

            for (int i = 0; i < toRemove.Count; i++)
            {
                added.Remove(toRemove[i]);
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
            if (cachedCtrl != ctrl || cachedAddedTrains == null)
            {
                cachedCtrl = ctrl;
                cachedAddedTrains = AddedTrainsField.GetValue(ctrl) as Dictionary<string, FreeTrain>;
            }
            return cachedAddedTrains;
        }

        private static bool IsTrainAlive(MainTrain mt)
        {
            return mt != null && mt.gameObject.activeInHierarchy &&
                mt.wagon != null && mt.Real_wagon_count > 0 &&
                mt.wagon[0] != null && mt.wagon[0].gameObject.activeInHierarchy &&
                (mt.enabled || (mt.freetrainMirror != null && mt.freetrainMirror.enabled));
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
            if (ctrl != null && ctrl.freetrainpool != null)
            {
                for (int i = 0; i < ctrl.freetrainpool.Length; i++)
                {
                    if (IsFreeTrainAlive(ctrl.freetrainpool[i])) aliveCount++;
                }
            }
            if (Mode == LanMode.Host)
            {
                ScanDirtySceneFreeTrains(ctrl);
                foreach (FreeTrain ft in dirtySceneFreeTrains)
                {
                    if (IsFreeTrainAlive(ft)) aliveCount++;
                }
            }
            if (aliveCount != lastAliveTrackedCount) return true;
            return false;
        }

        private void ScanDirtySceneFreeTrains(controls ctrl)
        {
            if (Mode != LanMode.Host || ctrl == null) return;
            GameObject[] sceneTrains = GetSceneTrains(ctrl);
            if (sceneTrains == null) return;
            for (int i = 0; i < sceneTrains.Length; i++)
            {
                GameObject go = sceneTrains[i];
                if (go == null) continue;
                FreeTrain ft = go.GetComponent<FreeTrain>();
                if (ft == null || ft.base_train || ft.wagon == null || ft.Real_wagon_count <= 0) continue;
                if (dirtySceneFreeTrains.Contains(ft)) continue;

                MainTrain mt = ft.GetComponent<MainTrain>();
                if (mt != null && ownedTrains.Contains(mt)) continue;
                if (ft.wagon[0] != null && IsOwnedWagon(ft.wagon[0])) continue;

                Vector3 initPos;
                bool moved = ft.speed > 0.01f || ft.train_collided ||
                    (ft.wagon[0] != null && sceneFreeInitialPos.TryGetValue(ft, out initPos) &&
                     (ft.wagon[0].transform.position - initPos).sqrMagnitude > 0.25f);
                if (moved)
                {
                    dirtySceneFreeTrains.Add(ft);
                }
            }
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

        private void SyncParkedAndSpawnedTrains(controls ctrl, MainTrain activeTrain, bool includeStationary)
        {
            HashSet<byte> currentSlots = new HashSet<byte>();
            int aliveCount = 0;
            bool anyMoving = false;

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

                FreeTrain mirror = (!parked.enabled && parked.freetrainMirror != null && parked.freetrainMirror.enabled)
                    ? parked.freetrainMirror
                    : null;
                float spd = mirror != null ? mirror.speed : parked.speed;
                bool moving = spd > 0.01f;
                if (moving) anyMoving = true;

                if (includeStationary || moving)
                {
                    PlayerSnapshot parkedSnap = mirror != null
                        ? CaptureFreeTrainSnapshot(mirror, slot)
                        : CaptureTrainSnapshot(parked, slot);
                    if (parkedSnap != null) SendSnapshot(parkedSnap);
                }
            }

            Dictionary<string, FreeTrain> added = GetAddedTrains(ctrl);
            lastAddedTrainCount = added != null ? added.Count : 0;
            if (added != null)
            {
                foreach (FreeTrain ft in added.Values)
                {
                    SyncFreeTrainEntry(ft, 16, 63, includeStationary, currentSlots, ref aliveCount, ref anyMoving);
                }
            }

            if (ctrl != null && ctrl.freetrainpool != null)
            {
                for (int i = 0; i < ctrl.freetrainpool.Length; i++)
                {
                    SyncFreeTrainEntry(ctrl.freetrainpool[i], 16, 63, includeStationary, currentSlots, ref aliveCount, ref anyMoving);
                }
            }

            if (Mode == LanMode.Host)
            {
                ScanDirtySceneFreeTrains(ctrl);
                foreach (FreeTrain ft in dirtySceneFreeTrains)
                {
                    MainTrain mt = ft != null ? ft.GetComponent<MainTrain>() : null;
                    if (mt != null && ownedTrains.Contains(mt)) continue;
                    SyncFreeTrainEntry(ft, 64, 127, includeStationary, currentSlots, ref aliveCount, ref anyMoving);
                }
            }

            hasMovingParkedTrains = anyMoving;
            lastAliveTrackedCount = aliveCount;

            if (includeStationary)
            {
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
        }

        private void SyncFreeTrainEntry(
            FreeTrain ft,
            byte minSlot,
            byte maxSlot,
            bool includeStationary,
            HashSet<byte> currentSlots,
            ref int aliveCount,
            ref bool anyMoving)
        {
            if (!IsFreeTrainAlive(ft))
            {
                if (ft != null) assignedSlots.Remove(ft);
                return;
            }
            aliveCount++;

            string ftSrc = (!string.IsNullOrEmpty(ft.sourceName) && !GhostTrain.IsRuntimePoolOrGenericTrainName(ft.sourceName))
                ? ft.sourceName
                : ResolveBaseTrainName(ft.gameObject);
            SeedKnownWagonMetadata(ft.wagon, ft.wagon_tc, ft.Real_wagon_count, ftSrc, ft.texture_version, null);

            if (IsOwnedWagon(ft.wagon[0]))
            {
                assignedSlots.Remove(ft);
                return;
            }

            byte slot = GetOrAssignSlot(ft, minSlot, maxSlot);
            if (slot == 0) return;
            currentSlots.Add(slot);

            bool moving = ft.speed > 0.01f;
            if (moving) anyMoving = true;

            if (includeStationary || moving)
            {
                PlayerSnapshot snap = CaptureFreeTrainSnapshot(ft, slot);
                if (snap != null) SendSnapshot(snap);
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

        private static bool IsFreeTrainSwitchable(FreeTrain ft)
        {
            if (ft == null || !ft.enabled || ft.train_collided || ft.speed > 0.3f ||
                ft.freetrain_move_to_right_distance_running)
            {
                return false;
            }
            MainTrain mt = ft.GetComponent<MainTrain>();
            if (mt != null && !mt.train_disabled)
            {
                return true;
            }
            if (ft.wagon_tc != null)
            {
                int count = Mathf.Min(ft.Real_wagon_count, ft.wagon_tc.Length);
                for (int i = 0; i < count; i++)
                {
                    TrainCollisionMain tc = ft.wagon_tc[i];
                    if (tc != null && tc.is_mt_train && tc.mt_this_train != null && !tc.mt_this_train.train_disabled)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static string ResolveBaseTrainName(UnityEngine.Object trainObj)
        {
            if (trainObj == null) return "";
            string clean = GhostTrain.CleanVisualName(trainObj.name);
            int customIdx = clean.IndexOf("_custom_", StringComparison.Ordinal);
            if (customIdx > 0) clean = clean.Substring(0, customIdx);
            if (GhostTrain.IsRuntimePoolOrGenericTrainName(clean))
            {
                return "";
            }
            return clean;
        }

        private static string ResolveTrainPrefabName(MainTrain mt, FreeTrain ft)
        {
            if (ft != null && !string.IsNullOrEmpty(ft.sourceName) && !GhostTrain.IsRuntimePoolOrGenericTrainName(ft.sourceName))
            {
                return ResolveCleanPrefabString(ft.sourceName);
            }
            if (mt != null)
            {
                string mtName = ResolveBaseTrainName(mt.gameObject);
                if (!string.IsNullOrEmpty(mtName)) return mtName;
                if (mt.base_train && ObjectsGenerator.OG != null && !string.IsNullOrEmpty(ObjectsGenerator.OG.Main_train_name))
                {
                    return ObjectsGenerator.OG.Main_train_name;
                }
            }
            if (ft != null)
            {
                string ftName = ResolveBaseTrainName(ft.gameObject);
                if (!string.IsNullOrEmpty(ftName)) return ftName;
                if (ft.base_train && ObjectsGenerator.OG != null && !string.IsNullOrEmpty(ObjectsGenerator.OG.Main_train_name))
                {
                    return ObjectsGenerator.OG.Main_train_name;
                }
            }
            return "";
        }

        private static string ResolveCleanPrefabString(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string clean = GhostTrain.CleanVisualName(raw);
            int customIdx = clean.IndexOf("_custom_", StringComparison.Ordinal);
            if (customIdx > 0) clean = clean.Substring(0, customIdx);
            return GhostTrain.IsRuntimePoolOrGenericTrainName(clean) ? "" : clean;
        }

        private void SeedKnownWagonMetadata(
            Rigidbody[] bodies,
            TrainCollisionMain[] tcs,
            int realCount,
            string fallbackSource,
            int fallbackTexVersion,
            MainTrain ownerMt)
        {
            if (bodies == null || realCount <= 0) return;
            int max = Mathf.Min(realCount, bodies.Length);
            string cleanFallback = ResolveCleanPrefabString(fallbackSource);

            for (int i = 0; i < max; i++)
            {
                Rigidbody rb = bodies[i];
                if (rb == null) continue;
                TrainCollisionMain tc = (tcs != null && i < tcs.Length) ? tcs[i] : rb.GetComponent<TrainCollisionMain>();

                if (!knownWagonSource.ContainsKey(rb))
                {
                    string wagonSrc = "";
                    if (tc != null && tc.is_mt_train && tc.mt_this_train != null)
                    {
                        wagonSrc = ResolveTrainPrefabName(tc.mt_this_train, tc.mt_this_train.freetrainMirror);
                    }
                    if (string.IsNullOrEmpty(wagonSrc) && tc != null && tc.ft != null && !string.IsNullOrEmpty(tc.ft.sourceName))
                    {
                        wagonSrc = ResolveCleanPrefabString(tc.ft.sourceName);
                    }
                    if (string.IsNullOrEmpty(wagonSrc) && (ownerMt == null || tc == null || !tc.is_mt_train || tc.mt_this_train == ownerMt))
                    {
                        wagonSrc = cleanFallback;
                    }
                    if (!string.IsNullOrEmpty(wagonSrc))
                    {
                        knownWagonSource[rb] = wagonSrc;
                    }
                }

                int texVer = 0;
                if (tc != null && tc.force_texture_version >= 0) texVer = tc.force_texture_version;
                else if (tc != null && tc.is_mt_train && tc.mt_this_train != null && tc.mt_this_train.texture_version != 0) texVer = tc.mt_this_train.texture_version;
                else if (tc != null && tc.ft != null && tc.ft.texture_version != 0) texVer = tc.ft.texture_version;
                else if (ownerMt == null || tc == null || !tc.is_mt_train || tc.mt_this_train == ownerMt) texVer = fallbackTexVersion;

                if (texVer != 0 && !knownWagonTexVersion.ContainsKey(rb))
                {
                    knownWagonTexVersion[rb] = texVer;
                }
            }
        }

        private PlayerSnapshot CaptureFreeTrainSnapshot(FreeTrain ft, byte trainSlot)
        {
            if (ft == null || ft.wagon == null || ft.Real_wagon_count <= 0) return null;

            MainTrain mirrorMt = ft.GetComponent<MainTrain>();
            string trainName = ResolveTrainPrefabName(mirrorMt, ft);
            SeedKnownWagonMetadata(ft.wagon, ft.wagon_tc, ft.Real_wagon_count, trainName, ft.texture_version, null);

            if (string.IsNullOrEmpty(trainName) && ft.wagon_tc != null && ft.wagon_tc.Length > 0)
            {
                trainName = ResolveWagonSourceName(ft.wagon[0], ft.wagon_tc[0]);
            }

            List<WagonTransform> wagons;
            List<string> visualNames;
            List<byte> doorAnims;
            List<sbyte> doorSides;
            BuildWagonsAndDescriptors(ft.wagon, ft.wagon_tc, ft.Real_wagon_count, null, ft, ft.texture_version, null,
                out wagons, out visualNames, out doorAnims, out doorSides);
            if (wagons.Count == 0) return null;

            float doorAnim = ft.door_anim;
            for (int i = 0; i < doorAnims.Count; i++)
            {
                float wAnim = doorAnims[i] / 255f;
                if (wAnim > doorAnim) doorAnim = wAnim;
            }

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
                Switchable = trainSlot >= 1 && IsFreeTrainSwitchable(ft),
                DoorAnim = doorAnim,
                StationSide = (sbyte)Mathf.Clamp(ft.station_side_cur, -1, 1),
                TrainName = trainName,
                WagonVisualNames = visualNames.ToArray(),
                WagonDoorAnims = doorAnims.ToArray(),
                WagonDoorSides = doorSides.ToArray(),
                Wagons = wagons.ToArray()
            };
        }

        private PlayerSnapshot CaptureTrainSnapshot(MainTrain train, byte trainSlot)
        {
            if (train == null || train.wagon == null || train.Real_wagon_count <= 0) return null;

            string baseTrainName = ResolveTrainPrefabName(train, train.freetrainMirror);
            SeedKnownWagonMetadata(train.wagon, train.wagon_tc, train.Real_wagon_count, baseTrainName, train.texture_version, train);

            List<WagonTransform> wagons;
            List<string> visualNames;
            List<byte> doorAnims;
            List<sbyte> doorSides;
            BuildWagonsAndDescriptors(train.wagon, train.wagon_tc, train.Real_wagon_count, train, null, train.texture_version, null,
                out wagons, out visualNames, out doorAnims, out doorSides);
            if (wagons.Count == 0) return null;

            string trainName = "";
            if (train.wagon_tc != null && train.wagon_tc.Length > 0)
            {
                trainName = ResolveWagonSourceName(train.wagon[0], train.wagon_tc[0]);
            }
            if (string.IsNullOrEmpty(trainName))
            {
                trainName = baseTrainName;
            }

            float doorAnim = train.door_anim;
            for (int i = 0; i < doorAnims.Count; i++)
            {
                float wAnim = doorAnims[i] / 255f;
                if (wAnim > doorAnim) doorAnim = wAnim;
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
                Switchable = trainSlot >= 1 && !train.train_collided && train.speed <= 0.3f && !train.train_disabled,
                DoorAnim = doorAnim,
                StationSide = (sbyte)Mathf.Clamp(train.station_side_cur, -1, 1),
                TrainName = trainName,
                WagonVisualNames = visualNames.ToArray(),
                WagonDoorAnims = doorAnims.ToArray(),
                WagonDoorSides = doorSides.ToArray(),
                Wagons = wagons.ToArray()
            };
        }

        private void BuildWagonsAndDescriptors(
            Rigidbody[] bodies,
            TrainCollisionMain[] tcs,
            int realCount,
            MainTrain mainTrain,
            FreeTrain freeTrain,
            int defaultTexVersion,
            string fixedSourceName,
            out List<WagonTransform> wagons,
            out List<string> visualNames,
            out List<byte> doorAnims,
            out List<sbyte> doorSides)
        {
            int max = Mathf.Min(realCount, bodies.Length);
            wagons = new List<WagonTransform>(max);
            visualNames = new List<string>(max);
            doorAnims = new List<byte>(max);
            doorSides = new List<sbyte>(max);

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
                visualNames.Add(GetOrBuildWagonDescriptor(body, visual, texVersion, source));

                float wDoorAnim = 0f;
                int wDoorSide = 0;
                if (tc != null && tc.allow_door_open)
                {
                    wDoorAnim = tc.door_anim;
                    wDoorSide = tc.station_side_cur;
                    if (freeTrain != null && freeTrain.allow_train_door_open && wDoorAnim <= 0.0001f && freeTrain.door_anim > 0.0001f)
                    {
                        wDoorAnim = freeTrain.door_anim;
                        wDoorSide = freeTrain.station_side_cur * tc.reversed_int * (freeTrain.reversed ? -1 : 1);
                    }
                }
                else if (freeTrain != null && freeTrain.allow_train_door_open)
                {
                    wDoorAnim = freeTrain.door_anim;
                    wDoorSide = freeTrain.station_side_cur * (tc != null ? tc.reversed_int : 1) * (freeTrain.reversed ? -1 : 1);
                }

                doorAnims.Add((byte)Mathf.Clamp(Mathf.RoundToInt(wDoorAnim * 255f), 0, 255));
                doorSides.Add((sbyte)Mathf.Clamp(wDoorSide, -1, 1));
            }
        }

        public string GetOrBuildWagonDescriptor(Rigidbody body, Transform visual, int texVersion, string source)
        {
            if (body == null) return GhostTrain.BuildWagonDescriptor(null, visual, texVersion, source);
            int id = body.GetInstanceID();
            string cachedDesc;
            int cachedTex;
            string cachedSrc;
            if (cachedWagonDescriptors.TryGetValue(id, out cachedDesc) &&
                cachedWagonDescriptorTexVer.TryGetValue(id, out cachedTex) && cachedTex == texVersion &&
                cachedWagonDescriptorSource.TryGetValue(id, out cachedSrc) && string.Equals(cachedSrc, source ?? "", StringComparison.Ordinal))
            {
                return cachedDesc;
            }

            string desc = GhostTrain.BuildWagonDescriptor(body, visual, texVersion, source);
            cachedWagonDescriptors[id] = desc;
            cachedWagonDescriptorTexVer[id] = texVersion;
            cachedWagonDescriptorSource[id] = source ?? "";
            return desc;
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
                string ftSrc = ResolveCleanPrefabString(tc.ft.sourceName);
                if (!string.IsNullOrEmpty(ftSrc)) return ftSrc;
            }
            if (tc != null && tc.is_mt_train && tc.mt_this_train != null)
            {
                string mtSrc = ResolveTrainPrefabName(tc.mt_this_train, tc.mt_this_train.freetrainMirror);
                if (!string.IsNullOrEmpty(mtSrc)) return mtSrc;
            }
            if (body != null)
            {
                FreeTrain parentFt = body.GetComponentInParent<FreeTrain>(true);
                if (parentFt != null)
                {
                    string pSrc = !string.IsNullOrEmpty(parentFt.sourceName)
                        ? ResolveCleanPrefabString(parentFt.sourceName)
                        : ResolveBaseTrainName(parentFt.gameObject);
                    if (!string.IsNullOrEmpty(pSrc)) return pSrc;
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
                        s.Disconnect(ev.PlayerId, true);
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
                            s.Disconnect(playerId, true);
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

                        if (levelReady)
                        {
                            if (!player.SaveSent) SendSaveTo(player);
                            if (aiSync != null)
                            {
                                List<AiSpawnData> dynSpawns = aiSync.GetAllDynamicSpawns();
                                if (dynSpawns != null)
                                {
                                    for (int d = 0; d < dynSpawns.Count; d++)
                                    {
                                        s.Send(playerId, Protocol.AiSpawn(dynSpawns[d]));
                                    }
                                }
                            }
                        }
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

                        TryHideUntouchedSceneDuplicate(snapshot);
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
                    case Protocol.MsgCollision:
                    {
                        int targetPlayerId = reader.ReadInt32();
                        byte targetSlot = reader.ReadByte();
                        ushort targetWagonIdx = reader.ReadUInt16();
                        Vector3 impactPt = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        if (targetPlayerId == 0)
                        {
                            HandleIncomingCollision(targetSlot, targetWagonIdx, impactPt);
                        }
                        else
                        {
                            s.Send(targetPlayerId, Protocol.Collision(targetPlayerId, targetSlot, targetWagonIdx, impactPt));
                        }
                        break;
                    }
                    case Protocol.MsgAiCollision:
                    {
                        string aiName = reader.ReadString();
                        ushort wagonIndex = reader.ReadUInt16();
                        HandleIncomingAiCollision(aiName, wagonIndex);
                        break;
                    }
                    case Protocol.MsgSwitchToggle:
                    {
                        ushort swIdx = reader.ReadUInt16();
                        byte swState = reader.ReadByte();
                        ApplySwitchOnHost(swIdx, swState, playerId);
                        break;
                    }
                    case Protocol.MsgClaimTrain:
                    {
                        reader.ReadInt32(); // untrusted requesterId
                        int targetOwnerId = reader.ReadInt32();
                        byte targetSlot = reader.ReadByte();
                        if (targetOwnerId == 0)
                        {
                            HandleClaimTrain(playerId, targetSlot);
                        }
                        else
                        {
                            s.Send(targetOwnerId, Protocol.ClaimTrain(playerId, targetOwnerId, targetSlot));
                        }
                        break;
                    }
                    case Protocol.MsgTransferTrain:
                    {
                        TrainTransferData transfer = Protocol.ParseTransferTrain(reader);
                        transfer.SourceOwnerId = playerId;
                        if (transfer.TargetPlayerId == 0)
                        {
                            HandleTransferTrain(transfer);
                        }
                        else
                        {
                            s.Send(transfer.TargetPlayerId, Protocol.TransferTrain(transfer));
                        }
                        break;
                    }
                    case Protocol.MsgCreateAi:
                    {
                        int stationType;
                        TrainTransferData createData = Protocol.ParseCreateAi(reader, out stationType);
                        HandleCreateAiOnHost(playerId, stationType, createData);
                        break;
                    }
                    case Protocol.MsgHorn:
                    {
                        HornEventData horn = Protocol.ParseHorn(reader);
                        horn.PlayerId = playerId;
                        horn.AiName = "";
                        BroadcastToReady(Protocol.Horn(horn), playerId);
                        PlayRemoteHorn(horn);
                        break;
                    }
                    case Protocol.MsgRecoverTrain:
                    {
                        int targetPlayerId, recCur, recInc, recPpCur;
                        byte targetSlot;
                        Vector3 recPos, recPosRev;
                        int[] recPp, recPpInc;
                        Protocol.ParseRecoverTrain(reader, out targetPlayerId, out targetSlot, out recCur, out recInc, out recPos, out recPosRev, out recPpCur, out recPp, out recPpInc);
                        if (targetPlayerId == 0)
                        {
                            HandleIncomingRecoverTrain(targetSlot, recCur, recInc, recPos, recPosRev, recPpCur, recPp, recPpInc);
                        }
                        else
                        {
                            s.Send(targetPlayerId, Protocol.RecoverTrain(targetPlayerId, targetSlot, recCur, recInc, recPos, recPosRev, recPpCur, recPp, recPpInc));
                        }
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

                        TryHideUntouchedSceneDuplicate(snapshot);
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
                    case Protocol.MsgCollision:
                    {
                        int targetPlayerId = reader.ReadInt32();
                        byte targetSlot = reader.ReadByte();
                        ushort targetWagonIdx = reader.ReadUInt16();
                        Vector3 impactPt = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        if (targetPlayerId == LocalPlayerId)
                        {
                            HandleIncomingCollision(targetSlot, targetWagonIdx, impactPt);
                        }
                        break;
                    }
                    case Protocol.MsgSwitchSync:
                    {
                        int count = reader.ReadUInt16();
                        List<KeyValuePair<ushort, byte>> changes = new List<KeyValuePair<ushort, byte>>(count);
                        for (int i = 0; i < count; i++)
                        {
                            ushort swIdx = reader.ReadUInt16();
                            byte swState = reader.ReadByte();
                            changes.Add(new KeyValuePair<ushort, byte>(swIdx, swState));
                        }
                        ApplySwitchChangesOnClient(changes);
                        break;
                    }
                    case Protocol.MsgClaimTrain:
                    {
                        int requesterId = reader.ReadInt32();
                        int targetOwnerId = reader.ReadInt32();
                        byte targetSlot = reader.ReadByte();
                        if (targetOwnerId == LocalPlayerId)
                        {
                            HandleClaimTrain(requesterId, targetSlot);
                        }
                        break;
                    }
                    case Protocol.MsgTransferTrain:
                    {
                        TrainTransferData transfer = Protocol.ParseTransferTrain(reader);
                        if (transfer.TargetPlayerId == LocalPlayerId)
                        {
                            HandleTransferTrain(transfer);
                        }
                        break;
                    }
                    case Protocol.MsgAiSpawn:
                    {
                        AiSpawnData aiSpawn = Protocol.ParseAiSpawn(reader);
                        if (aiSync != null)
                        {
                            aiSync.SpawnDynamicAi(aiSpawn, ghosts != null ? ghosts.Template : null);
                        }
                        break;
                    }
                    case Protocol.MsgHorn:
                    {
                        HornEventData horn = Protocol.ParseHorn(reader);
                        if (horn.PlayerId != LocalPlayerId)
                        {
                            PlayRemoteHorn(horn);
                        }
                        break;
                    }
                    case Protocol.MsgRecoverTrain:
                    {
                        int targetPlayerId, recCur, recInc, recPpCur;
                        byte targetSlot;
                        Vector3 recPos, recPosRev;
                        int[] recPp, recPpInc;
                        Protocol.ParseRecoverTrain(reader, out targetPlayerId, out targetSlot, out recCur, out recInc, out recPos, out recPosRev, out recPpCur, out recPp, out recPpInc);
                        if (targetPlayerId == LocalPlayerId)
                        {
                            HandleIncomingRecoverTrain(targetSlot, recCur, recInc, recPos, recPosRev, recPpCur, recPp, recPpInc);
                        }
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
            string json = SaveSync.BuildJson(out level, out error);
            if (json == null)
            {
                SetStatus("Не удалось собрать мир: " + error);
                server.Send(player.Id, Protocol.Error("Хост не смог собрать мир: " + error));
                return;
            }

            player.SaveSent = true;
            int targetId = player.Id;
            string targetName = player.Name;
            NetServer targetServer = server;
            SetStatus("Подготовка мира для " + targetName + "...");

            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    byte[] compressed = SaveSync.CompressJson(json);
                    if (targetServer != null && targetServer.Running)
                    {
                        targetServer.Send(targetId, Protocol.Save(compressed));
                        mainThreadQueue.Enqueue(() => SetStatus("Мир отправлен игроку " + targetName));
                    }
                }
                catch (Exception ex)
                {
                    mainThreadQueue.Enqueue(() =>
                    {
                        SetStatus("Ошибка сжатия мира для " + targetName + ": " + ex.Message);
                        if (targetServer != null && targetServer.Running)
                        {
                            targetServer.Send(targetId, Protocol.Error("Хост не смог сжать мир: " + ex.Message));
                        }
                    });
                }
            });
        }

        private void BroadcastToReady(byte[] message, int exceptId)
        {
            if (server == null || message == null) return;
            byte[] frame = Protocol.Frame(message);
            for (int i = 0; i < Players.Count; i++)
            {
                LanPlayer player = Players[i];
                if (player.IsHost || player.Id == exceptId || !player.Ready) continue;
                server.SendFrame(player.Id, frame);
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
                    if (player.IsHost || !player.HelloReceived) continue;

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

        // ------------------------------------------------------------------ gameplay sync (collisions, switches, train transfer)

        public void ReportGhostCollision(int targetPlayerId, byte targetSlot, ushort targetWagonIndex, Vector3 impactPoint)
        {
            if (!IsConnected || targetPlayerId < 0 || targetPlayerId == LocalPlayerId) return;

            if (Mode == LanMode.Host && server != null)
            {
                server.Send(targetPlayerId, Protocol.Collision(targetPlayerId, targetSlot, targetWagonIndex, impactPoint));
            }
            else if (Mode == LanMode.Client && client != null)
            {
                client.Send(Protocol.Collision(targetPlayerId, targetSlot, targetWagonIndex, impactPoint));
            }
        }

        public void ReportAiCollision(TrainCollisionMain aiTc)
        {
            if (!IsConnected || aiTc == null || aiTc.dt == null) return;
            if (Mode == LanMode.Host)
            {
                if (!aiTc.collided && aiTc.dt.wagon_collided != null &&
                    aiTc.index >= 0 && aiTc.index < aiTc.dt.wagon_collided.Length &&
                    !aiTc.dt.wagon_collided[aiTc.index])
                {
                    aiTc.ForceCollideDummy();
                }
            }
            else if (Mode == LanMode.Client && client != null && !string.IsNullOrEmpty(aiTc.dt.name))
            {
                client.Send(Protocol.AiCollision(aiTc.dt.name, (ushort)Mathf.Max(0, aiTc.index)));
            }
        }

        private void TryHideUntouchedSceneDuplicate(PlayerSnapshot snapshot)
        {
            if (snapshot == null || string.IsNullOrEmpty(snapshot.TrainName) || snapshot.Wagons == null || snapshot.Wagons.Length == 0)
            {
                return;
            }
            controls ctrl = controls.CTRL;
            GameObject[] sceneTrains = GetSceneTrains(ctrl);
            if (sceneTrains == null) return;

            Vector3 snapHead = snapshot.Wagons[0].Position;
            Vector3 snapTail = snapshot.Wagons[snapshot.Wagons.Length - 1].Position;

            for (int i = 0; i < sceneTrains.Length; i++)
            {
                GameObject go = sceneTrains[i];
                if (go == null) continue;
                FreeTrain ft = go.GetComponent<FreeTrain>();
                if (ft == null || ft.base_train || !ft.enabled || hiddenSceneFreeTrains.Contains(ft)) continue;
                if (ft.wagon == null || ft.Real_wagon_count != snapshot.Wagons.Length) continue;
                if (ft.wagon[0] != null && IsOwnedWagon(ft.wagon[0])) continue;

                string src = ResolveTrainPrefabName(ft.GetComponent<MainTrain>(), ft);
                if (!string.Equals(src, snapshot.TrainName, StringComparison.Ordinal)) continue;

                // Match by position proximity (within 8m of head or tail) so only the exact claimed depot/scene train is hidden.
                Vector3 localHead = ft.wagon[0] != null ? ft.wagon[0].transform.position : Vector3.zero;
                Rigidbody lastRb = ft.wagon[ft.Real_wagon_count - 1];
                Vector3 localTail = lastRb != null ? lastRb.transform.position : localHead;
                bool nearMatch =
                    (localHead - snapHead).sqrMagnitude < 64f ||
                    (localHead - snapTail).sqrMagnitude < 64f ||
                    (localTail - snapHead).sqrMagnitude < 64f;
                if (!nearMatch) continue;

                hiddenSceneFreeTrains.Add(ft);
                dirtySceneFreeTrains.Remove(ft);
                PathAnalizer pa = PathAnalizer.PA;
                if (pa != null) ClearTrainIdFromPathAnalizer(pa, ft.train_id);
                Dictionary<int, TrainCollisionMain> tcDict =
                    WagonTcDictField != null ? (WagonTcDictField.GetValue(ctrl) as Dictionary<int, TrainCollisionMain>) : null;
                if (tcDict != null)
                {
                    try { ft.RemoveWagonsFromDictionary(ref tcDict); } catch { }
                }
                ft.Hide_Train();
                return;
            }
        }

        private void HandleIncomingCollision(byte slot, ushort wagonIndex, Vector3 impactPoint)
        {
            controls ctrl = controls.CTRL;
            if (ctrl == null) return;

            TrainCollisionMain[] tcs = null;
            int realCount = 0;

            if (slot == 0)
            {
                if (ctrl.train != null)
                {
                    tcs = ctrl.train.wagon_tc;
                    realCount = ctrl.train.Real_wagon_count;
                }
            }
            else
            {
                UnityEngine.Object obj = FindAssignedObjectBySlot(slot);
                MainTrain mt = obj as MainTrain;
                FreeTrain ft = obj as FreeTrain;
                if (mt != null)
                {
                    if (!mt.enabled && mt.freetrainMirror != null && mt.freetrainMirror.enabled)
                    {
                        tcs = mt.freetrainMirror.wagon_tc;
                        realCount = mt.freetrainMirror.Real_wagon_count;
                    }
                    else
                    {
                        tcs = mt.wagon_tc;
                        realCount = mt.Real_wagon_count;
                    }
                }
                else if (ft != null)
                {
                    tcs = ft.wagon_tc;
                    realCount = ft.Real_wagon_count;
                }
            }

            const float maxImpactSqDist = 900f; // 30m tolerance so delayed packets don't derail a newly switched train
            TrainCollisionMain targetTc = PickValidCollisionWagon(tcs, realCount, wagonIndex, impactPoint, maxImpactSqDist);
            if (targetTc == null && slot == 0)
            {
                // Player may have just switched off the hit train into ownedTrains before MsgCollision arrived.
                for (int i = 0; i < ownedTrains.Count && targetTc == null; i++)
                {
                    MainTrain parked = ownedTrains[i];
                    if (parked == null || parked == ctrl.train) continue;
                    bool mirrorActive = !parked.enabled && parked.freetrainMirror != null && parked.freetrainMirror.enabled;
                    TrainCollisionMain[] pTcs = mirrorActive ? parked.freetrainMirror.wagon_tc : parked.wagon_tc;
                    int pCount = mirrorActive ? parked.freetrainMirror.Real_wagon_count : parked.Real_wagon_count;
                    targetTc = PickValidCollisionWagon(pTcs, pCount, wagonIndex, impactPoint, maxImpactSqDist);
                }
            }
            if (targetTc == null || targetTc.collided) return;

            LanPatches.ForceDerailLocalWagonAtPoint(targetTc, impactPoint);
        }

        private static TrainCollisionMain PickValidCollisionWagon(
            TrainCollisionMain[] tcs,
            int realCount,
            ushort wagonIndex,
            Vector3 impactPoint,
            float maxImpactSqDist)
        {
            if (tcs == null || realCount <= 0) return null;
            int idx = Mathf.Clamp(wagonIndex, 0, Mathf.Min(realCount, tcs.Length) - 1);
            TrainCollisionMain tc = tcs[idx];
            if (tc == null) return null;
            if ((tc.transform.position - impactPoint).sqrMagnitude <= maxImpactSqDist)
            {
                return tc;
            }
            return null;
        }

        private void HandleIncomingAiCollision(string aiName, ushort wagonIndex)
        {
            if (Mode != LanMode.Host || string.IsNullOrEmpty(aiName)) return;
            DummyTrain[] all = UnityEngine.Object.FindObjectsOfType<DummyTrain>(true);
            for (int i = 0; i < all.Length; i++)
            {
                DummyTrain dt = all[i];
                if (dt == null || !string.Equals(dt.name, aiName, StringComparison.Ordinal)) continue;
                if (dt.wagon_tc == null || dt.Real_wagon_count <= 0) return;
                int idx = Mathf.Clamp(wagonIndex, 0, Mathf.Min(dt.Real_wagon_count, dt.wagon_tc.Length) - 1);
                TrainCollisionMain tc = dt.wagon_tc[idx];
                if (tc != null && !tc.collided)
                {
                    tc.ForceCollideDummy();
                }
                return;
            }
        }

        private static byte[] GetSwitchStates(PathAnalizer pa)
        {
            if (pa == null || SwitchStateField == null) return null;
            return SwitchStateField.GetValue(pa) as byte[];
        }

        private void InitSwitchSnapshotHost()
        {
            PathAnalizer pa = PathAnalizer.PA;
            byte[] states = GetSwitchStates(pa);
            if (states == null)
            {
                lastSwitchStates = null;
                return;
            }
            lastSwitchStates = new byte[states.Length];
            Buffer.BlockCopy(states, 0, lastSwitchStates, 0, states.Length);
        }

        private void SyncSwitchesHost()
        {
            PathAnalizer pa = PathAnalizer.PA;
            byte[] states = GetSwitchStates(pa);
            if (states == null) return;
            if (lastSwitchStates == null || lastSwitchStates.Length != states.Length)
            {
                InitSwitchSnapshotHost();
                return;
            }

            List<KeyValuePair<ushort, byte>> changes = null;
            for (int i = 0; i < states.Length; i++)
            {
                if (states[i] != lastSwitchStates[i])
                {
                    lastSwitchStates[i] = states[i];
                    if (changes == null) changes = new List<KeyValuePair<ushort, byte>>();
                    changes.Add(new KeyValuePair<ushort, byte>((ushort)i, states[i]));
                }
            }

            if (changes != null && changes.Count > 0)
            {
                BroadcastToReady(Protocol.SwitchSync(changes), -1);
            }
        }

        public void NotifyLocalSwitchChanged(int switchNum)
        {
            if (!IsConnected || !levelReady) return;
            PathAnalizer pa = PathAnalizer.PA;
            byte[] states = GetSwitchStates(pa);
            if (states == null || switchNum < 0 || switchNum >= states.Length) return;

            byte state = states[switchNum];
            if (Mode == LanMode.Host)
            {
                if (lastSwitchStates != null && switchNum < lastSwitchStates.Length)
                {
                    lastSwitchStates[switchNum] = state;
                }
                List<KeyValuePair<ushort, byte>> changes = new List<KeyValuePair<ushort, byte>>(1)
                {
                    new KeyValuePair<ushort, byte>((ushort)switchNum, state)
                };
                BroadcastToReady(Protocol.SwitchSync(changes), -1);
            }
            else if (Mode == LanMode.Client && client != null)
            {
                client.Send(Protocol.SwitchToggle((ushort)switchNum, state));
            }
        }

        private void ApplySwitchOnHost(ushort switchIdx, byte state, int senderId)
        {
            PathAnalizer pa = PathAnalizer.PA;
            byte[] states = GetSwitchStates(pa);
            if (states == null || switchIdx >= states.Length) return;
            if (state > 1) return;

            pa.switch_switch_to_state(switchIdx, state, senderId);
            if (switchIdx == pa.switch_num)
            {
                if (pa.switch_info != null && pa.switch_info.Length > 0) pa.switch_info[0] = state;
                if (HighlightPathMethod != null) { try { HighlightPathMethod.Invoke(pa, null); } catch { } }
            }
            if (lastSwitchStates != null && switchIdx < lastSwitchStates.Length)
            {
                lastSwitchStates[switchIdx] = states[switchIdx];
            }

            List<KeyValuePair<ushort, byte>> changes = new List<KeyValuePair<ushort, byte>>(1)
            {
                new KeyValuePair<ushort, byte>(switchIdx, states[switchIdx])
            };
            BroadcastToReady(Protocol.SwitchSync(changes), senderId);
        }

        private void ApplySwitchChangesOnClient(List<KeyValuePair<ushort, byte>> changes)
        {
            PathAnalizer pa = PathAnalizer.PA;
            byte[] states = GetSwitchStates(pa);
            if (states == null || changes == null) return;

            for (int i = 0; i < changes.Count; i++)
            {
                ushort idx = changes[i].Key;
                byte state = changes[i].Value;
                if (idx >= states.Length || state > 1) continue;

                pa.switch_switch_to_state(idx, state, 0);
                if (idx == pa.switch_num)
                {
                    if (pa.switch_info != null && pa.switch_info.Length > 0) pa.switch_info[0] = state;
                    if (HighlightPathMethod != null) { try { HighlightPathMethod.Invoke(pa, null); } catch { } }
                }
            }
        }

        private bool remoteRecoveryRunning;

        public void TryRecoverGhostWithCrane(int targetPlayerId, byte targetSlot)
        {
            if (!IsConnected || !levelReady || targetPlayerId < 0 || targetPlayerId == LocalPlayerId) return;
            if (remoteRecoveryRunning) return;

            controls ctrl = controls.CTRL;
            MainTrain craneTrain = ctrl != null ? ctrl.train : null;
            if (craneTrain == null || craneTrain.train_collided || !craneTrain.contains_repair_wagon) return;
            if (craneTrain.speed > 0.3f)
            {
                SetStatus("Остановите восстановительный поезд перед подъёмом.");
                return;
            }

            GhostTrain ghost;
            if (ghosts == null || !ghosts.TryGetGhost(targetPlayerId, targetSlot, out ghost) || !ghost.Collided)
            {
                return;
            }

            // Require crane to be reasonably close (< 120m) so recovery feels grounded.
            Vector3 headPos;
            Quaternion headRot;
            if (ghost.TryGetHeadTransform(out headPos, out headRot) &&
                (headPos - craneTrain.pos).sqrMagnitude > 120f * 120f)
            {
                SetStatus("Подъедьте ближе восстановительным поездом (до 120 м).");
                return;
            }

            StartCoroutine(RunRemoteRecoveryCoroutine(targetPlayerId, targetSlot));
        }

        private System.Collections.IEnumerator RunRemoteRecoveryCoroutine(int targetPlayerId, byte targetSlot)
        {
            remoteRecoveryRunning = true;
            controls ctrl = controls.CTRL;
            MainTrain crane = ctrl != null ? ctrl.train : null;
            if (ctrl == null || crane == null || crane.train_collided)
            {
                remoteRecoveryRunning = false;
                yield break;
            }

            AudioManager am = AudioManagerField != null ? (AudioManagerField.GetValue(ctrl) as AudioManager) : AudioManager.AM;
            if (am != null)
            {
                try { am.Play_UI_Sound_Unpaused(am.menu_click); } catch { }
            }

            try { ctrl.recover_slider_control(0f, true); } catch { }
            float elapsed = 0f;
            const float duration = 1.4f;
            float nextSoundAt = 0f;
            while (elapsed < duration)
            {
                if (ctrl == null || ctrl.train == null || ctrl.train != crane || crane.train_collided)
                {
                    try { ctrl.recover_slider_control(0f, false); } catch { }
                    remoteRecoveryRunning = false;
                    yield break;
                }
                if (elapsed >= nextSoundAt && am != null)
                {
                    nextSoundAt = elapsed + 0.55f;
                    try { am.Play_Positional_Sound(am.repair, crane.pos, am.max_main_sound_distance, 0.6f); } catch { }
                }
                elapsed += Time.deltaTime;
                try { ctrl.recover_slider_control(Mathf.Clamp01(elapsed / duration), true); } catch { }
                yield return null;
            }

            try { ctrl.recover_slider_control(1f, true); } catch { }
            try { ctrl.recover_slider_control_hide_invoke(); } catch { }

            int[] ppCopy = crane.points_passed != null ? (int[])crane.points_passed.Clone() : new int[0];
            int[] ppiCopy = crane.points_passed_increment != null ? (int[])crane.points_passed_increment.Clone() : new int[0];
            byte[] msg = Protocol.RecoverTrain(
                targetPlayerId,
                targetSlot,
                crane.cur,
                crane.increment,
                crane.pos,
                crane.pos_for_reverse,
                crane.points_passed_cur,
                ppCopy,
                ppiCopy);

            if (Mode == LanMode.Host && server != null)
            {
                server.Send(targetPlayerId, msg);
            }
            else if (Mode == LanMode.Client && client != null)
            {
                client.Send(msg);
            }

            SetStatus("Состав игрока поставлен на рельсы.");
            remoteRecoveryRunning = false;
        }

        private void HandleIncomingRecoverTrain(
            byte slot,
            int craneCur,
            int craneIncrement,
            Vector3 cranePos,
            Vector3 cranePosForReverse,
            int cranePointsPassedCur,
            int[] cranePointsPassed,
            int[] cranePointsPassedInc)
        {
            controls ctrl = controls.CTRL;
            if (ctrl == null) return;

            MainTrain targetMt = null;
            FreeTrain targetFt = null;

            if (slot == 0)
            {
                if (ctrl.train != null && ctrl.train.train_collided)
                {
                    targetMt = ctrl.train;
                }
                else
                {
                    for (int i = 0; i < ownedTrains.Count; i++)
                    {
                        MainTrain mt = ownedTrains[i];
                        if (mt == null) continue;
                        if (mt.train_collided || (mt.freetrainMirror != null && mt.freetrainMirror.enabled && mt.freetrainMirror.train_collided))
                        {
                            targetMt = mt;
                            break;
                        }
                    }
                }
            }
            else
            {
                UnityEngine.Object obj = FindAssignedObjectBySlot(slot);
                targetMt = obj as MainTrain;
                targetFt = obj as FreeTrain;
                if (targetMt != null && !targetMt.enabled && targetMt.freetrainMirror != null && targetMt.freetrainMirror.enabled)
                {
                    targetFt = targetMt.freetrainMirror;
                }
            }

            if (targetFt != null && (targetMt == null || !targetMt.enabled))
            {
                RecoverLocalFreeTrain(ctrl, targetFt, craneCur, craneIncrement, cranePos, cranePosForReverse, cranePointsPassedCur, cranePointsPassed, cranePointsPassedInc);
                return;
            }
            if (targetMt != null)
            {
                if (!targetMt.enabled && targetMt.freetrainMirror != null && targetMt.freetrainMirror.enabled)
                {
                    RecoverLocalFreeTrain(ctrl, targetMt.freetrainMirror, craneCur, craneIncrement, cranePos, cranePosForReverse, cranePointsPassedCur, cranePointsPassed, cranePointsPassedInc);
                }
                else
                {
                    RecoverLocalMainTrain(ctrl, targetMt, craneCur, craneIncrement, cranePos, cranePosForReverse, cranePointsPassedCur, cranePointsPassed, cranePointsPassedInc);
                }
            }
        }

        private bool TryComputeTrackPosAheadOfCrane(
            controls ctrl,
            float[] firstAxisDist,
            float[] secondAxisDist,
            float lastAxisDist,
            int realWagonCount,
            int craneCur,
            int craneIncrement,
            Vector3 cranePos,
            Vector3 cranePosForReverse,
            int cranePointsPassedCur,
            int[] cranePointsPassed,
            int[] cranePointsPassedInc,
            out Vector3 outPos,
            out Vector3 outPosForRev,
            out int outCur,
            out int outIncrement,
            out int outPpCur,
            out int[] outPp,
            out int[] outPpi)
        {
            outPos = cranePos;
            outPosForRev = cranePosForReverse;
            outCur = craneCur;
            outIncrement = craneIncrement;
            outPpCur = cranePointsPassedCur;
            outPp = cranePointsPassed;
            outPpi = cranePointsPassedInc;

            if (ctrl == null || ctrl.freetrainpool == null || PathAnalizer.PA == null) return false;
            PathAnalizer pa = PathAnalizer.PA;
            if (craneCur < 0 || (pa.station_border != null && craneCur < pa.station_border.Length && pa.station_border[craneCur] == -10))
            {
                return false;
            }

            FreeTrain helper = null;
            for (int i = ctrl.freetrainpool.Length - 1; i >= 0; i--)
            {
                if (ctrl.freetrainpool[i] != null && !ctrl.freetrainpool[i].enabled)
                {
                    helper = ctrl.freetrainpool[i];
                    break;
                }
            }
            if (helper == null || helper.first_axis_distance == null || helper.points_passed == null ||
                realWagonCount <= 0 || realWagonCount > helper.first_axis_distance.Length)
            {
                return false;
            }

            helper.speed = 0f;
            helper.calc_speed = 0f;
            helper.pos = cranePos;
            helper.pos_for_reverse = cranePosForReverse;
            helper.cur = craneCur;
            helper.increment = craneIncrement;
            helper.points_passed_cur = cranePointsPassedCur;
            helper.Real_wagon_count = realWagonCount;
            helper.last_axis_distance = lastAxisDist;
            Array.Copy(firstAxisDist, helper.first_axis_distance, realWagonCount);
            Array.Copy(secondAxisDist, helper.second_axis_distance, realWagonCount);
            if (cranePointsPassed != null && cranePointsPassed.Length == helper.points_passed.Length)
            {
                Array.Copy(cranePointsPassed, helper.points_passed, cranePointsPassed.Length);
            }
            if (cranePointsPassedInc != null && cranePointsPassedInc.Length == helper.points_passed_increment.Length)
            {
                Array.Copy(cranePointsPassedInc, helper.points_passed_increment, cranePointsPassedInc.Length);
            }

            helper.pos = helper.first_axis_pos_for_repair();
            helper.points_passed_wagon_cur = helper.points_passed_cur;
            helper.axis_P = helper.pos;
            if (helper.length_not_enough_for_repair > 0f)
            {
                return false;
            }

            outPos = helper.pos;
            outPosForRev = helper.pos_for_reverse;
            outCur = helper.cur;
            outIncrement = helper.increment;
            outPpCur = helper.points_passed_cur;
            outPp = (int[])helper.points_passed.Clone();
            outPpi = (int[])helper.points_passed_increment.Clone();
            return true;
        }

        private void RecoverLocalMainTrain(
            controls ctrl,
            MainTrain mt,
            int craneCur,
            int craneIncrement,
            Vector3 cranePos,
            Vector3 cranePosForReverse,
            int cranePointsPassedCur,
            int[] cranePointsPassed,
            int[] cranePointsPassedInc)
        {
            if (mt == null || mt.wagon == null || mt.Real_wagon_count <= 0) return;

            Vector3 newPos;
            Vector3 newPosRev;
            int newCur, newInc, newPpCur;
            int[] newPp;
            int[] newPpi;
            if (TryComputeTrackPosAheadOfCrane(ctrl, mt.first_axis_distance, mt.second_axis_distance, mt.last_axis_distance,
                mt.Real_wagon_count, craneCur, craneIncrement, cranePos, cranePosForReverse, cranePointsPassedCur,
                cranePointsPassed, cranePointsPassedInc, out newPos, out newPosRev, out newCur, out newInc, out newPpCur, out newPp, out newPpi))
            {
                mt.pos = newPos;
                mt.pos_for_reverse = newPosRev;
                mt.cur = newCur;
                mt.increment = newInc;
                mt.points_passed_cur = newPpCur;
                if (newPp != null && mt.points_passed != null && newPp.Length == mt.points_passed.Length)
                {
                    Array.Copy(newPp, mt.points_passed, newPp.Length);
                }
                if (newPpi != null && mt.points_passed_increment != null && newPpi.Length == mt.points_passed_increment.Length)
                {
                    Array.Copy(newPpi, mt.points_passed_increment, newPpi.Length);
                }
            }

            mt.speed = 0f;
            mt.calc_speed = 0f;
            mt.engine_force_mult = 0f;
            mt.brake_force_mult = 0f;
            mt.crash_brake_force = 0f;
            mt.train_collided = false;
            mt.train_disabled = false;

            int count = Mathf.Min(mt.Real_wagon_count, mt.wagon.Length);
            for (int i = 0; i < count; i++)
            {
                if (mt.wagon[i] == null) continue;
                mt.wagon[i].gameObject.SetActive(true);
                mt.wagon[i].useGravity = false;
                mt.wagon[i].isKinematic = false;
                mt.wagon[i].velocity = Vector3.zero;
                mt.wagon[i].angularVelocity = Vector3.zero;
                if (mt.wagon_collided != null && i < mt.wagon_collided.Length) mt.wagon_collided[i] = false;
                if (mt.wagon_tc != null && i < mt.wagon_tc.Length && mt.wagon_tc[i] != null)
                {
                    mt.wagon_tc[i].collided = false;
                    mt.wagon_tc[i].need_to_station = false;
                }
            }

            LanPatches.EnsureMainTrainRuntimeRefs(mt);
            mt.enabled = true;
            mt.setpos();
            mt.reinit_block_points();
            mt.SetParamsAtSwitch();
            if (!mt.is_electric)
            {
                mt.SmokeEnableDisable(true);
            }
            if (mt.freetrainMirror != null)
            {
                mt.freetrainMirror.train_collided = false;
            }
            if (ghosts != null) ghosts.DisarmCollidersNear(mt);
            SetStatus("Восстановительный поезд поставил вас на рельсы!");
        }

        private void RecoverLocalFreeTrain(
            controls ctrl,
            FreeTrain ft,
            int craneCur,
            int craneIncrement,
            Vector3 cranePos,
            Vector3 cranePosForReverse,
            int cranePointsPassedCur,
            int[] cranePointsPassed,
            int[] cranePointsPassedInc)
        {
            if (ft == null || ft.wagon == null || ft.Real_wagon_count <= 0) return;

            ft.StopAllCoroutines();

            Vector3 newPos;
            Vector3 newPosRev;
            int newCur, newInc, newPpCur;
            int[] newPp;
            int[] newPpi;
            if (TryComputeTrackPosAheadOfCrane(ctrl, ft.first_axis_distance, ft.second_axis_distance, ft.last_axis_distance,
                ft.Real_wagon_count, craneCur, craneIncrement, cranePos, cranePosForReverse, cranePointsPassedCur,
                cranePointsPassed, cranePointsPassedInc, out newPos, out newPosRev, out newCur, out newInc, out newPpCur, out newPp, out newPpi))
            {
                ft.pos = newPos;
                ft.pos_for_reverse = newPosRev;
                ft.cur = newCur;
                ft.increment = newInc;
                ft.points_passed_cur = newPpCur;
                if (newPp != null && ft.points_passed != null && newPp.Length == ft.points_passed.Length)
                {
                    Array.Copy(newPp, ft.points_passed, newPp.Length);
                }
                if (newPpi != null && ft.points_passed_increment != null && newPpi.Length == ft.points_passed_increment.Length)
                {
                    Array.Copy(newPpi, ft.points_passed_increment, newPpi.Length);
                }
            }

            ft.speed = 0f;
            ft.calc_speed = 0f;
            ft.train_collided = false;
            if (ft.maintrainMirror != null)
            {
                ft.maintrainMirror.train_collided = false;
                ft.maintrainMirror.train_disabled = false;
            }

            int count = Mathf.Min(ft.Real_wagon_count, ft.wagon.Length);
            for (int i = 0; i < count; i++)
            {
                if (ft.wagon[i] == null) continue;
                ft.wagon[i].gameObject.SetActive(true);
                ft.wagon[i].useGravity = false;
                ft.wagon[i].isKinematic = false;
                ft.wagon[i].velocity = Vector3.zero;
                ft.wagon[i].angularVelocity = Vector3.zero;
                if (ft.wagon_collided != null && i < ft.wagon_collided.Length) ft.wagon_collided[i] = false;
                if (ft.wagon_tc != null && i < ft.wagon_tc.Length && ft.wagon_tc[i] != null)
                {
                    ft.wagon_tc[i].collided = false;
                    ft.wagon_tc[i].need_to_station = false;
                    if (ft.wagon_tc[i].mt_this_train != null)
                    {
                        ft.wagon_tc[i].mt_this_train.train_collided = false;
                        ft.wagon_tc[i].mt_this_train.train_disabled = false;
                    }
                }
            }

            ft.enabled = true;
            ft.setpos();
            ft.occupy_all_points();
            if (ctrl.train != null && ghosts != null) ghosts.DisarmCollidersNear(ctrl.train);
            SetStatus("Восстановительный поезд поставил состав на рельсы!");
        }

        public void TryRequestSwitchToGhost(int ownerId, byte slot)
        {
            if (!IsConnected || !levelReady || slot == 0 || ownerId == LocalPlayerId) return;

            float now = Time.realtimeSinceStartup;
            if (now - lastClaimAt < 1.0f) return;

            controls ctrl = controls.CTRL;
            MainTrain localTrain = ctrl != null ? ctrl.train : null;
            bool moveRunning = localTrain != null && FreeTrainMoveRunningField != null && (bool)FreeTrainMoveRunningField.GetValue(localTrain);
            if (localTrain == null || localTrain.train_collided || moveRunning) return;
            if (localTrain.speed > 0.3f)
            {
                SetStatus("Остановите поезд перед переключением на другой состав.");
                return;
            }

            GhostTrain ghost;
            if (ghosts == null || !ghosts.TryGetGhost(ownerId, slot, out ghost)) return;
            if (!ghost.Switchable || ghost.Collided || ghost.CurrentSpeed > 0.3f)
            {
                SetStatus("Этот состав нельзя переключить сейчас.");
                return;
            }

            lastClaimAt = now;
            if (Mode == LanMode.Host && server != null)
            {
                server.Send(ownerId, Protocol.ClaimTrain(0, ownerId, slot));
            }
            else if (Mode == LanMode.Client && client != null)
            {
                client.Send(Protocol.ClaimTrain(LocalPlayerId, ownerId, slot));
            }
        }

        private UnityEngine.Object FindAssignedObjectBySlot(byte slot)
        {
            foreach (KeyValuePair<UnityEngine.Object, byte> kv in assignedSlots)
            {
                if (kv.Value == slot) return kv.Key;
            }
            return null;
        }

        private byte FindAssignedSlotByFreeTrain(FreeTrain ft, MainTrain mt)
        {
            foreach (KeyValuePair<UnityEngine.Object, byte> kv in assignedSlots)
            {
                if ((object)kv.Key == ft || (mt != null && (object)kv.Key == mt))
                {
                    return kv.Value;
                }
            }
            return 0;
        }

        private TrainTransferData ExtractAndReleaseLocalTrain(
            controls ctrl,
            FreeTrain ft,
            MainTrain mt,
            int targetPlayerId,
            byte slot,
            UnityEngine.Object slotObj,
            bool requireSwitchable)
        {
            if (requireSwitchable)
            {
                if (!IsFreeTrainAlive(ft) || !IsFreeTrainSwitchable(ft)) return null;
            }
            else
            {
                if (ft == null || !ft.enabled || ft.wagon == null || ft.Real_wagon_count <= 0) return null;
            }

            if (mt == null && ft.wagon_tc != null && ft.wagon_tc.Length > 0 && ft.wagon_tc[0] != null)
            {
                mt = ft.wagon_tc[0].mt_this_train;
            }
            if (mt == null || mt.train_disabled) return null;

            string sourceName = !string.IsNullOrEmpty(ft.sourceName)
                ? ft.sourceName
                : ResolveBaseTrainName(ft.gameObject);
            if (string.IsNullOrEmpty(sourceName)) return null;

            int customIdx = sourceName.IndexOf("_custom_", StringComparison.Ordinal);
            if (customIdx > 0) sourceName = sourceName.Substring(0, customIdx);

            int wCount = Mathf.Min(ft.Real_wagon_count, ft.wagon.Length);
            int[] wagonRev = new int[wCount];
            float[] wDoorAnims = new float[wCount];
            int[] wDoorSides = new int[wCount];
            float[] firstDist = new float[wCount];
            float[] secondDist = new float[wCount];
            for (int i = 0; i < wCount; i++)
            {
                TrainCollisionMain tc = (ft.wagon_tc != null && i < ft.wagon_tc.Length) ? ft.wagon_tc[i] : null;
                wagonRev[i] = tc != null ? tc.reversed_int : 1;
                wDoorAnims[i] = tc != null ? tc.door_anim : 0f;
                wDoorSides[i] = tc != null ? tc.station_side_cur : 0;
                firstDist[i] = (ft.first_axis_distance != null && i < ft.first_axis_distance.Length) ? ft.first_axis_distance[i] : 0f;
                secondDist[i] = (ft.second_axis_distance != null && i < ft.second_axis_distance.Length) ? ft.second_axis_distance[i] : 0f;
            }

            TrainTransferData transfer = new TrainTransferData
            {
                TargetPlayerId = targetPlayerId,
                SourceOwnerId = LocalPlayerId,
                SourceSlot = slot,
                SourceName = sourceName,
                TextureVersion = ft.texture_version != 0 ? ft.texture_version : mt.texture_version,
                BornWagonCount = ft.bornWagonCount > 0 ? ft.bornWagonCount : wCount,
                Cur = ft.cur,
                Increment = ft.increment,
                Pos = ft.pos,
                PosForReverse = ft.pos_for_reverse,
                Reversed = ft.reversed,
                Headlights = ft.headlight_status,
                InsideLights = ft.insidelight_status,
                DoorsStatus = ft.doors_status,
                DoorAnim = ft.door_anim,
                StationSide = ft.station_side_cur,
                LastAxisDistance = ft.last_axis_distance,
                PointsPassedCur = ft.points_passed_cur,
                PointsPassed = ft.points_passed != null ? (int[])ft.points_passed.Clone() : new int[0],
                PointsPassedIncrement = ft.points_passed_increment != null ? (int[])ft.points_passed_increment.Clone() : new int[0],
                WagonReversedInt = wagonRev,
                FirstAxisDistance = firstDist,
                SecondAxisDistance = secondDist,
                WagonDoorAnims = wDoorAnims,
                WagonDoorSides = wDoorSides
            };

            // Relinquish local ownership cleanly before sending
            PathAnalizer pa = PathAnalizer.PA;
            if (pa != null)
            {
                ClearTrainIdFromPathAnalizer(pa, ft.train_id);
                ClearTrainIdFromPathAnalizer(pa, mt.train_id);
            }

            Dictionary<string, FreeTrain> added = GetAddedTrains(ctrl);
            bool wasAdded = added != null && added.Remove(ft.gameObject.name);
            Dictionary<int, TrainCollisionMain> tcDict =
                WagonTcDictField != null ? (WagonTcDictField.GetValue(ctrl) as Dictionary<int, TrainCollisionMain>) : null;
            if (tcDict != null)
            {
                try { ft.RemoveWagonsFromDictionary(ref tcDict); } catch { }
            }

            ownedTrains.Remove(mt);
            if (slotObj != null) assignedSlots.Remove(slotObj);
            assignedSlots.Remove(ft);
            assignedSlots.Remove(mt);
            if (slot > 0)
            {
                activeSentSlots.Remove(slot);
                SendRemoveSlot(slot);
            }

            if (wasAdded && !string.Equals(ft.gameObject.name, "train", StringComparison.Ordinal))
            {
                UnityEngine.Object.Destroy(ft.gameObject);
            }
            else
            {
                ft.Hide_Train();
            }

            return transfer;
        }

        private void HandleClaimTrain(int requesterId, byte slot)
        {
            if (!IsConnected || !levelReady || slot == 0 || requesterId == LocalPlayerId) return;

            controls ctrl = controls.CTRL;
            if (ctrl == null) return;

            UnityEngine.Object obj = FindAssignedObjectBySlot(slot);
            if (obj == null) return;

            MainTrain mt = obj as MainTrain;
            FreeTrain ft = obj as FreeTrain;
            if (mt != null)
            {
                if (mt == ctrl.train) return;
                ft = mt.freetrainMirror;
            }
            else if (ft != null)
            {
                mt = ft.GetComponent<MainTrain>();
            }

            TrainTransferData transfer = ExtractAndReleaseLocalTrain(ctrl, ft, mt, requesterId, slot, obj, true);
            if (transfer == null) return;

            byte[] msg = Protocol.TransferTrain(transfer);
            if (Mode == LanMode.Host && server != null)
            {
                server.Send(requesterId, msg);
            }
            else if (Mode == LanMode.Client && client != null)
            {
                client.Send(msg);
            }
        }

        public void NotifyHostAiChanged()
        {
            if (aiSync != null) aiSync.RequestImmediateScan();
        }

        public void HandleClientConvertToAi(controls ctrl, int stationType)
        {
            if (ctrl == null || client == null) return;

            if (CloseDialogV2Method != null)
            {
                try { CloseDialogV2Method.Invoke(ctrl, null); } catch { }
            }

            FreeTrain ft = FreeTrainTempField != null ? (FreeTrainTempField.GetValue(ctrl) as FreeTrain) : null;
            if (ft == null || ft.wagon_tc == null || ft.Real_wagon_count <= 0) return;

            int num = (ft.wagon_tc[0] == null || !ft.wagon_tc[0].is_mt_train) ? (ft.Real_wagon_count - 1) : 0;
            if (ft.wagon_tc[0] != null && ft.wagon_tc[0].is_mt_train &&
                ft.wagon_tc[ft.Real_wagon_count - 1] != null && ft.wagon_tc[ft.Real_wagon_count - 1].is_mt_train)
            {
                if (ft.wagon_tc[0].mt_this_train != null && ft.wagon_tc[0].mt_this_train.is_locomotive) num = 0;
                else if (ft.wagon_tc[ft.Real_wagon_count - 1].mt_this_train != null && ft.wagon_tc[ft.Real_wagon_count - 1].mt_this_train.is_locomotive) num = ft.Real_wagon_count - 1;

                MainTrain picked = ft.wagon_tc[num].mt_this_train;
                if (picked != null && picked.engine_force == 0f)
                {
                    num = (num == 0) ? (ft.Real_wagon_count - 1) : 0;
                    picked = ft.wagon_tc[num].mt_this_train;
                }
                if (picked != null && picked.is_electric && PathAnalizer.PA != null &&
                    PathAnalizer.PA.get_current_point_electricity(ft.cur, picked.electricity_type) < 0.05f)
                {
                    num = (num == 0) ? (ft.Real_wagon_count - 1) : 0;
                }
            }

            TrainCollisionMain chosenTc = (num >= 0 && num < ft.wagon_tc.Length) ? ft.wagon_tc[num] : null;
            MainTrain mt = chosenTc != null ? chosenTc.mt_this_train : ft.GetComponent<MainTrain>();
            if (mt == null || mt == ctrl.train) return;

            byte slot = FindAssignedSlotByFreeTrain(ft, mt);
            TrainTransferData transfer = ExtractAndReleaseLocalTrain(ctrl, ft, mt, 0, slot, null, false);
            if (transfer != null)
            {
                client.Send(Protocol.CreateAi(stationType, transfer));
                SetStatus("Запрос создания ИИ поезда отправлен хосту");
            }

            if (ResetFreetrainSelMethod != null)
            {
                try { ResetFreetrainSelMethod.Invoke(ctrl, null); } catch { }
            }
            if (MinimapMethod != null)
            {
                try { MinimapMethod.Invoke(ctrl, new object[] { false, false }); } catch { }
            }
        }

        private void HandleCreateAiOnHost(int senderId, int stationType, TrainTransferData data)
        {
            if (Mode != LanMode.Host || data == null || string.IsNullOrEmpty(data.SourceName)) return;
            StartCoroutine(SpawnAiFromTransferCoroutine(senderId, stationType, data));
        }

        private void HandleTransferTrain(TrainTransferData data)
        {
            if (data == null || string.IsNullOrEmpty(data.SourceName)) return;
            StartCoroutine(ApplyTransferredTrainCoroutine(data));
        }

        private System.Collections.IEnumerator InstantiateAndRestoreTrainCoroutine(
            TrainTransferData data,
            string nameTag,
            bool registerInAddedTrains,
            Action<GameObject, FreeTrain, MainTrain> onReady)
        {
            controls ctrl = controls.CTRL;
            if (ctrl == null || ctrl.train == null) yield break;

            string prefabPath = data.SourceName.Contains("FreeTrain") ? ("prefab/" + data.SourceName) : data.SourceName;
            GameObject prefab = Resources.Load(prefabPath) as GameObject;
            if (prefab == null) prefab = Resources.Load(data.SourceName) as GameObject;
            if (prefab == null)
            {
                SetStatus("Не найден префаб поезда: " + data.SourceName);
                yield break;
            }

            GameObject go = UnityEngine.Object.Instantiate(prefab);
            FreeTrain ft = go.GetComponent<FreeTrain>();
            MainTrain mt = go.GetComponent<MainTrain>();
            if (ft == null || mt == null)
            {
                UnityEngine.Object.Destroy(go);
                yield break;
            }

            int seq = nextTransferredTrainSeq++;
            int idBase = (LocalPlayerId >= 0 ? LocalPlayerId : 9) * 1000 + 14000 + seq;
            go.name = data.SourceName + nameTag + seq;

            ft.start_cur = data.Cur;
            ft.start_increment = data.Increment;
            ft.texture_version = data.TextureVersion;
            ft.bornWagonCount = data.BornWagonCount;
            ft.train_id = idBase;
            ft.sourceName = data.SourceName;

            mt.start_cur = data.Cur;
            mt.start_increment = data.Increment;
            mt.texture_version = data.TextureVersion;
            mt.train_id = idBase;

            AudioManager am = AudioManagerField != null ? (AudioManagerField.GetValue(ctrl) as AudioManager) : null;
            if (am != null)
            {
                try { am.SetAddedMaintrainSounds(mt); } catch { }
            }

            if (ft.bornWagonCount > 1 && ft.Real_wagon_count < ft.bornWagonCount)
            {
                ft.Add_Wagons();
            }
            ft.set_wagons_ids();

            Dictionary<int, TrainCollisionMain> tcDict =
                WagonTcDictField != null ? (WagonTcDictField.GetValue(ctrl) as Dictionary<int, TrainCollisionMain>) : null;
            if (tcDict != null)
            {
                try { ft.AddWagonsToDictionary(ref tcDict); } catch { }
            }

            if (registerInAddedTrains)
            {
                Dictionary<string, FreeTrain> added = GetAddedTrains(ctrl);
                if (added != null)
                {
                    added[go.name] = ft;
                }
            }

            // Let Awake/Start initialize wagon arrays & textures cleanly.
            yield return null;

            if (ft == null || mt == null || ctrl == null || ctrl.train == null) yield break;

            ft.cur = data.Cur;
            ft.increment = data.Increment;
            ft.pos = data.Pos;
            ft.pos_for_reverse = data.PosForReverse;
            ft.reversed = data.Reversed;
            ft.last_axis_distance = data.LastAxisDistance;
            ft.points_passed_cur = data.PointsPassedCur;
            if (data.PointsPassed != null && ft.points_passed != null && data.PointsPassed.Length == ft.points_passed.Length)
            {
                Array.Copy(data.PointsPassed, ft.points_passed, data.PointsPassed.Length);
            }
            if (data.PointsPassedIncrement != null && ft.points_passed_increment != null && data.PointsPassedIncrement.Length == ft.points_passed_increment.Length)
            {
                Array.Copy(data.PointsPassedIncrement, ft.points_passed_increment, data.PointsPassedIncrement.Length);
            }

            int wCount = Mathf.Min(ft.Real_wagon_count, ft.wagon != null ? ft.wagon.Length : 0);
            for (int i = 0; i < wCount; i++)
            {
                if (data.FirstAxisDistance != null && i < data.FirstAxisDistance.Length && ft.first_axis_distance != null && i < ft.first_axis_distance.Length)
                {
                    ft.first_axis_distance[i] = data.FirstAxisDistance[i];
                }
                if (data.SecondAxisDistance != null && i < data.SecondAxisDistance.Length && ft.second_axis_distance != null && i < ft.second_axis_distance.Length)
                {
                    ft.second_axis_distance[i] = data.SecondAxisDistance[i];
                }
                if (ft.wagon_tc != null && i < ft.wagon_tc.Length && ft.wagon_tc[i] != null)
                {
                    TrainCollisionMain tc = ft.wagon_tc[i];
                    if (data.WagonReversedInt != null && i < data.WagonReversedInt.Length && tc.reversed_int != data.WagonReversedInt[i])
                    {
                        if (FreeReverseByWagonMethod != null)
                        {
                            try { FreeReverseByWagonMethod.Invoke(ft, new object[] { i }); } catch { }
                        }
                    }
                    if (tc.allow_door_open && data.WagonDoorAnims != null && i < data.WagonDoorAnims.Length)
                    {
                        tc.doors_status = data.DoorsStatus;
                        tc.station_side_cur = (data.WagonDoorSides != null && i < data.WagonDoorSides.Length) ? data.WagonDoorSides[i] : data.StationSide;
                        tc.door_anim = data.WagonDoorAnims[i];
                        if (tc.door_animation != null) tc.door_animation();
                    }
                }
            }

            ft.doors_status = data.DoorsStatus;
            ft.door_anim = data.DoorAnim;
            ft.station_side_cur = data.StationSide;
            ft.headlight_status = data.Headlights;
            ft.insidelight_status = data.InsideLights;
            ft.setpos();
            ft.occupy_all_points();

            onReady?.Invoke(go, ft, mt);
        }

        private System.Collections.IEnumerator SpawnAiFromTransferCoroutine(int requesterId, int stationType, TrainTransferData data)
        {
            yield return InstantiateAndRestoreTrainCoroutine(data, "_custom_ai_" + requesterId + "_", false, (go, ft, mt) =>
            {
                controls ctrl = controls.CTRL;
                if (ctrl == null) return;

                Dictionary<string, DummyTrain> addedAi =
                    AddedAiTrainsField != null ? (AddedAiTrainsField.GetValue(ctrl) as Dictionary<string, DummyTrain>) : null;

                string aiKey = "D_" + go.name;
                DummyTrain dummy = new GameObject(aiKey).AddComponent<DummyTrain>();
                dummy.train_id = 200 + (addedAi != null ? addedAi.Count : 0);
                dummy.sourceName = go.name;
                if (addedAi != null) addedAi[dummy.name] = dummy;

                dummy.StartCoroutine(dummy.convert_from_maintrain(mt, ft, stationType, false, false));
                NotifyHostAiChanged();
            });
        }

        private System.Collections.IEnumerator ApplyTransferredTrainCoroutine(TrainTransferData data)
        {
            yield return InstantiateAndRestoreTrainCoroutine(data, "_custom_net_" + LocalPlayerId + "_", true, (go, ft, mt) =>
            {
                controls ctrl = controls.CTRL;
                if (ctrl == null || ctrl.train == null) return;

                if (ghosts != null)
                {
                    ghosts.RemoveSlot(data.SourceOwnerId, data.SourceSlot);
                }

                MainTrain oldTrain = ctrl.train;
                if (!ownedTrains.Contains(oldTrain) && ownedTrains.Count < 16)
                {
                    ownedTrains.Add(oldTrain);
                }

                if (oldTrain.switch_train(ft, ""))
                {
                    if (oldTrain.raildirtclean_train) oldTrain.EnableRailCleaner(false);
                    ctrl.train = mt;
                    if (!ownedTrains.Contains(mt) && ownedTrains.Count < 16)
                    {
                        ownedTrains.Add(mt);
                    }

                    mt.set_shock_after_switch();
                    mt.SetParamsAtSwitch();
                    if (SwitchMainEverywhereMethod != null) SwitchMainEverywhereMethod.Invoke(ctrl, null);

                    Locomotive_Indicator locInd = LocomotiveIndField != null ? (LocomotiveIndField.GetValue(ctrl) as Locomotive_Indicator) : null;
                    if (locInd != null) locInd.Show();

                    Disconnect_Indicator discInd = DisconnectIndField != null ? (DisconnectIndField.GetValue(ctrl) as Disconnect_Indicator) : null;
                    if (discInd != null) discInd.gameObject.SetActive(mt.connect_status && mt.allow_connection);

                    if (ctrl.cameracontrol != null && mt.wagon != null && mt.wagon.Length > 0 && mt.wagon[0] != null)
                    {
                        ctrl.cameracontrol.SetSmoothZero();
                        ctrl.cameracontrol.collided_just_now = true;
                        ctrl.cameracontrol.wagon_to_show = mt.wagon[0].transform;
                        ctrl.cameracontrol.set_camera_point(4);
                    }

                    DisableFarObjects dfo = DisableFarField != null ? (DisableFarField.GetValue(ctrl) as DisableFarObjects) : null;
                    if (dfo != null && mt.wagon != null && mt.wagon.Length > 0 && mt.wagon[0] != null)
                    {
                        dfo.fast_enable_near_pos(mt.wagon[0].transform.position);
                        dfo.set_update_during_camera_change();
                    }

                    if (ctrl.minimap_enabled && MinimapMethod != null)
                    {
                        MinimapMethod.Invoke(ctrl, new object[] { false, false });
                    }

                    if (mt.headlight_status) mt.TurnOnLights();
                    if (CruiseControlEnabledField != null)
                    {
                        try { CruiseControlEnabledField.SetValue(ctrl, false); } catch { }
                    }
                    SetStatus("Вы пересели на состав: " + data.SourceName);
                }
            });
        }

        // ------------------------------------------------------------------ Horn sync

        public void NotifyLocalHorn(byte hornType)
        {
            if (!IsConnected || !levelReady) return;
            controls ctrl = controls.CTRL;
            MainTrain train = ctrl != null ? ctrl.train : null;
            if (train == null || train.train_collided) return;

            int wagonIdx = train.GetFirstMainTrainWagon();
            Vector3 pos = (wagonIdx >= 0 && train.wagon != null && wagonIdx < train.wagon.Length && train.wagon[wagonIdx] != null)
                ? train.wagon[wagonIdx].transform.position
                : (train.wagon != null && train.wagon.Length > 0 && train.wagon[0] != null ? train.wagon[0].transform.position : Vector3.zero);

            HornEventData data = new HornEventData
            {
                PlayerId = LocalPlayerId,
                TrainSlot = 0,
                HornType = hornType,
                Volume = hornType == 2 ? 0.8f : 1f,
                SoundName = hornType == 2 ? (train.svistok_sound ?? "") : (train.tifon_sound ?? ""),
                AiName = "",
                Position = pos
            };

            byte[] msg = Protocol.Horn(data);
            if (Mode == LanMode.Host)
            {
                BroadcastToReady(msg, -1);
            }
            else if (Mode == LanMode.Client && client != null)
            {
                client.Send(msg);
            }
        }

        public void NotifyHostPositionalSound(int soundIdx, Vector3 pos, float volume)
        {
            if (Mode != LanMode.Host || !IsConnected || !levelReady || aiSync == null) return;
            string aiName;
            string soundName;
            if (!aiSync.TryMatchAiByHornPos(pos, soundIdx, out aiName, out soundName)) return;

            HornEventData data = new HornEventData
            {
                PlayerId = -1,
                TrainSlot = 0,
                HornType = 1,
                Volume = volume,
                SoundName = soundName ?? "",
                AiName = aiName,
                Position = pos
            };
            BroadcastToReady(Protocol.Horn(data), -1);
        }

        private void PlayRemoteHorn(HornEventData data)
        {
            if (data == null) return;
            AudioManager am = AudioManager.AM;
            if (am == null || am.sounds == null || am.sounds.Length == 0) return;

            int soundIdx = -1;
            if (!string.IsNullOrEmpty(data.SoundName) && am.sounddict != null)
            {
                am.sounddict.TryGetValue(data.SoundName, out soundIdx);
            }
            if (soundIdx < 0 || soundIdx >= am.sounds.Length)
            {
                soundIdx = data.HornType == 2 ? am.svistok : am.tifon;
            }
            if (soundIdx < 0 || soundIdx >= am.sounds.Length || am.sounds[soundIdx] == null || am.sounds[soundIdx].clip == null) return;

            Transform parentTarget = null;
            float maxDist = am.max_main_sound_distance;
            Vector3 playPos = data.Position;

            if (!string.IsNullOrEmpty(data.AiName))
            {
                maxDist = am.max_dummy_sound_distance;
                DummyTrain dt;
                if (aiSync != null && aiSync.TryGetAi(data.AiName, out dt) && dt.wagon != null && dt.wagon.Length > 0 && dt.wagon[0] != null)
                {
                    parentTarget = dt.wagon[0].transform;
                    playPos = parentTarget.position;
                }
            }
            else
            {
                GhostTrain ghost;
                if (ghosts != null && ghosts.TryGetGhost(data.PlayerId, data.TrainSlot, out ghost) && ghost.HeadTransform != null)
                {
                    parentTarget = ghost.HeadTransform;
                    playPos = parentTarget.position;
                }
            }

            float vol = Mathf.Clamp(data.Volume, 0.1f, 1.2f);
            AudioSource[] pool = PositionalSourcesField != null ? (PositionalSourcesField.GetValue(am) as AudioSource[]) : null;
            if (pool != null)
            {
                for (int i = 0; i < pool.Length; i++)
                {
                    AudioSource src = pool[i];
                    if (src == null || src.isPlaying) continue;
                    src.transform.parent = parentTarget;
                    src.transform.position = playPos;
                    src.maxDistance = maxDist;
                    src.volume = vol;
                    src.pitch = am.sounds[soundIdx].pitch;
                    src.loop = false;
                    src.PlayOneShot(am.sounds[soundIdx].clip);
                    return;
                }
            }

            AudioSource.PlayClipAtPoint(am.sounds[soundIdx].clip, playPos, vol);
        }

        private static void ClearTrainIdFromPathAnalizer(PathAnalizer pa, int trainId)
        {
            if (pa == null || trainId <= 0) return;
            if (pa.blocks != null)
            {
                for (int i = 0; i < pa.blocks.Length; i++)
                {
                    if (pa.blocks[i] == trainId) pa.blocks[i] = -1;
                }
            }
            if (pa.blocks_reserve != null)
            {
                for (int i = 0; i < pa.blocks_reserve.Length; i++)
                {
                    if (pa.blocks_reserve[i] == trainId) pa.blocks_reserve[i] = -1;
                }
            }
            if (pa.paths != null)
            {
                for (int i = 0; i < pa.paths.Length; i++)
                {
                    if (pa.paths[i] == trainId) pa.paths[i] = -1;
                }
            }
            if (pa.paths_reserve != null)
            {
                for (int i = 0; i < pa.paths_reserve.Length; i++)
                {
                    if (pa.paths_reserve[i] == trainId) pa.paths_reserve[i] = -1;
                }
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
            sceneFreeInitialPos.Clear();
            dirtySceneFreeTrains.Clear();
            hiddenSceneFreeTrains.Clear();
            cachedWagonDescriptors.Clear();
            cachedWagonDescriptorTexVer.Clear();
            cachedWagonDescriptorSource.Clear();
            LanPatches.ClearSwitchTracking();
            cachedCtrl = null;
            cachedAddedTrains = null;
            lastSwitchStates = null;
            hasMovingParkedTrains = false;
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
