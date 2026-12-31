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
        public int SpawnLength;
        public bool SpawnElectric;
        public byte SpawnPowerType;
        internal enum LoadState { Waiting, Preparing, Sent, Failed }
        internal LoadState Load;
        internal int LoadId;
        public bool AccessOpen = true;
        public int PingMs = -1;
        public float LastStateAt;
        internal int SocketId;
        internal string ResumeKey;
        internal float AwayUntil;
        internal float LastPacketAt;
        internal float LastRepairAt = -10f;
        internal float LastAuditRequest = -10f;
        public bool Away => AwayUntil > 0f;
    }

    public class LanChatLine
    {
        public int PlayerId;
        public string Sender;
        public string Text;
        public float Time;
    }

    /// <summary>
    /// Main-thread coordinator: owns the sockets, turns network events into game
    /// actions, captures/sends train snapshots and drives the ghost trains.
    /// </summary>
    public partial class LanManager : MonoBehaviour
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
        public bool DisableRandomEvents = true;
        internal Dispatch Jobs { get; private set; }
        public bool LocalAccessOpen = true;
        public float GhostCollisionGraceUntil;

        public readonly List<LanPlayer> Players = new List<LanPlayer>();
        public readonly List<LanChatLine> Chat = new List<LanChatLine>();

        public string StatusText { get; private set; }
        public float StatusTime { get; private set; }

        private NetServer server;
        private readonly LanDiscovery discovery = new LanDiscovery();
        private bool rememberOnReady;
        private NetClient client;
        private GhostManager ghosts;
        private AiTrainSync aiSync;

        private bool levelReady;
        private bool readySent;
        private bool loadingLevel;
        private bool worldLoaded;
        private bool previousRunInBackground;
        private string sessionLevel;
        private float sceneLoadedAt;
        private float readyAt;
        private float nextSnapshotAt;
        private int aiFixedTickCounter;
        private float lastAiSentTime;
        private float nextParkedAt;
        private float nextTimeSyncAt;
        private float nextPingAt;
        private float nextSwitchSyncAt;
        private float nextTargetsSyncAt;
        private int lastTargetsHash;
        private float lastClaimAt = -10f;
        private int pingSequence;
        private int nextTransferredTrainSeq = 1;
        private string clientTrainName;
        private int clientTrainColor;
        private Coroutine preparingClientTrain;
        private GameObject pendingClientTrain;
        private int nextLoadId;
        private int assignedLoadId;
        private bool hasPendingAssignedSpawn;
        private int assignedSpawnCur;
        private int assignedSpawnInc = 1;
        private Vector3 assignedSpawnPos;
        private Vector3 assignedSpawnPosRev;
        private readonly Dictionary<int, Vector3> recentAssignedSpawns = new Dictionary<int, Vector3>();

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
        private static readonly System.Reflection.FieldInfo FtPointsField =
            typeof(FreeTrain).GetField("points", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo FtPathAnalizerField =
            typeof(FreeTrain).GetField("pathanalizer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo FtStationBorderField =
            typeof(FreeTrain).GetField("station_border", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo FtPointsBlockField =
            typeof(FreeTrain).GetField("points_block", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo FtFirstAxisField =
            typeof(FreeTrain).GetField("first_axis", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.MethodInfo FtFirstAxisPosMethod =
            typeof(FreeTrain).GetMethod("first_axis_pos", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo CtrlUkazatelParentField =
            typeof(controls).GetField("ukazatel_pool_parent", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo MainTrainGrinderField =
            typeof(MainTrain).GetField("grinder", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo GrinderVolumeField =
            typeof(TrackRoughnessGrinder).GetField("volume", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo TcSnoplowAnimField =
            typeof(TrainCollisionMain).GetField("snoplowAnim", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo DtRepairRunningField =
            typeof(DummyTrain).GetField("repair_train_running", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo TdPoolField =
            typeof(TrackDamage).GetField("trackDamagePool", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.MethodInfo TdSetTrackDamageMethod =
            typeof(TrackDamage).GetMethod("SetTrackDamage", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo SdPoolField =
            typeof(Snowdrifts).GetField("snowdriftPool", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo RdgPoolField =
            typeof(RailDirtGenerator).GetField("raildirtPool", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        private float nextRoadEventsSyncAt, nextWorldRefresh;
        private int lastRoadEventsHash;
        private readonly HashSet<int> clientRoadDamageActive = new HashSet<int>();
        private readonly HashSet<int> clientRoadRoughnessActive = new HashSet<int>();
        private readonly HashSet<int> clientRoadSnowActive = new HashSet<int>();
        private readonly HashSet<int> clientRoadDirtActive = new HashSet<int>();

        private controls cachedCtrl;
        private Dictionary<string, FreeTrain> cachedAddedTrains;
        private readonly List<MainTrain> ownedTrains = new List<MainTrain>();
        private readonly Dictionary<UnityEngine.Object, byte> assignedSlots = new Dictionary<UnityEngine.Object, byte>();
        private readonly HashSet<byte> activeSentSlots = new HashSet<byte>();
        private readonly HashSet<byte> movingParkedSlots = new HashSet<byte>();
        // Native coupling changes the parent locomotive and its default livery.
        // Towed bodies retain the original host model independently of that parent.
        private readonly Dictionary<Rigidbody, string> towDescriptors = new Dictionary<Rigidbody, string>();
        private readonly Dictionary<Rigidbody, string> knownWagonSource = new Dictionary<Rigidbody, string>();
        private readonly Dictionary<Rigidbody, int> knownWagonTexVersion = new Dictionary<Rigidbody, int>();
        private readonly Dictionary<FreeTrain, Vector3> sceneFreeInitialPos = new Dictionary<FreeTrain, Vector3>();
        private readonly HashSet<FreeTrain> dirtySceneFreeTrains = new HashSet<FreeTrain>();
        private readonly HashSet<FreeTrain> hiddenSceneFreeTrains = new HashSet<FreeTrain>();
        private readonly Dictionary<int, string> cachedWagonDescriptors = new Dictionary<int, string>();
        private readonly Dictionary<int, int> cachedWagonDescriptorTexVer = new Dictionary<int, int>();
        private readonly Dictionary<int, string> cachedWagonDescriptorSource = new Dictionary<int, string>();
        private System.Collections.Concurrent.ConcurrentQueue<System.Action> mainThreadQueue =
            new System.Collections.Concurrent.ConcurrentQueue<System.Action>();
        private int worldGeneration;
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

        public MainTrain LastActiveTrain
        {
            get { return lastActiveTrain; }
        }

        public bool IsConnected
        {
            get { return Mode != LanMode.None; }
        }

        public bool IsLevelReady
        {
            get { return levelReady && (Mode != LanMode.Client || readySent); }
        }

        private void Awake()
        {
            Instance = this;
            Jobs = new Dispatch(this);
            Radio = new Voice(this);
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
            LocalAccessOpen = true;
            hasPendingAssignedSpawn = false;
            if (Instance == this) Instance = null;
        }

        private void OnApplicationQuit()
        {
            StopSession(null);
            LocalAccessOpen = true;
            hasPendingAssignedSpawn = false;
        }

        // ------------------------------------------------------------------ public API

        public bool StartHost(bool accessOpen = true)
        {
            StopSession(null);
            LocalAccessOpen = accessOpen;
            hasPendingAssignedSpawn = false;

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
            previousRunInBackground = Application.runInBackground;
            Application.runInBackground = true;

            levelReady = false;
            readySent = false;
            loadingLevel = false;
            worldLoaded = false;
            sessionLevel = null;
            readyAt = 0f;
            nextSnapshotAt = 0f;
            aiFixedTickCounter = 0;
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
                AccessOpen = LocalAccessOpen,
                Ready = false
            });

            SetStatus("Сервер запущен на порту " + Port + ".");
            return true;
        }

        public bool StartClient(bool accessOpen = true, string trainName = null, int trainColor = 0)
        {
            StopSession(null);
            LocalAccessOpen = accessOpen;
            hasPendingAssignedSpawn = false;

            // The host chooses the track. Send dimensions and power requirements, never
            // a resource path for the host to load from a remote player.
            ushort spawnLength = 0;
            MainTrain selected = null;
            if (!string.IsNullOrEmpty(trainName))
            {
                GameObject prefab = LoadTrainPrefabResource(trainName);
                if (prefab == null || (selected = prefab.GetComponent<MainTrain>()) == null ||
                    prefab.GetComponent<FreeTrain>() == null)
                {
                    SetStatus("Не найден выбранный поезд " + trainName);
                    return false;
                }
                float length = 0f;
                foreach (var wagon in prefab.GetComponentsInChildren<TrainCollisionMain>(true))
                    length += wagon.first_axis + wagon.second_axis + wagon.third_axis + 1f;
                spawnLength = (ushort)Mathf.Clamp(Mathf.CeilToInt(length + 25f), 70, 600);
            }

            NetClient newClient = new NetClient();
            newClient.Logger = Log;

            string error;
            if (!newClient.Connect(JoinAddress, Port, 4000, out error))
            {
                SetStatus("Не удалось подключиться: " + error);
                return false;
            }

            clientTrainName = trainName;
            clientTrainColor = trainColor;
            client = newClient;
            Mode = LanMode.Client;
            LocalPlayerId = -1;
            previousRunInBackground = Application.runInBackground;
            Application.runInBackground = true;

            levelReady = false;
            readySent = false;
            loadingLevel = false;
            worldLoaded = false;
            sessionLevel = null;
            readyAt = 0f;
            nextSnapshotAt = 0f;
            aiFixedTickCounter = 0;
            nextPingAt = 0f;
            hostPing = null;
            clientPings.Clear();
            Players.Clear();
            Chat.Clear();
            ghosts.Clear();
            if (aiSync != null) aiSync.Clear();

            lastHostPacketAt = Time.realtimeSinceStartup;
            client.Send(Protocol.Hello(PlayerName, spawnLength, selected != null && selected.is_electric,
                selected != null ? selected.electricity_type : (byte)0));
            SetStatus("Подключение к " + JoinAddress + ":" + Port + "...");
            return true;
        }

        public void StopSession(string reason)
        {
            LanPatches.RestoreRoomTrains();
            discovery.Dispose();
            rememberOnReady = false;
            EndConnectionTracking();
            clientTrainName = null;
            clientTrainColor = 0;
            hasPendingAssignedSpawn = false;
            assignedLoadId = 0;
            NetServer oldServer = server;
            server = null;
            if (oldServer != null)
            {
                try { oldServer.Stop(Protocol.Build(Protocol.MsgSessionEnd, null)); } catch { }
            }

            NetClient oldClient = client;
            client = null;
            if (oldClient != null)
            {
                try { oldClient.Stop(Protocol.Build(Protocol.MsgLeave, null)); } catch { }
            }

            if (Mode != LanMode.None) Application.runInBackground = previousRunInBackground;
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
            LanPatches.ClearSwitchTracking();
            ResetLevelTracking();
            if (ghosts != null) ghosts.Clear();
            if (aiSync != null) aiSync.Clear();

            if (!string.IsNullOrEmpty(reason))
            {
                SetStatus(reason);
            }
        }

        private void DiscardPendingTrain(GameObject go)
        {
            if (go == null) return;
            var ft = go.GetComponent<FreeTrain>();
            var ctrl = controls.CTRL;
            if (ft != null && ctrl != null && go.scene == ctrl.gameObject.scene)
            {
                var added = GetAddedTrains(ctrl);
                if (added != null && added.TryGetValue(go.name, out var item) && item == ft)
                    added.Remove(go.name);
                var wagons = WagonTcDictField?.GetValue(ctrl) as Dictionary<int, TrainCollisionMain>;
                if (wagons != null)
                {
                    foreach (var wagon in go.GetComponentsInChildren<TrainCollisionMain>(true))
                        if (wagons.TryGetValue(wagon.wagon_id, out var registered) && registered == wagon)
                            wagons.Remove(wagon.wagon_id);
                }
                ClearTrainIdFromPathAnalizer(PathAnalizer.PA, ft.train_id);
            }
            Destroy(go);
        }

        private void ResetLevelTracking()
        {
            Jobs.Reset();
            Radio?.Reset();
            worldGeneration++;
            ResetAudits();
            // Compressions already in progress keep their old queue until they finish.
            mainThreadQueue = new System.Collections.Concurrent.ConcurrentQueue<System.Action>();
            if (remoteRecoveryRunning)
            {
                remoteRecoveryRunning = false;
                try { if (controls.CTRL != null) controls.CTRL.recover_slider_control(0f, false); } catch { }
            }
            if (preparingClientTrain != null)
            {
                StopCoroutine(preparingClientTrain);
                preparingClientTrain = null;
            }
            DiscardPendingTrain(pendingClientTrain);
            pendingClientTrain = null;
            if (hasTraffic) ClearTraffic();
            hasTraffic = false;
            nextTrackAudit = nextTrafficAt = nextFullSwitchAt = 0f;
            unconfirmedTrack.Clear();
            nextUnconfirmedTrack.Clear();
            checkedOwners.Clear();
            checkedAiRoutes.Clear();
            occupiedTrack.Clear();
            ownedTrains.Clear();
            assignedSlots.Clear();
            activeSentSlots.Clear();
            movingParkedSlots.Clear();
            knownWagonSource.Clear();
            towDescriptors.Clear();
            wheelCache.Clear();
            turntableTarget = -1;
            knownWagonTexVersion.Clear();
            sceneFreeInitialPos.Clear();
            dirtySceneFreeTrains.Clear();
            hiddenSceneFreeTrains.Clear();
            cachedWagonDescriptors.Clear();
            cachedWagonDescriptorTexVer.Clear();
            cachedWagonDescriptorSource.Clear();
            cachedCtrl = null;
            cachedAddedTrains = null;
            lastSwitchStates = null;
            hasMovingParkedTrains = false;
            lastActiveTrain = null;
            lastAddedTrainCount = 0;
            lastAliveTrackedCount = 0;
            lastTargetsHash = 0;
            nextWorldRefresh = nextRoadEventsSyncAt = 0f;
            lastRoadEventsHash = 0;
            clientRoadDamageActive.Clear();
            clientWires.Clear();
            clientRoadRoughnessActive.Clear();
            clientRoadSnowActive.Clear();
            clientRoadDirtActive.Clear();
            recentAssignedSpawns.Clear();
            lastRecoveryAt = -999f;
            lastRecoveryExtraOffset = 0f;
            recentRecoveredPoints.Clear();
        }

        public void NotifyHostQuickRestart()
        {
            if (Mode != LanMode.Host || server == null) return;

            ResetLevelTracking();
            LanPatches.ClearSwitchTracking();
            if (ghosts != null) ghosts.Clear();
            if (aiSync != null) aiSync.Clear();

            readyAt = Time.realtimeSinceStartup;
            nextSnapshotAt = readyAt;
            Jobs.Begin();
            nextParkedAt = readyAt;
            nextMovingParkedAt = readyAt;
            nextSwitchSyncAt = readyAt + 0.5f;

            SeedSceneTrainsAndInitialPositions();
            InitSwitchSnapshotHost();

            ResetHostLoads();
            SetStatus("Мир перезапущен. Синхронизация клиентов...");
        }

        private void ResetHostLoads()
        {
            RemoveAbsentPlayers();
            byte[] resetMsg = Protocol.WorldReset();
            for (int i = 0; i < Players.Count; i++)
            {
                LanPlayer p = Players[i];
                if (p == null || p.IsHost || p.Load == LanPlayer.LoadState.Failed) continue;
                p.Load = LanPlayer.LoadState.Waiting;
                p.Ready = false;
                server.Send(p.SocketId, resetMsg);
            }
        }

        public void RequestClientRestart()
        {
            if (Mode != LanMode.Client || client == null || !readySent || Reconnecting) return;
            client.Send(Protocol.RequestRestart());
            SetStatus("Запрос перезапуска у хоста...");
        }

        public void SendChat(string text)
        {
            if (Reconnecting) return;
            text = Protocol.SafeChat(text);
            if (string.IsNullOrEmpty(text)) return;

            if (Mode == LanMode.Host && server != null)
            {
                string name = Protocol.SafeName(PlayerName);
                AddChat(0, name, text);
                server.Broadcast(Protocol.Chat(0, name, text));
            }
            else if (Mode == LanMode.Client && client != null)
            {
                string name = Protocol.SafeName(PlayerName);
                AddChat(LocalPlayerId, name, text);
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
            if (LogAction != null) LogAction(text);
            else Debug.Log("[ET-LAN] " + text);
        }

        public void ToggleLocalTrainAccess()
        {
            LocalAccessOpen = !LocalAccessOpen;
            LanPlayer self = FindPlayer(LocalPlayerId);
            if (self != null) self.AccessOpen = LocalAccessOpen;
            if (ghosts != null) ghosts.SetPlayerAccessOpen(LocalPlayerId, LocalAccessOpen);

            if (IsConnected && !Reconnecting)
            {
                SendToSession(Protocol.TrainAccess(LocalPlayerId, LocalAccessOpen));
            }
            SetStatus(LocalAccessOpen
                ? "Доступ к вашему поезду: Открыт (Open Train)"
                : "Доступ к вашему поезду: Закрыт (Close Train)");
        }

        // ------------------------------------------------------------------ update

        private void Update()
        {
            if (ghosts == null) return;
            Radio.Update();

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
            if (!UpdateConnections(now)) return;
            if (now >= nextPingAt && (Mode == LanMode.Host || LocalPlayerId >= 0))
            {
                nextPingAt = now + 2f;
                SendPings();
            }

            if (preparingClientTrain != null) return;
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

            if (!levelReady || preparingClientTrain != null) return;
            if (Mode == LanMode.Host) discovery.Answer(this, now);

            controls ctrl = controls.CTRL;
            if (!Reconnecting && ctrl != null && !LanPatches.IsGamePaused(ctrl) && Time.timeScale < 0.99f)
            {
                Time.timeScale = 1f;
                AudioListener.pause = false;
            }
            MainTrain train = ctrl != null ? ctrl.train : null;
            if (train != null)
            {
                if (train != lastActiveTrain)
                {
                    NotifyLocalTrainSwitched(lastActiveTrain, train);
                    LanPatches.EnsureMainTrainRuntimeRefs(train);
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

            if (Mode == LanMode.Host && ctrl != null && now >= nextTargetsSyncAt)
            {
                nextTargetsSyncAt = now + 0.5f;
                SyncTargetsHost(ctrl, false);
            }

            if (Mode == LanMode.Client) SyncTurntable(false);
            if (now >= nextRoadEventsSyncAt)
            {
                if (Mode == LanMode.Host)
                {
                    nextRoadEventsSyncAt = now + 0.5f;
                    SyncTurntable(false);
                    bool refresh = now >= nextWorldRefresh;
                    if (refresh)
                    {
                        nextWorldRefresh = now + 8f;
                        SendSceneCargo();
                        SyncTargetsHost(ctrl, true);
                    }
                    SyncRoadEventsHost(refresh);
                }
                else if (Mode == LanMode.Client)
                {
                    nextRoadEventsSyncAt = now + 0.4f;
                    CheckClientRoadEventsFixed();
                }
            }

            AuditSession(now);
            Jobs.Tick(now);
            ghosts.Update();
            SyncTraffic(now, train);
            if (Mode == LanMode.Client && aiSync != null)
            {
                aiSync.UpdateClient(InterpolationDelay);
            }
        }

        private void FixedUpdate()
        {
            if (Mode != LanMode.Host || !levelReady || aiSync == null) return;
            controls ctrl = controls.CTRL;
            if (ctrl == null) return;

            int stride = AiSnapshotRate >= 40 ? 1 : 2; // 25 Hz on 50 Hz FixedUpdate
            aiFixedTickCounter++;
            if (aiFixedTickCounter < stride) return;
            aiFixedTickCounter = 0;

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
                float stamp = Time.fixedUnscaledTime;
                if (stamp <= lastAiSentTime) stamp = lastAiSentTime + 0.001f;
                lastAiSentTime = stamp;
                for (int offset = 0; offset < batch.Count; offset += Protocol.MaxAiPerBatch)
                {
                    // This batch is a partial update. Only another batch with the same
                    // trains can replace it. A despawn may be sent just once, so retain it.
                    var ids = new uint[Math.Min(Protocol.MaxAiPerBatch, batch.Count - offset)];
                    for (int i = 0; i < ids.Length; i++)
                    {
                        var sample = batch[offset + i];
                        if (!sample.Active)
                        {
                            ids = null;
                            break;
                        }
                        ids[i] = sample.NetworkId;
                    }
                    BroadcastToReady(Protocol.AiTrains(stamp, batch, offset), -1, ids);
                }
            }
        }

        private bool CheckLevelReady()
        {
            if (Mode == LanMode.Client && !worldLoaded) return false;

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
            Jobs.Begin();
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
                ClearTraffic();
                // Switch callbacks during LoadData refer to the host's trains.
                ownedTrains.Clear();
                lastActiveTrain = null;
                HideHostParkedCopies();
                CleanupClientDuplicateAddedTrains();
                if (!hasPendingAssignedSpawn)
                {
                    StopSession("Хост не нашёл свободный путь для вашего поезда.");
                    return;
                }
                if (!string.IsNullOrEmpty(clientTrainName))
                {
                    preparingClientTrain = StartCoroutine(PrepareClientTrain());
                    return;
                }
                ApplyAssignedSpawnIfPending();
                SendClientReady();
            }
        }

        private void SendClientReady()
        {
            if (ghosts != null && controls.CTRL != null) ghosts.SetTemplate(controls.CTRL.train);
            LanPlayer self = FindPlayer(LocalPlayerId);
            if (self != null) self.Ready = true;
            if (!readySent && client != null)
            {
                client.Send(Protocol.Ready(assignedLoadId));
                readySent = true;
                if (rememberOnReady)
                {
                    rememberOnReady = false;
                    ConnectionHistory.Remember(JoinAddress, Port, FindPlayer(0)?.Name);
                }
            }
            SetStatus("Мир загружен. Вы в игре.");
        }

        private System.Collections.IEnumerator PrepareClientTrain()
        {
            // Complete the host save first. Its wagon IDs and route belong to the host's consist.
            yield return null;
            var data = new TrainTransferData
            {
                SourceName = clientTrainName,
                TextureVersion = clientTrainColor,
                Cur = assignedSpawnCur,
                Increment = assignedSpawnInc != 0 ? assignedSpawnInc : 1,
                Pos = assignedSpawnPos
            };
            hasPendingAssignedSpawn = false;
            bool switched = false;
            var prepare = InstantiateAndRestoreTrainCoroutine(data, "_custom_net_" + LocalPlayerId + "_", true,
                (go, ft, mt) =>
                {
                    controls ctrl = controls.CTRL;
                    MainTrain old = ctrl.train;
                    mt.enabled = false;
                    mt.train_disabled = false;
                    mt.freetrain = mt.freetrainMirror = ft;
                    ft.maintrainMirror = mt;
                    ft.allow_train_switch = true;
                    mt.MaintrainToFreetrain(true);
                    pendingClientTrain = null;
                    // Never advertise the local copy of the host as a parked player train.
                    if (old.raildirtclean_train) old.EnableRailCleaner(false);
                    old.enabled = false;
                    old.StopAllCoroutines();
                    for (int i = 0; i < old.Real_wagon_count && i < old.wagon.Length; i++)
                        if (old.wagon[i] != null) old.wagon[i].gameObject.SetActive(false);
                    if (old.freetrainMirror != null)
                    {
                        old.freetrainMirror.enabled = false;
                        hiddenSceneFreeTrains.Add(old.freetrainMirror);
                        dirtySceneFreeTrains.Remove(old.freetrainMirror);
                    }
                    if (PathAnalizer.PA != null && old.train_id >= 0)
                        ClearTrainIdFromPathAnalizer(PathAnalizer.PA, old.train_id, true);
                    Physics.SyncTransforms();
                    FinishTrainSwitch(ctrl, old, mt);
                    ownedTrains.Remove(old);
                    switched = true;
                }, freshStart: true);

            // The initializer yields for Unity Start. Do not send a snapshot or Ready in between.
            while (true)
            {
                try
                {
                    if (!prepare.MoveNext()) break;
                }
                catch (Exception ex)
                {
                    Log("Client train initialization failed: " + ex);
                    break;
                }
                yield return prepare.Current;
            }
            preparingClientTrain = null;
            if (!switched)
            {
                StopSession("Не удалось создать выбранный поезд " + data.SourceName);
                yield break;
            }
            SendClientReady();
        }

        public void NotifyLocalTrainSwitched(MainTrain oldTrain, MainTrain newTrain)
        {
            if (newTrain != null && newTrain == oldTrain && lastActiveTrain == newTrain) return;
            GhostCollisionGraceUntil = Time.realtimeSinceStartup + 1.5f;
            if (oldTrain != null && newTrain != null && oldTrain != newTrain && !oldTrain.enabled &&
                oldTrain.train_id != newTrain.train_id && ReservedField?.GetValue(oldTrain) is true)
            {
                PathAnalizer pa = PathAnalizer.PA;
                int point = oldTrain.last_reserved_next_block_point;
                if (pa != null && point >= 0 && point < pa.points_block.Length)
                    pa.dereserve(point, oldTrain.train_id);
                ReservedField.SetValue(oldTrain, false);
            }
            if (oldTrain != null && !ownedTrains.Contains(oldTrain) && ownedTrains.Count < 16)
            {
                ownedTrains.Add(oldTrain);
            }
            if (newTrain != null && !ownedTrains.Contains(newTrain) && ownedTrains.Count < 16)
            {
                ownedTrains.Add(newTrain);
            }
            if (newTrain != null)
            {
                byte oldMtSlot;
                if (assignedSlots.TryGetValue(newTrain, out oldMtSlot))
                {
                    assignedSlots.Remove(newTrain);
                    activeSentSlots.Remove(oldMtSlot);
                    if (oldMtSlot != 0) SendRemoveSlot(oldMtSlot);
                }
                if (newTrain.freetrainMirror != null)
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
            }
            if (newTrain != null && ghosts != null)
            {
                ghosts.DisarmCollidersNear(newTrain);
            }
            lastActiveTrain = newTrain;
            // Immediately sync parked oldTrain slot so peers see it as freed/parked without waiting 1s.
            nextParkedAt = Time.realtimeSinceStartup;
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
                    // A loaded game can already have a different active locomotive.
                    if (Mode == LanMode.Host && mt.base_train && mt != ctrl.train &&
                        IsTrainAlive(mt) && !ownedTrains.Contains(mt)) ownedTrains.Add(mt);
                    string src = ResolveBaseTrainName(mt.gameObject);
                    if (string.IsNullOrEmpty(src) && mt.base_train && string.Equals(mt.gameObject.name, "train", StringComparison.Ordinal))
                    {
                        src = baseTrainModel;
                    }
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
                        if (!ft.base_train && ft.wagon != null && ft.wagon.Length > 0 && ft.Real_wagon_count > 0 && ft.wagon[0] != null)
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
                if (ft.wagon != null && ft.wagon.Length > 0 && ft.Real_wagon_count > 0 && IsOwnedWagon(ft.wagon[0]))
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
            if (Time.realtimeSinceStartup - readyAt < 0.25f) return;

            for (int i = 0; i < Players.Count; i++)
            {
                LanPlayer player = Players[i];
                if (player.IsHost || player.Load != LanPlayer.LoadState.Waiting) continue;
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
            if (mt == null || !mt.gameObject.activeInHierarchy || mt.wagon == null || mt.wagon.Length == 0 || mt.Real_wagon_count <= 0)
            {
                return false;
            }
            if (mt.train_collided && (mt.enabled || (mt.freetrainMirror != null && mt.freetrainMirror.enabled)))
            {
                return true;
            }
            return mt.wagon[0] != null && mt.wagon[0].gameObject.activeInHierarchy &&
                (mt.enabled || (mt.freetrainMirror != null && mt.freetrainMirror.enabled));
        }

        private static bool IsFreeTrainAlive(FreeTrain ft)
        {
            if (ft == null || !ft.enabled || !ft.gameObject.activeInHierarchy || ft.wagon == null || ft.wagon.Length == 0 || ft.Real_wagon_count <= 0)
            {
                return false;
            }
            if (ft.train_collided)
            {
                return true;
            }
            return ft.wagon[0] != null && ft.wagon[0].gameObject.activeInHierarchy;
        }

        private bool IsTrackedFreeTrain(FreeTrain ft)
        {
            return IsFreeTrainAlive(ft) && !hiddenSceneFreeTrains.Contains(ft);
        }

        private bool IsOwnedMirror(FreeTrain ft)
        {
            MainTrain mt = ft != null ? ft.GetComponent<MainTrain>() : null;
            return mt != null && ownedTrains.Contains(mt);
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
                    if (IsTrackedFreeTrain(ft)) aliveCount++;
                }
            }
            if (ctrl != null && ctrl.freetrainpool != null)
            {
                for (int i = 0; i < ctrl.freetrainpool.Length; i++)
                {
                    if (IsTrackedFreeTrain(ctrl.freetrainpool[i])) aliveCount++;
                }
            }
            if (Mode == LanMode.Host) ScanDirtySceneFreeTrains(ctrl);
            foreach (FreeTrain ft in dirtySceneFreeTrains)
            {
                if (IsTrackedFreeTrain(ft) && !IsOwnedMirror(ft)) aliveCount++;
            }
            return aliveCount != lastAliveTrackedCount;
        }

        private void ScanDirtySceneFreeTrains(controls ctrl)
        {
            if (!IsConnected || ctrl == null) return;
            GameObject[] sceneTrains = GetSceneTrains(ctrl);
            if (sceneTrains == null) return;
            for (int i = 0; i < sceneTrains.Length; i++)
            {
                GameObject go = sceneTrains[i];
                if (go == null) continue;
                FreeTrain ft = go.GetComponent<FreeTrain>();
                if (ft == null || ft.base_train || ft.wagon == null || ft.wagon.Length == 0 || ft.Real_wagon_count <= 0) continue;
                if (hiddenSceneFreeTrains.Contains(ft)) continue;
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

        // Send one final snapshot on the moving-to-stopped transition, even between full syncs.
        private bool ShouldSendParked(byte slot, bool moving, bool includeStationary)
        {
            if (moving)
            {
                movingParkedSlots.Add(slot);
                return true;
            }
            return movingParkedSlots.Remove(slot) || includeStationary;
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
                if (activeTrain != null && activeTrain.wagon != null && parked.wagon != null &&
                    parked.Real_wagon_count > 0 && parked.wagon[0] != null &&
                    Array.IndexOf(activeTrain.wagon, parked.wagon[0], 0,
                        Mathf.Min(activeTrain.Real_wagon_count, activeTrain.wagon.Length)) >= 0) continue;

                byte slot = GetOrAssignSlot(parked, 1, 15);
                if (slot == 0) continue;
                currentSlots.Add(slot);

                FreeTrain mirror = (!parked.enabled && parked.freetrainMirror != null && parked.freetrainMirror.enabled)
                    ? parked.freetrainMirror
                    : null;
                float spd = mirror != null ? mirror.speed : parked.speed;
                bool moving = Mathf.Abs(spd) > 0.01f;
                if (moving) anyMoving = true;

                if (ShouldSendParked(slot, moving, includeStationary))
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
                    SyncFreeTrainEntry(ft, 16, 199, includeStationary, currentSlots, ref aliveCount, ref anyMoving);
                }
            }

            if (ctrl != null && ctrl.freetrainpool != null)
            {
                for (int i = 0; i < ctrl.freetrainpool.Length; i++)
                {
                    SyncFreeTrainEntry(ctrl.freetrainpool[i], 16, 199, includeStationary, currentSlots, ref aliveCount, ref anyMoving);
                }
            }

            ScanDirtySceneFreeTrains(ctrl);
            foreach (FreeTrain ft in dirtySceneFreeTrains)
            {
                if (IsOwnedMirror(ft)) continue;
                SyncFreeTrainEntry(ft, 200, 250, includeStationary, currentSlots, ref aliveCount, ref anyMoving);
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

                // Destroyed Unity objects compare equal to null but remain dictionary keys.
                // Reclaim their slots even when the original train is no longer enumerated.
                List<UnityEngine.Object> obsolete = null;
                foreach (var pair in assignedSlots)
                {
                    if (pair.Key != null && currentSlots.Contains(pair.Value)) continue;
                    if (obsolete == null) obsolete = new List<UnityEngine.Object>();
                    obsolete.Add(pair.Key);
                }
                if (obsolete != null)
                    foreach (var key in obsolete) assignedSlots.Remove(key);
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
            if (!IsTrackedFreeTrain(ft))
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

            bool moving = Mathf.Abs(ft.speed) > 0.01f;
            if (moving) anyMoving = true;

            if (ShouldSendParked(slot, moving, includeStationary))
            {
                PlayerSnapshot snap = CaptureFreeTrainSnapshot(ft, slot);
                if (snap != null) SendSnapshot(snap);
            }
        }

        private void SendRemoveSlot(byte slot)
        {
            movingParkedSlots.Remove(slot);
            sentSnapshots.Remove(slot);
            if (LocalPlayerId < 0) return;
            SendToSession(Protocol.RemoveSlot(LocalPlayerId, slot));
        }

        public void NotifyFreeTrainRemovedFromMap(FreeTrain ft)
        {
            if (!IsConnected || ft == null) return;

            GhostCollisionGraceUntil = Time.realtimeSinceStartup + 2.0f;
            controls ctrl = controls.CTRL;
            if (ctrl != null && ctrl.train != null && ghosts != null)
            {
                ghosts.DisarmCollidersNear(ctrl.train);
            }

            if (ctrl != null)
            {
                ClearRepairSignsForTrain(ctrl, ft.wagon_tc, ft.Real_wagon_count);
                Dictionary<int, TrainCollisionMain> tcDict =
                    WagonTcDictField != null ? (WagonTcDictField.GetValue(ctrl) as Dictionary<int, TrainCollisionMain>) : null;
                if (tcDict != null)
                {
                    try { ft.RemoveWagonsFromDictionary(ref tcDict); } catch { }
                }
            }

            PathAnalizer pa = PathAnalizer.PA;
            if (pa != null) ClearTrainIdFromPathAnalizer(pa, ft.train_id);

            byte slot;
            if (assignedSlots.TryGetValue(ft, out slot))
            {
                assignedSlots.Remove(ft);
                activeSentSlots.Remove(slot);
                if (slot > 0) SendRemoveSlot(slot);
            }

            MainTrain mt = ft.GetComponent<MainTrain>();
            if (mt != null)
            {
                if (pa != null) ClearTrainIdFromPathAnalizer(pa, mt.train_id);
                ownedTrains.Remove(mt);
                byte mtSlot;
                if (assignedSlots.TryGetValue(mt, out mtSlot))
                {
                    assignedSlots.Remove(mt);
                    activeSentSlots.Remove(mtSlot);
                    if (mtSlot > 0) SendRemoveSlot(mtSlot);
                }
            }

            dirtySceneFreeTrains.Remove(ft);
            hiddenSceneFreeTrains.Add(ft);

            Vector3 pos = (ft.wagon != null && ft.Real_wagon_count > 0 && ft.wagon[0] != null)
                ? ft.wagon[0].transform.position
                : ft.pos;
            byte[] msg = Protocol.RemoveSceneTrain(ft.gameObject.name, pos);
            if (Mode == LanMode.Host)
            {
                BroadcastToReady(msg, -1);
            }
            else if (Mode == LanMode.Client && client != null)
            {
                client.Send(msg);
            }
        }

        public void RequestRemoveAiFromMap(DummyTrain dt)
        {
            if (!IsConnected || dt == null) return;
            Vector3 pos = (dt.wagon != null && dt.Real_wagon_count > 0 && dt.wagon[0] != null)
                ? dt.wagon[0].transform.position
                : dt.pos;
            string taggedName = "__AI__:" + dt.name;
            if (Mode == LanMode.Host)
            {
                HandleRemoveSceneTrain(taggedName, pos, -1);
            }
            else if (Mode == LanMode.Client && client != null)
            {
                client.Send(Protocol.RemoveSceneTrain(taggedName, pos));
                SetStatus("Запрос удаления ИИ-поезда отправлен хосту.");
            }
        }

        public void TryPromptDeleteAi(controls ctrl, DummyTrain dt)
        {
            if (ctrl == null || dt == null) return;
            ctrl.dialog_window(
                "ИИ поезд #" + dt.train_id,
                LocalDictionary.dictionary != null && LocalDictionary.dictionary.ContainsKey("removefrommap")
                    ? LocalDictionary.dictionary["removefrommap"]
                    : "Удалить с карты",
                LocalDictionary.dictionary != null && LocalDictionary.dictionary.ContainsKey("cancel")
                    ? LocalDictionary.dictionary["cancel"]
                    : "Отмена",
                () =>
                {
                    RequestRemoveAiFromMap(dt);
                    ctrl.close_dialog_window();
                },
                ctrl.close_dialog_window,
                true,
                false,
                -1,
                true);
        }

        public void TryPromptDeleteCrashedGhost(controls ctrl, int ownerId, byte slot)
        {
            if (ctrl == null || ghosts == null) return;
            GhostTrain ghost;
            if (!ghosts.TryGetGhost(ownerId, slot, out ghost) || !ghost.Collided) return;

            if (slot == 0)
            {
                SetStatus("Игрок в этом поезде — поднимите его восстановительным поездом.");
                return;
            }

            Vector3 headPos;
            Quaternion headRot;
            if (!ghost.TryGetHeadTransform(out headPos, out headRot)) return;

            string removeText = (LocalDictionary.dictionary != null && LocalDictionary.dictionary.ContainsKey("removefrommap"))
                ? LocalDictionary.dictionary["removefrommap"]
                : "Удалить с карты";
            string cancelText = (LocalDictionary.dictionary != null && LocalDictionary.dictionary.ContainsKey("cancel"))
                ? LocalDictionary.dictionary["cancel"]
                : "Отмена";

            ctrl.dialog_window(
                "Удалить сошедший состав с карты?",
                removeText,
                cancelText,
                () =>
                {
                    ghosts.RemoveSlot(ownerId, slot);
                    byte[] msg = Protocol.RemoveSceneTrain(ghost.CurrentTrainName ?? "", headPos);
                    if (Mode == LanMode.Host)
                    {
                        BroadcastToReady(msg, -1);
                    }
                    else if (Mode == LanMode.Client && client != null)
                    {
                        client.Send(msg);
                    }
                    ctrl.close_dialog_window();
                },
                ctrl.close_dialog_window,
                true,
                false,
                -1,
                true);
        }

        private void HandleRemoveSceneTrain(string trainName, Vector3 pos, int senderId)
        {
            controls ctrl = controls.CTRL;
            if (ctrl == null) return;

            GhostCollisionGraceUntil = Time.realtimeSinceStartup + 2.0f;
            if (ctrl.train != null && ghosts != null) ghosts.DisarmCollidersNear(ctrl.train);

            if (!string.IsNullOrEmpty(trainName) && trainName.StartsWith("__AI__:", StringComparison.Ordinal))
            {
                if (Mode == LanMode.Host)
                {
                    string aiName = trainName.Substring(7);
                    DummyTrain dt = null;
                    if (aiSync == null || !aiSync.TryGetAi(aiName, out dt) || dt == null)
                    {
                        DummyTrain[] allDts = UnityEngine.Object.FindObjectsOfType<DummyTrain>(true);
                        float bestSq = 225f;
                        for (int i = 0; i < allDts.Length; i++)
                        {
                            DummyTrain cand = allDts[i];
                            if (cand == null || cand.train_hidden) continue;
                            float sq = (cand.pos - pos).sqrMagnitude;
                            if (sq <= bestSq)
                            {
                                bestSq = sq;
                                dt = cand;
                            }
                        }
                    }
                    if (dt != null)
                    {
                        ClearRepairSignsForTrain(ctrl, dt.wagon_tc, dt.Real_wagon_count);
                        dt.StopAllCoroutines();
                        dt.train_collided = false;
                        if (DtRepairRunningField != null)
                        {
                            try { DtRepairRunningField.SetValue(dt, false); } catch { }
                        }
                        dt.Hide_Train();
                        NotifyHostAiChanged();
                    }
                }
                return;
            }

            bool hiddenAny = false;
            // First try strict name + pos, then any matching FreeTrain / owned parked train by position.
            for (int pass = 0; pass < 2 && !hiddenAny; pass++)
            {
                bool requireName = pass == 0;
                for (int i = ownedTrains.Count - 1; i >= 0 && !hiddenAny; i--)
                {
                    MainTrain mt = ownedTrains[i];
                    if (mt == null || mt == ctrl.train) continue;
                    if (mt.freetrainMirror != null && TryHideMatchingFreeTrain(ctrl, mt.freetrainMirror, trainName, pos, requireName))
                    {
                        hiddenAny = true;
                    }
                }
                GameObject[] sceneTrains = GetSceneTrains(ctrl);
                if (sceneTrains != null && !hiddenAny)
                {
                    for (int i = 0; i < sceneTrains.Length; i++)
                    {
                        GameObject go = sceneTrains[i];
                        if (go == null) continue;
                        if (TryHideMatchingFreeTrain(ctrl, go.GetComponent<FreeTrain>(), trainName, pos, requireName))
                        {
                            hiddenAny = true;
                            break;
                        }
                    }
                }
                Dictionary<string, FreeTrain> added = GetAddedTrains(ctrl);
                if (added != null && !hiddenAny)
                {
                    foreach (FreeTrain ft in added.Values)
                    {
                        if (TryHideMatchingFreeTrain(ctrl, ft, trainName, pos, requireName))
                        {
                            hiddenAny = true;
                            break;
                        }
                    }
                }
                if (ctrl.freetrainpool != null && !hiddenAny)
                {
                    for (int i = 0; i < ctrl.freetrainpool.Length; i++)
                    {
                        if (TryHideMatchingFreeTrain(ctrl, ctrl.freetrainpool[i], trainName, pos, requireName))
                        {
                            hiddenAny = true;
                            break;
                        }
                    }
                }
            }

            if (Mode == LanMode.Host && senderId >= 0)
            {
                BroadcastToReady(Protocol.RemoveSceneTrain(trainName, pos), senderId);
            }
        }

        private bool TryHideMatchingFreeTrain(controls ctrl, FreeTrain ft, string trainName, Vector3 pos, bool requireName)
        {
            if (ft == null || !ft.enabled) return false;
            if (ctrl != null && ctrl.train != null && ft == ctrl.train.freetrainMirror) return false;
            if (requireName && !string.IsNullOrEmpty(trainName) && !string.Equals(ft.gameObject.name, trainName, StringComparison.Ordinal))
            {
                return false;
            }
            Vector3 ftPos = (ft.wagon != null && ft.Real_wagon_count > 0 && ft.wagon[0] != null)
                ? ft.wagon[0].transform.position
                : ft.pos;
            if ((ftPos - pos).sqrMagnitude > 225f) return false;

            hiddenSceneFreeTrains.Add(ft);
            dirtySceneFreeTrains.Remove(ft);
            byte fSlot;
            if (assignedSlots.TryGetValue(ft, out fSlot))
            {
                assignedSlots.Remove(ft);
                activeSentSlots.Remove(fSlot);
                if (fSlot > 0) SendRemoveSlot(fSlot);
            }

            MainTrain mt = ft.GetComponent<MainTrain>();
            if (mt != null)
            {
                ownedTrains.Remove(mt);
                byte mSlot;
                if (assignedSlots.TryGetValue(mt, out mSlot))
                {
                    assignedSlots.Remove(mt);
                    activeSentSlots.Remove(mSlot);
                    if (mSlot > 0) SendRemoveSlot(mSlot);
                }
            }

            PathAnalizer pa = PathAnalizer.PA;
            if (pa != null)
            {
                ClearTrainIdFromPathAnalizer(pa, ft.train_id);
                if (mt != null) ClearTrainIdFromPathAnalizer(pa, mt.train_id);
            }
            ClearRepairSignsForTrain(ctrl, ft.wagon_tc, ft.Real_wagon_count);

            Dictionary<int, TrainCollisionMain> tcDict =
                WagonTcDictField != null ? (WagonTcDictField.GetValue(ctrl) as Dictionary<int, TrainCollisionMain>) : null;
            if (tcDict != null)
            {
                try { ft.RemoveWagonsFromDictionary(ref tcDict); } catch { }
            }
            ft.StopAllCoroutines();
            ft.train_collided = false;
            ft.repair_train_running = false;
            ft.Hide_Train();
            return true;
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

        private bool IsUserAddedFreeTrain(FreeTrain ft)
        {
            if (ft == null) return false;
            controls ctrl = controls.CTRL;
            Dictionary<string, FreeTrain> added = GetAddedTrains(ctrl);
            if (added == null) return false;
            foreach (FreeTrain entry in added.Values)
            {
                if (entry == ft) return true;
            }
            return false;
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
            if (mt != null)
            {
                return true;
            }
            if (ft.wagon_tc != null)
            {
                int count = Mathf.Min(ft.Real_wagon_count, ft.wagon_tc.Length);
                for (int i = 0; i < count; i++)
                {
                    TrainCollisionMain tc = ft.wagon_tc[i];
                    if (tc != null && tc.is_mt_train && tc.mt_this_train != null)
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

        private static readonly Dictionary<string, bool> PrefabExistsCache = new Dictionary<string, bool>(StringComparer.Ordinal);

        private static GameObject LoadTrainPrefabResource(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string prefabPath = name.Contains("FreeTrain") ? ("prefab/" + name) : name;
            GameObject prefab = Resources.Load(prefabPath) as GameObject;
            if (prefab == null) prefab = Resources.Load(name) as GameObject;
            return prefab;
        }

        private static bool DoesPrefabExist(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            bool exists;
            if (PrefabExistsCache.TryGetValue(name, out exists)) return exists;
            exists = LoadTrainPrefabResource(name) != null;
            PrefabExistsCache[name] = exists;
            return exists;
        }

        private static string ResolveTrainPrefabName(MainTrain mt, FreeTrain ft)
        {
            if (ft != null && !string.IsNullOrEmpty(ft.sourceName) && !GhostTrain.IsRuntimePoolOrGenericTrainName(ft.sourceName))
            {
                string cleanFtSrc = ResolveCleanPrefabString(ft.sourceName);
                if (!string.IsNullOrEmpty(cleanFtSrc) && DoesPrefabExist(cleanFtSrc)) return cleanFtSrc;
            }
            if (mt != null)
            {
                string mtName = ResolveBaseTrainName(mt.gameObject);
                if (!string.IsNullOrEmpty(mtName) && DoesPrefabExist(mtName)) return mtName;
                if (mt.base_train &&
                    string.Equals(mt.gameObject.name, "train", StringComparison.Ordinal) &&
                    ObjectsGenerator.OG != null &&
                    !string.IsNullOrEmpty(ObjectsGenerator.OG.Main_train_name) &&
                    DoesPrefabExist(ObjectsGenerator.OG.Main_train_name))
                {
                    return ObjectsGenerator.OG.Main_train_name;
                }
            }
            if (ft != null)
            {
                string ftName = ResolveBaseTrainName(ft.gameObject);
                if (!string.IsNullOrEmpty(ftName) && DoesPrefabExist(ftName)) return ftName;
                if (ft.base_train &&
                    string.Equals(ft.gameObject.name, "train", StringComparison.Ordinal) &&
                    ObjectsGenerator.OG != null &&
                    !string.IsNullOrEmpty(ObjectsGenerator.OG.Main_train_name) &&
                    DoesPrefabExist(ObjectsGenerator.OG.Main_train_name))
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

        private static uint ComputeTrainNetworkId(int playerId, byte slot)
        {
            return (uint)((playerId + 1) * 1000 + slot);
        }

        private PlayerSnapshot CaptureFreeTrainSnapshot(FreeTrain ft, byte trainSlot)
        {
            if (ft == null || ft.wagon == null || ft.Real_wagon_count <= 0) return null;

            MainTrain mirrorMt = ft.GetComponent<MainTrain>();
            string trainName = ResolveTrainPrefabName(mirrorMt, ft);
            int effTexVer = ft.texture_version != 0
                ? ft.texture_version
                : (mirrorMt != null ? mirrorMt.texture_version : 0);
            SeedKnownWagonMetadata(ft.wagon, ft.wagon_tc, ft.Real_wagon_count, trainName, effTexVer, mirrorMt);

            if (string.IsNullOrEmpty(trainName) && ft.wagon_tc != null && ft.wagon_tc.Length > 0)
            {
                trainName = ResolveWagonSourceName(ft.wagon[0], ft.wagon_tc[0]);
            }

            List<WagonTransform> wagons;
            List<string> visualNames;
            List<byte> doorAnims;
            List<sbyte> doorSides;
            BuildWagonsAndDescriptors(ft.wagon, ft.wagon_tc, ft.Real_wagon_count, mirrorMt, ft, effTexVer, null,
                out wagons, out visualNames, out doorAnims, out doorSides);
            if (wagons.Count == 0) return null;

            float doorAnim = ft.door_anim;
            for (int i = 0; i < doorAnims.Count; i++)
            {
                float wAnim = doorAnims[i] / 255f;
                if (wAnim > doorAnim) doorAnim = wAnim;
            }

            float ftSnowplowAnim = 0f;
            if (ft.wagon_tc != null)
            {
                for (int i = 0; i < ft.Real_wagon_count && i < ft.wagon_tc.Length; i++)
                {
                    TrainCollisionMain wtc = ft.wagon_tc[i];
                    if (wtc == null) continue;
                    if (wtc.snowplow_wagon && TcSnoplowAnimField != null)
                    {
                        try
                        {
                            float[] sa = TcSnoplowAnimField.GetValue(wtc) as float[];
                            if (sa != null && sa.Length >= 4)
                            {
                                ftSnowplowAnim = Mathf.Max(ftSnowplowAnim, Mathf.Max(sa[0], sa[2]));
                            }
                        }
                        catch { }
                    }
                }
            }

            return new PlayerSnapshot
            {
                NetworkId = ComputeTrainNetworkId(LocalPlayerId, trainSlot),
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
                DieselPoint = ParkedDieselPoint(ft),
                AccessOpen = (trainSlot <= 15 || IsUserAddedFreeTrain(ft)) ? LocalAccessOpen : true,
                RepairMode = 0f,
                RepairType = 0,
                RailCleanerActive = false,
                GrinderActive = false,
                SnowplowActive = false,
                SnowplowAnim = ftSnowplowAnim,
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

            byte repairType = 0;
            bool railCleanerActive = train.raildirtclean_train && !train.train_collided && train.GetRailCleanStatus();
            bool grinderActive = false;
            if (train.grinding_train && !train.train_collided && train.GetGrinderStatus())
            {
                float gVol = 0f;
                object grinderObj = MainTrainGrinderField != null ? MainTrainGrinderField.GetValue(train) : null;
                if (grinderObj != null && GrinderVolumeField != null)
                {
                    try { gVol = (float)GrinderVolumeField.GetValue(grinderObj); } catch { }
                }
                grinderActive = grinderObj != null ? (gVol > 0.01f) : (train.speed > 0.05f && train.speed < 8.5f);
            }

            float snowplowAnim = train.contains_snowplow_wagon ? Mathf.Clamp01(train.snowplow_mode) : 0f;
            bool snowplowLowered = false;
            if (train.wagon_tc != null)
            {
                for (int i = 0; i < train.Real_wagon_count && i < train.wagon_tc.Length; i++)
                {
                    TrainCollisionMain wtc = train.wagon_tc[i];
                    if (wtc == null) continue;
                    if (train.contains_repair_wagon && wtc.repair_wagon && repairType == 0)
                    {
                        repairType = (byte)Mathf.Clamp(wtc.repair_type, 0, 255);
                    }
                    if (train.contains_snowplow_wagon && wtc.snowplow_wagon && TcSnoplowAnimField != null)
                    {
                        try
                        {
                            float[] sa = TcSnoplowAnimField.GetValue(wtc) as float[];
                            if (sa != null && sa.Length >= 4)
                            {
                                snowplowAnim = Mathf.Max(snowplowAnim, Mathf.Max(sa[0], sa[2]));
                                if (sa[1] > 0.99f || sa[3] > 0.99f) snowplowLowered = true;
                            }
                        }
                        catch { }
                    }
                }
            }
            bool snowplowActive = train.contains_snowplow_wagon && !train.train_collided && snowplowLowered && train.speed > 0.5f;

            return new PlayerSnapshot
            {
                NetworkId = ComputeTrainNetworkId(LocalPlayerId, trainSlot),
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
                AccessOpen = trainSlot <= 15 ? LocalAccessOpen : true,
                RepairMode = train.contains_repair_wagon ? Mathf.Clamp01(train.repair_mode) : 0f,
                RepairType = repairType,
                RailCleanerActive = railCleanerActive,
                GrinderActive = grinderActive,
                SnowplowActive = snowplowActive,
                SnowplowAnim = snowplowAnim,
                DoorAnim = doorAnim,
                StationSide = (sbyte)Mathf.Clamp(train.station_side_cur, -1, 1),
                Cab = trainSlot == 0 ? new CabReport(train, Jobs.SearchMask(train, out int searchStamp), searchStamp) : default,
                DieselPoint = trainSlot > 0 && !train.is_electric && train.overheadwirerepair_train ? train.cur : -1,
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

                int texVersion = ResolveWagonTextureVersion(mainTrain, body, tc, defaultTexVersion);
                string source = fixedSourceName ?? ResolveWagonSourceName(body, tc);

                float boom = 0f, reload = 1f;
                if (tc != null && tc.track_repair_wagon) tc.GetRepairWagonParams(out boom, out reload);
                wagons.Add(new WagonTransform
                {
                    Position = visual.position,
                    Rotation = visual.rotation,
                    Wheels = CaptureWheels(visual),
                    Cargo = GetCargo(body),
                    Boom = (byte)Mathf.RoundToInt(Mathf.Clamp01(boom) * 255f),
                    Reload = (byte)Mathf.RoundToInt(Mathf.Clamp01(reload) * 255f)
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
            if (towDescriptors.TryGetValue(body, out var original)) return original;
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

        private int ResolveWagonTextureVersion(MainTrain train, Rigidbody body, TrainCollisionMain tc, int defaultVersion = 0)
        {
            int declared = 0;
            if (tc != null && tc.force_texture_version >= 0)
            {
                declared = tc.force_texture_version;
            }
            else if (tc != null && tc.is_mt_train && tc.mt_this_train != null && tc.mt_this_train.texture_version != 0)
            {
                declared = tc.mt_this_train.texture_version;
            }
            else if (tc != null && tc.ft != null && tc.ft.texture_version != 0)
            {
                declared = tc.ft.texture_version;
            }
            else if (body != null)
            {
                FreeTrain parentFt = body.GetComponentInParent<FreeTrain>(true);
                if (parentFt != null && parentFt.texture_version != 0) declared = parentFt.texture_version;
            }
            if (declared == 0 && train != null && train.texture_version != 0)
            {
                declared = train.texture_version;
            }
            if (declared == 0 && defaultVersion != 0)
            {
                declared = defaultVersion;
            }

            int resolved = (body != null && body.transform.childCount > 0)
                ? GhostTrain.DetectVisualTextureVersion(body.transform.GetChild(0).gameObject, declared)
                : (declared >= 0 ? declared : 0);

            if (resolved > 0 && body != null)
            {
                knownWagonTexVersion[body] = resolved;
                return resolved;
            }
            if (resolved == 0 && body != null && (declared >= 0 || body.transform.childCount > 0))
            {
                return 0;
            }
            if (body != null)
            {
                int cached;
                if (knownWagonTexVersion.TryGetValue(body, out cached) && cached > 0)
                {
                    return cached;
                }
            }
            return resolved >= 0 ? resolved : 0;
        }

        private void SendSnapshot(PlayerSnapshot snapshot)
        {
            sentSnapshots[snapshot.TrainSlot] = snapshot;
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
            if (ev.Type == ServerEventType.Message && Protocol.TypeOf(ev.Payload) == Protocol.MsgHello)
            {
                AcceptHello(s, ev.SocketId, ev.Payload);
                return;
            }

            // Socket IDs are never reused. Late events from an old socket must not
            // disconnect the player who just resumed on a different one.
            LanPlayer player = null;
            foreach (var p in Players)
                if (!p.IsHost && p.SocketId == ev.SocketId) { player = p; break; }
            if (player == null) return;
            if (ev.Type == ServerEventType.Disconnected)
            {
                SuspendPlayer(player);
                return;
            }
            player.LastPacketAt = Time.realtimeSinceStartup;
            if (Protocol.TypeOf(ev.Payload) == Protocol.MsgLeave)
            {
                s.Disconnect(player.SocketId);
                HandleHostPlayerLeft(s, player.Id);
                return;
            }
            HandleHostMessage(s, player.Id, ev.Payload);
        }

        private void HandleHostPlayerLeft(NetServer s, int playerId)
        {
            LanPlayer player = FindPlayer(playerId);
            if (player == null) return;

            string name = player.Name;
            Players.Remove(player);
            ghosts.Remove(playerId);
            ClearTraffic(playerId);
            clientPings.Remove(playerId);
            recentAssignedSpawns.Remove(playerId);

            s?.Broadcast(Protocol.PlayerLeft(playerId));
            if (player.Load != LanPlayer.LoadState.Failed)
                SetStatus((string.IsNullOrEmpty(name) ? ("Игрок " + playerId) : name) + " отключился");
        }

        private void HandleHostMessage(NetServer s, int playerId, byte[] payload)
        {
            byte type = Protocol.TypeOf(payload);
            LanPlayer sender = FindPlayer(playerId);
            if (sender == null || sender.Load == LanPlayer.LoadState.Failed) return;
            // Packets from the previous world can still be in flight after a restart.
            if (!sender.Ready && type != Protocol.MsgReady && type != Protocol.MsgTrainAccess &&
                type != Protocol.MsgPing && type != Protocol.MsgPong && type != Protocol.MsgChat &&
                type != Protocol.MsgError) return;
            BinaryReader reader = Protocol.Open(payload);
            try
            {
                switch (type)
                {
                    case Protocol.MsgReady:
                    {
                        if (sender.Ready || !levelReady || sender.Load != LanPlayer.LoadState.Sent ||
                            reader.ReadInt32() != sender.LoadId) return;
                        ActivatePlayer(sender, false);
                        break;
                    }
                    case Protocol.MsgVoice:
                        if (levelReady && sender.Ready && !sender.Away && reader.ReadInt32() == sender.LoadId)
                            Radio.Receive(sender.Id, reader);
                        break;
                    case Protocol.MsgDutyRequest:
                        if (levelReady && sender.Ready && !sender.Away && reader.ReadInt32() == sender.LoadId)
                            Jobs.Request(sender.Id, reader.ReadByte(), reader.ReadInt32());
                        break;
                    case Protocol.MsgCabFault:
                        if (levelReady && sender.Ready && !sender.Away && reader.ReadInt32() == sender.LoadId)
                            Jobs.ConfirmFault(sender.Id, reader.ReadInt32(), reader.ReadBoolean());
                        break;
                    case Protocol.MsgAudit:
                        ReceiveAudit(reader, playerId);
                        break;
                    case Protocol.MsgResync:
                        RepairClient(sender);
                        break;
                    case Protocol.MsgRepairState:
                    case Protocol.MsgState:
                    {
                        LanPlayer player = FindPlayer(playerId);
                        if (player == null || !player.Ready) return;

                        PlayerSnapshot snapshot = Protocol.ParseState(reader);
                        if (snapshot.TrainSlot > 250 || snapshot.Wagons.Length == 0) return;
                        snapshot.PlayerId = playerId;
                        snapshot.NetworkId = ComputeTrainNetworkId(playerId, snapshot.TrainSlot);
                        snapshot.ReceivedAt = Time.realtimeSinceStartup;
                        player.LastStateAt = snapshot.ReceivedAt;
                        if (snapshot.TrainSlot == 0) recentAssignedSpawns.Remove(playerId);

                        TryHideUntouchedSceneDuplicate(snapshot);
                        ghosts.Apply(snapshot, player.Name);
                        BroadcastToReady(type == Protocol.MsgRepairState
                            ? Protocol.RepairState(snapshot) : Protocol.State(snapshot), playerId);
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

                        AddChat(playerId, name, text);
                        s.Broadcast(Protocol.Chat(playerId, name, text), sender.SocketId);
                        break;
                    }
                    case Protocol.MsgPing:
                    {
                        int sequence = reader.ReadInt32();
                        s.Send(sender.SocketId, Protocol.Pong(sequence));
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
                        ClearTraffic(playerId, slot);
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
                            SendToPlayer(targetPlayerId, Protocol.Collision(targetPlayerId, targetSlot, targetWagonIdx, impactPt));
                        }
                        break;
                    }
                    case Protocol.MsgAiCommand:
                    {
                        if (!levelReady || FindPlayer(playerId)?.Ready != true) return;
                        aiSync.RunHostCommand(reader.ReadString(), reader.ReadUInt32(), reader.ReadBoolean());
                        break;
                    }
                    case Protocol.MsgAiCollision:
                    {
                        if (!levelReady || FindPlayer(playerId)?.Ready != true) return;
                        string aiName = reader.ReadString();
                        ushort wagonIndex = reader.ReadUInt16();
                        HandleIncomingAiCollision(aiName, wagonIndex, reader.ReadBoolean());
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
                            SendToPlayer(targetOwnerId, Protocol.ClaimTrain(playerId, targetOwnerId, targetSlot));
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
                            SendToPlayer(transfer.TargetPlayerId, Protocol.TransferTrain(transfer));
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
                            SendToPlayer(targetPlayerId, Protocol.RecoverTrain(targetPlayerId, targetSlot, recCur, recInc, recPos, recPosRev, recPpCur, recPp, recPpInc));
                        }
                        break;
                    }
                    case Protocol.MsgRecoverAi:
                    {
                        string aiName = reader.ReadString();
                        HandleRecoverAiOnHost(aiName);
                        break;
                    }
                    case Protocol.MsgRequestRestart:
                    {
                        LanPlayer player = FindPlayer(playerId);
                        if (player == null || !levelReady) return;
                        player.Load = LanPlayer.LoadState.Waiting;
                        player.Ready = false;
                        if (ghosts != null) ghosts.Remove(playerId);
                        ClearTraffic(playerId);
                        recentAssignedSpawns.Remove(playerId);
                        s.Broadcast(Protocol.PlayerLeft(playerId), sender.SocketId);
                        s.Send(sender.SocketId, Protocol.WorldReset());
                        SendSaveTo(player);
                        break;
                    }
                    case Protocol.MsgRemoveSceneTrain:
                    {
                        string tName;
                        Vector3 tPos;
                        Protocol.ParseRemoveSceneTrain(reader, out tName, out tPos);
                        HandleRemoveSceneTrain(tName, tPos, playerId);
                        break;
                    }
                    case Protocol.MsgError:
                    {
                        string errText = Protocol.SafeChat(reader.ReadString());
                        SetStatus("Ошибка клиента " + playerId + ": " + errText);
                        break;
                    }
                    case Protocol.MsgTrainAccess:
                    {
                        reader.ReadInt32(); // untrusted id
                        bool accessOpen = reader.ReadBoolean();
                        LanPlayer p = FindPlayer(playerId);
                        if (p != null) p.AccessOpen = accessOpen;
                        if (ghosts != null) ghosts.SetPlayerAccessOpen(playerId, accessOpen);
                        BroadcastToReady(Protocol.TrainAccess(playerId, accessOpen), playerId);
                        break;
                    }
                    case Protocol.MsgTraffic:
                        if (FindPlayer(playerId)?.Ready == true) ReceiveTraffic(reader, playerId);
                        break;
                    case Protocol.MsgTurntable:
                    {
                        int direction = reader.ReadInt32();
                        var rs = rotation_switch.RS;
                        if (FindPlayer(playerId)?.Ready == true && rs != null && rs.isActiveAndEnabled &&
                            rs.angles != null && rs.angles.Count > 1 && (direction == 1 || direction == -1))
                        {
                            rs.Rotate_To_Next_Line_Start(direction);
                        }
                        break;
                    }
                    case Protocol.MsgCoupled:
                        if (FindPlayer(playerId)?.Ready == true) ReceiveCoupling(reader, playerId);
                        break;
                    case Protocol.MsgRoughnessWork:
                        if (FindPlayer(playerId)?.Ready == true) ReceiveWork(reader);
                        break;
                    case Protocol.MsgRoadEventAction:
                    {
                        byte kind = reader.ReadByte();
                        ushort idx = reader.ReadUInt16();
                        HandleRoadEventActionOnHost(kind, idx);
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Bad message type " + type + " from client " + playerId + ": " + ex);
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
                BeginReconnect();
                return;
            }

            lastHostPacketAt = Time.realtimeSinceStartup;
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
                            StopSession("Сетевые протоколы не совпадают. Установите одну сборку LAN-мода у всех игроков.");
                            return;
                        }

                        string key = reader.ReadString();
                        bool resumed = reader.ReadBoolean();
                        DisableRandomEvents = reader.ReadBoolean();
                        if (resumed != Reconnecting || (resumed && (playerId != LocalPlayerId || resumeKey != key)))
                        {
                            StopSession("Неверное подтверждение переподключения.");
                            return;
                        }
                        resumeKey = key;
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
                            AccessOpen = LocalAccessOpen,
                            Ready = resumed
                        });
                        c.Send(Protocol.TrainAccess(playerId, LocalAccessOpen));
                        if (resumed) FinishReconnect();
                        else
                        {
                            rememberOnReady = true;
                            SetStatus("Подключено к " + hostName + ". Загрузка игры...");
                        }
                        break;
                    }
                    case Protocol.MsgVoice:
                        if (IsLevelReady) Radio.Receive(reader.ReadByte(), reader);
                        break;
                    case Protocol.MsgDispatch:
                        if (IsLevelReady) Jobs.Receive(reader);
                        break;
                    case Protocol.MsgDutyNotice:
                        Jobs.Notify(reader.ReadString());
                        break;
                    case Protocol.MsgCabFault:
                        if (IsLevelReady && reader.ReadInt32() == assignedLoadId)
                            Jobs.ReceiveFault(reader.ReadInt32(), reader.ReadInt32(), reader.ReadBoolean());
                        break;
                    case Protocol.MsgSessionEnd:
                        StopSession("Хост закрыл комнату.");
                        return;
                    case Protocol.MsgAway:
                    {
                        var absent = FindPlayer(reader.ReadInt32());
                        if (absent != null)
                        {
                            absent.AwayUntil = float.PositiveInfinity;
                            ghosts.Suspend(absent.Id);
                        }
                        break;
                    }
                    case Protocol.MsgAudit:
                        ReceiveAudit(reader, -1);
                        break;
                    case Protocol.MsgAiAudit:
                        if (aiSync.ReconcileDynamicAi(reader)) RequestRepair();
                        break;
                    case Protocol.MsgResync:
                        foreach (var state in sentSnapshots.Values) c.Send(Protocol.RepairState(state));
                        ForceLocalSync();
                        break;
                    case Protocol.MsgSave:
                    {
                        if (loadingLevel || worldLoaded) return;

                        int remaining = (int)(reader.BaseStream.Length - reader.BaseStream.Position);
                        byte[] save = reader.ReadBytes(remaining);

                        string level;
                        string error;
                        if (!SaveSync.Apply(save, out level, out error))
                        {
                            StopSession("Не удалось загрузить мир: " + error);
                            return;
                        }

                        loadingLevel = true;
                        worldLoaded = true;
                        sessionLevel = level;
                        sceneLoadedAt = Time.realtimeSinceStartup;
                        levelReady = false;
                        readySent = false;
                        ghosts.Clear();
                        if (LanUI.Instance != null) LanUI.Instance.CloseOverlay();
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
                        player.AwayUntil = 0f;
                        player.Ready = true;
                        ghosts.UpdatePlayerName(playerId, name);
                        break;
                    }
                    case Protocol.MsgPlayerLeft:
                    {
                        int playerId = reader.ReadInt32();
                        LanPlayer player = FindPlayer(playerId);
                        if (player != null) Players.Remove(player);
                        ghosts.Remove(playerId);
                        ClearTraffic(playerId);
                        break;
                    }
                    case Protocol.MsgRepairState:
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
                        player.Ready = true;

                        if (Jobs.HideTowGhost(snapshot)) break;
                        TryHideUntouchedSceneDuplicate(snapshot);
                        ghosts.Apply(snapshot, player.Name);
                        if (player.Away) ghosts.Suspend(player.Id);
                        break;
                    }
                    case Protocol.MsgChat:
                    {
                        int senderId = reader.ReadInt32();
                        string name = Protocol.SafeName(reader.ReadString());
                        string text = Protocol.SafeChat(reader.ReadString());
                        AddChat(senderId, name, text);
                        break;
                    }
                    case Protocol.MsgPing:
                    {
                        int sequence = reader.ReadInt32();
                        c.Send(Protocol.Pong(sequence));
                        // Older protocol-12 hosts send only the sequence number.
                        if (reader.BaseStream.Position < reader.BaseStream.Length)
                        {
                            int count = reader.ReadByte();
                            if (count > 8 || reader.BaseStream.Length - reader.BaseStream.Position != count * 5) break;
                            for (int i = 0; i < count; i++)
                            {
                                var member = FindPlayer(reader.ReadByte());
                                int ms = reader.ReadInt32();
                                if (member != null && !member.IsHost) member.PingMs = ms;
                            }
                        }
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
                        if (Reconnecting || (!worldLoaded && !readySent)) StopSession("Хост: " + text);
                        else SetStatus("Хост: " + text);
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
                        ClearTraffic(playerId, slot);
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
                    case Protocol.MsgWorldReset:
                    {
                        if (ghosts != null) ghosts.Clear();
                        if (aiSync != null) aiSync.Clear();
                        ResetLevelTracking();
                        hasPendingAssignedSpawn = false;
                        assignedLoadId = 0;
                        hostParkedCopies.Clear();
                        foreach (var member in Players)
                            if (!member.IsHost) member.Ready = false;
                        LanPatches.ClearSwitchTracking();
                        loadingLevel = false;
                        worldLoaded = false;
                        levelReady = false;
                        readySent = false;
                        SetStatus("Перезагрузка мира с хоста...");
                        break;
                    }
                    case Protocol.MsgRemoveSceneTrain:
                    {
                        string tName;
                        Vector3 tPos;
                        Protocol.ParseRemoveSceneTrain(reader, out tName, out tPos);
                        HandleRemoveSceneTrain(tName, tPos, -1);
                        break;
                    }
                    case Protocol.MsgCoupled:
                        ReceiveCoupling(reader, -1);
                        break;
                    case Protocol.MsgTraffic:
                        ReceiveTraffic(reader, -1);
                        break;
                    case Protocol.MsgSceneCargo:
                        ReceiveSceneCargo(reader);
                        break;
                    case Protocol.MsgTurntable:
                        turntableTarget = reader.ReadInt32();
                        break;
                    case Protocol.MsgRoadEventsSync:
                    {
                        ApplyRoadEventsSyncOnClient(reader);
                        break;
                    }
                    case Protocol.MsgAssignSpawn:
                    {
                        int sCur, sInc;
                        Vector3 sPos, sPosRev;
                        Protocol.ParseAssignSpawn(reader, out sCur, out sInc, out sPos, out sPosRev);
                        assignedLoadId = reader.ReadInt32();
                        hostParkedCopies.Clear();
                        int parkedCount = reader.ReadByte();
                        for (int i = 0; i < parkedCount; i++)
                            hostParkedCopies.Add((reader.ReadString(), reader.ReadInt32()));
                        hasPendingAssignedSpawn = true;
                        assignedSpawnCur = sCur;
                        assignedSpawnInc = sInc;
                        assignedSpawnPos = sPos;
                        assignedSpawnPosRev = sPosRev;
                        break;
                    }
                    case Protocol.MsgTrainAccess:
                    {
                        int pId = reader.ReadInt32();
                        bool accessOpen = reader.ReadBoolean();
                        LanPlayer p = FindPlayer(pId);
                        if (p != null) p.AccessOpen = accessOpen;
                        if (ghosts != null) ghosts.SetPlayerAccessOpen(pId, accessOpen);
                        break;
                    }
                    case Protocol.MsgTargetsSync:
                    {
                        ApplyTargetsSync(reader);
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Bad message type " + type + " from host: " + ex);
            }
            finally
            {
                reader.Dispose();
            }
        }

        // ------------------------------------------------------------------ helpers

        private void ApplyAssignedSpawnIfPending()
        {
            if (!hasPendingAssignedSpawn) return;
            hasPendingAssignedSpawn = false;

            controls ctrl = controls.CTRL;
            MainTrain mt = ctrl != null ? ctrl.train : null;
            if (mt == null || mt.wagon == null || mt.Real_wagon_count <= 0) return;

            PathAnalizer pa = PathAnalizer.PA;
            if (pa != null && mt.train_id >= 0)
            {
                // A joining client inherits the host locomotive's old route, including ID zero.
                ClearTrainIdFromPathAnalizer(pa, mt.train_id, true);
                ReservedField?.SetValue(mt, false);
            }

            mt.cur = assignedSpawnCur;
            mt.increment = assignedSpawnInc != 0 ? assignedSpawnInc : 1;
            mt.pos = assignedSpawnPos;
            mt.pos_for_reverse = assignedSpawnPosRev;
            mt.speed = 0f;
            mt.calc_speed = 0f;
            mt.speed_sign = 1;
            mt.reversed = false;
            if (LanPatches.MtFirstAxisField != null && LanPatches.MtFirstAxisPosMethod != null)
            {
                try
                {
                    LanPatches.MtFirstAxisField.SetValue(mt, Delegate.CreateDelegate(LanPatches.MtFirstAxisField.FieldType, mt, LanPatches.MtFirstAxisPosMethod));
                }
                catch { }
            }

            int count = Mathf.Min(mt.Real_wagon_count, mt.wagon.Length);
            for (int i = 0; i < count; i++)
            {
                if (mt.wagon[i] != null)
                {
                    mt.wagon[i].isKinematic = true;
                    mt.wagon[i].useGravity = false;
                    mt.wagon[i].velocity = Vector3.zero;
                    mt.wagon[i].angularVelocity = Vector3.zero;
                }
            }

            LanPatches.EnsureMainTrainRuntimeRefs(mt);
            mt.reinit_passed_points();
            mt.setpos();
            Physics.SyncTransforms();

            for (int i = 0; i < count; i++)
            {
                if (mt.wagon[i] != null)
                {
                    mt.wagon[i].isKinematic = false;
                    mt.wagon[i].useGravity = false;
                    mt.wagon[i].velocity = Vector3.zero;
                    mt.wagon[i].angularVelocity = Vector3.zero;
                }
            }

            mt.reinit_block_points();
            mt.SetParamsAtSwitch();
            if (pa != null)
            {
                try { pa.occupy(mt.cur, mt.train_id); } catch { }
            }
            try
            {
                if (ctrl.cameracontrol != null) ctrl.cameracontrol.set_camera_point_from_mem();
            }
            catch { }
            if (ghosts != null) ghosts.DisarmCollidersNear(mt);
        }

        private void RejectLoad(LanPlayer player, string reason)
        {
            player.Load = LanPlayer.LoadState.Failed;
            recentAssignedSpawns.Remove(player.Id);
            SetStatus(player.Name + " — " + reason);
            server.Send(player.SocketId, Protocol.Error(reason));
            server.Disconnect(player.SocketId, true);
        }

        private void SendSaveTo(LanPlayer player)
        {
            if (server == null || player == null || player.IsHost ||
                player.Load != LanPlayer.LoadState.Waiting || !levelReady ||
                Time.realtimeSinceStartup - readyAt < 0.2f) return;

            NetServer targetServer = server;
            int loadId = ++nextLoadId;
            player.LoadId = loadId;
            player.Load = LanPlayer.LoadState.Preparing;
            SetStatus("Подготовка мира для " + player.Name + "...");
            byte[] assignment;
            try
            {
                if (!FindFreeSpawnPointForPlayer(player, out int cur, out int inc, out Vector3 pos, out Vector3 reverse))
                {
                    RejectLoad(player, "Нет свободного пути с выездом для этого поезда.");
                    return;
                }
                assignment = Protocol.AssignSpawn(cur, inc, pos, reverse, loadId, HostParkedCopies());
            }
            catch (Exception ex)
            {
                Log("Spawn search failed: " + ex);
                RejectLoad(player, "Ошибка поиска стартового пути на карте.");
                return;
            }

            string json = SaveSync.BuildJson(out _, out string error);
            if (json == null)
            {
                RejectLoad(player, "Хост не смог собрать мир: " + error);
                return;
            }

            // Compression can finish after a client leaves, a host restart or a second load.
            // Publish both frames from the main thread only for the still-current request.
            var completionQueue = mainThreadQueue;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                byte[] saveFrame = null;
                string failure = null;
                try
                {
                    byte[] compressed = SaveSync.CompressJson(json);
                    if (compressed.Length >= Protocol.MaxMessageSize)
                        failure = "Сохранение превышает допустимый размер.";
                    else
                        saveFrame = Protocol.Frame(Protocol.Save(compressed));
                }
                catch (Exception ex)
                {
                    failure = "Хост не смог сжать мир: " + ex.Message;
                }
                completionQueue.Enqueue(() =>
                {
                    if (server != targetServer || !targetServer.Running || FindPlayer(player.Id) != player ||
                        player.Load != LanPlayer.LoadState.Preparing || player.LoadId != loadId ||
                        targetServer.GetClient(player.SocketId)?.Alive != true) return;
                    if (failure != null)
                    {
                        RejectLoad(player, failure);
                        return;
                    }
                    targetServer.Send(player.SocketId, assignment);
                    targetServer.SendFrame(player.SocketId, saveFrame);
                    player.Load = LanPlayer.LoadState.Sent;
                    SetStatus("Мир отправлен игроку " + player.Name + " (" + (saveFrame.Length / 1024) + " КБ)");
                });
            });
        }

        private void BroadcastToReady(byte[] message, int exceptId, uint[] aiIds = null)
        {
            if (server == null || message == null) return;
            byte[] frame = Protocol.Frame(message);
            for (int i = 0; i < Players.Count; i++)
            {
                LanPlayer player = Players[i];
                if (player.IsHost || player.Away || player.Id == exceptId || !player.Ready) continue;
                server.SendFrame(player.SocketId, frame, aiIds);
            }
        }

        private void SendPings()
        {
            pingSequence++;

            if (Mode == LanMode.Host && server != null)
            {
                var ping = Protocol.Ping(pingSequence, Players);
                for (int i = 0; i < Players.Count; i++)
                {
                    LanPlayer player = Players[i];
                    if (player.IsHost || player.Away) continue;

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
                    server.Send(player.SocketId, ping);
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
                SendToPlayer(targetPlayerId, Protocol.Collision(targetPlayerId, targetSlot, targetWagonIndex, impactPoint));
            }
            else if (Mode == LanMode.Client && client != null)
            {
                client.Send(Protocol.Collision(targetPlayerId, targetSlot, targetWagonIndex, impactPoint));
            }
        }

        internal void SendAiCommand(DummyTrain train, bool reverse)
        {
            if (Mode != LanMode.Client || client == null || !readySent || aiSync == null) return;
            if (aiSync.TryGetCommandTarget(train, out uint id))
                client.Send(Protocol.AiCommand(train.name, id, reverse));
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
                client.Send(Protocol.AiCollision(aiTc.dt.name, (ushort)Mathf.Max(0, aiTc.index), aiTc.dt.reversed));
            }
        }

        /// <summary>
        /// True when a collided FreeTrain is a real, locally managed train that must stay
        /// visible until it is recovered by the crane. Untracked scene duplicates should
        /// be allowed to hide normally, otherwise they remain next to the real train.
        /// </summary>
        public bool ShouldKeepCollidedFreeTrain(FreeTrain ft)
        {
            if (!IsConnected || ft == null) return false;
            if (hiddenSceneFreeTrains.Contains(ft)) return false;

            controls ctrl = controls.CTRL;
            if (ctrl != null && ctrl.train != null && ft == ctrl.train.freetrainMirror) return true;

            for (int i = 0; i < ownedTrains.Count; i++)
            {
                MainTrain mt = ownedTrains[i];
                if (mt == null) continue;
                if (mt.freetrainMirror == ft) return true;
            }

            MainTrain attached = ft.GetComponent<MainTrain>();
            if (attached != null && ownedTrains.Contains(attached)) return true;

            if (assignedSlots.ContainsKey(ft)) return true;
            if (dirtySceneFreeTrains.Contains(ft)) return true;

            Dictionary<string, FreeTrain> added = GetAddedTrains(ctrl);
            if (added != null)
            {
                foreach (FreeTrain addedFt in added.Values)
                {
                    if (addedFt == ft) return true;
                }
            }

            if (ctrl != null && ctrl.freetrainpool != null)
            {
                for (int i = 0; i < ctrl.freetrainpool.Length; i++)
                {
                    if (ctrl.freetrainpool[i] == ft) return true;
                }
            }
            return false;
        }

        private void TryHideUntouchedSceneDuplicate(PlayerSnapshot snapshot)
        {
            if (snapshot == null || snapshot.Wagons == null || snapshot.Wagons.Length == 0)
            {
                return;
            }
            controls ctrl = controls.CTRL;
            if (ctrl == null) return;

            HashSet<FreeTrain> seen = new HashSet<FreeTrain>();

            GameObject[] sceneTrains = GetSceneTrains(ctrl);
            if (sceneTrains != null)
            {
                for (int i = 0; i < sceneTrains.Length; i++)
                {
                    GameObject go = sceneTrains[i];
                    if (go == null) continue;
                    TryHideSnapshotDuplicate(ctrl, go.GetComponent<FreeTrain>(), snapshot, seen);
                }
            }

            Dictionary<string, FreeTrain> added = GetAddedTrains(ctrl);
            if (added != null)
            {
                foreach (FreeTrain ft in added.Values)
                {
                    TryHideSnapshotDuplicate(ctrl, ft, snapshot, seen);
                }
            }
            if (ctrl.freetrainpool != null)
            {
                for (int i = 0; i < ctrl.freetrainpool.Length; i++)
                {
                    TryHideSnapshotDuplicate(ctrl, ctrl.freetrainpool[i], snapshot, seen);
                }
            }
        }

        internal static bool ContainsCars(PlayerSnapshot snapshot, int count, Func<int, Vector3> position)
        {
            var cars = snapshot.Wagons;
            if (count < 1 || count > cars.Length) return false;
            Vector3 first = position(0);
            for (int start = 0; start < cars.Length; start++)
            {
                if ((cars[start].Position - first).sqrMagnitude > 4f) continue;
                for (int step = -1; step <= 1; step += 2)
                {
                    int end = start + step * (count - 1);
                    if (end < 0 || end >= cars.Length) continue;
                    int i = 1;
                    while (i < count && (cars[start + step * i].Position - position(i)).sqrMagnitude <= 4f) i++;
                    if (i == count) return true;
                }
            }
            return false;
        }

        private void TryHideSnapshotDuplicate(
            controls ctrl,
            FreeTrain ft,
            PlayerSnapshot snapshot,
            HashSet<FreeTrain> seen)
        {
            if (ft == null || !seen.Add(ft)) return;
            if (ft.base_train || !ft.enabled || !ft.gameObject.activeInHierarchy) return;
            if (hiddenSceneFreeTrains.Contains(ft)) return;
            if (ft.wagon == null || ft.Real_wagon_count <= 0 || ft.Real_wagon_count > ft.wagon.Length ||
                ft.Real_wagon_count > snapshot.Wagons.Length) return;
            if (ft.wagon[0] != null && IsOwnedWagon(ft.wagon[0])) return;
            if (ctrl != null && ctrl.train != null && ft == ctrl.train.freetrainMirror) return;

            // Match the whole original string of cars, including a reversed coupling in a longer train.
            if (!ContainsCars(snapshot, ft.Real_wagon_count, i =>
            {
                if (ft.wagon[i] == null) return Vector3.positiveInfinity;
                Transform body = ft.wagon[i].transform;
                return body.childCount > 0 ? body.GetChild(0).position : body.position;
            })) return;
            for (int i = 1; i < ft.Real_wagon_count; i++)
                if (IsOwnedWagon(ft.wagon[i])) return;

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
            byte fSlot;
            if (assignedSlots.TryGetValue(ft, out fSlot))
            {
                assignedSlots.Remove(ft);
                activeSentSlots.Remove(fSlot);
                if (fSlot > 0) SendRemoveSlot(fSlot);
            }
            MainTrain mt = ft.GetComponent<MainTrain>();
            if (mt != null)
            {
                ownedTrains.Remove(mt);
                byte mSlot;
                if (assignedSlots.TryGetValue(mt, out mSlot))
                {
                    assignedSlots.Remove(mt);
                    activeSentSlots.Remove(mSlot);
                    if (mSlot > 0) SendRemoveSlot(mSlot);
                }
            }

            // Hide_Train() refuses to hide crashed trains unless crane mode is active.
            // Clear the crash flags first so collided scene duplicates are removed reliably.
            ft.StopAllCoroutines();
            ft.train_collided = false;
            ft.repair_train_running = false;
            ft.Hide_Train();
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

        private void HandleIncomingAiCollision(string aiName, ushort wagonIndex, bool reversed)
        {
            if (Mode != LanMode.Host || aiSync == null || !aiSync.TryGetAi(aiName, out DummyTrain dt) ||
                !dt.isActiveAndEnabled || dt.train_hidden || dt.wagon_tc == null || wagonIndex >= dt.Real_wagon_count) return;
            // A genuine impact can be in flight while the host reverses the order.
            int idx = reversed == dt.reversed ? wagonIndex : dt.Real_wagon_count - 1 - wagonIndex;
            if (idx >= dt.wagon_tc.Length) return;
            TrainCollisionMain tc = dt.wagon_tc[idx];
            if (tc != null && !tc.collided) tc.ForceCollideDummy();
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

            bool full = Time.realtimeSinceStartup >= nextFullSwitchAt;
            if (full) nextFullSwitchAt = Time.realtimeSinceStartup + 3f;
            List<KeyValuePair<ushort, byte>> changes = null;
            for (int i = 0; i < states.Length; i++)
            {
                if (full || states[i] != lastSwitchStates[i])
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
            if (Jobs.Jammed(switchIdx)) return;
            PathAnalizer pa = PathAnalizer.PA;
            byte[] states = GetSwitchStates(pa);
            if (states == null || switchIdx >= states.Length) return;
            if (state > 1) return;

            pa.switch_switch_to_state(switchIdx, state, PeerStart(senderId));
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
            BroadcastToReady(Protocol.SwitchSync(changes), -1);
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

                bool changed = states[idx] != state;
                if (changed)
                {
                    pa.switch_switch_to_state(idx, state, HostBase);
                    if (controls.CTRL != null)
                        HarmonyLib.AccessTools.Field(typeof(controls), "last_block_point_to_check")?.SetValue(controls.CTRL, -1);
                }
                if (idx == pa.switch_num && (changed || (pa.switch_info != null &&
                    pa.switch_info.Length > 0 && pa.switch_info[0] != state)))
                {
                    if (pa.switch_info != null && pa.switch_info.Length > 0) pa.switch_info[0] = state;
                    if (HighlightPathMethod != null) { try { HighlightPathMethod.Invoke(pa, null); } catch { } }
                }
            }
        }

        private bool remoteRecoveryRunning;
        private Vector3 lastRecoveryCranePos;
        private float lastRecoveryAt = -999f;
        private float lastRecoveryExtraOffset;

        private struct RecoveryReservation
        {
            public Vector3 Pos;
            public float ExpiresAt;
        }

        private readonly List<RecoveryReservation> recentRecoveredPoints = new List<RecoveryReservation>();

        internal static bool HasRepairWagon(MainTrain mt)
        {
            if (mt == null) return false;
            if (mt.contains_repair_wagon) return true;
            if (mt.wagon_tc == null) return false;
            int count = Mathf.Min(mt.Real_wagon_count, mt.wagon_tc.Length);
            for (int i = 0; i < count; i++)
            {
                if (mt.wagon_tc[i] != null && mt.wagon_tc[i].repair_wagon) return true;
            }
            return false;
        }

        private static float SqrDistanceFromCraneToPoint(MainTrain craneTrain, Vector3 point)
        {
            if (craneTrain == null) return float.MaxValue;
            float best = (craneTrain.pos - point).sqrMagnitude;
            if (craneTrain.wagon != null)
            {
                int count = Mathf.Min(craneTrain.Real_wagon_count, craneTrain.wagon.Length);
                for (int i = 0; i < count; i++)
                {
                    if (craneTrain.wagon[i] == null) continue;
                    float sq = (craneTrain.wagon[i].transform.position - point).sqrMagnitude;
                    if (sq < best) best = sq;
                }
            }
            return best;
        }

        private static void EnsureFreeTrainRuntimeRefs(FreeTrain ft)
        {
            if (ft == null) return;
            PathAnalizer pa = PathAnalizer.PA;
            if (pa != null)
            {
                if (FtPathAnalizerField != null && FtPathAnalizerField.GetValue(ft) == null) FtPathAnalizerField.SetValue(ft, pa);
                if (FtPointsField != null && FtPointsField.GetValue(ft) == null) FtPointsField.SetValue(ft, pa.points);
                if (FtStationBorderField != null && FtStationBorderField.GetValue(ft) == null) FtStationBorderField.SetValue(ft, pa.station_border);
                if (FtPointsBlockField != null && FtPointsBlockField.GetValue(ft) == null) FtPointsBlockField.SetValue(ft, pa.points_block);
            }
            if (FtFirstAxisField != null && FtFirstAxisPosMethod != null)
            {
                try
                {
                    FtFirstAxisField.SetValue(ft, Delegate.CreateDelegate(FtFirstAxisField.FieldType, ft, FtFirstAxisPosMethod));
                }
                catch { }
            }
        }

        private static void ClearRepairSignsForTrain(controls ctrl, TrainCollisionMain[] tcs, int count)
        {
            if (ctrl == null || ctrl.ukazatel_pool == null || tcs == null || count <= 0) return;
            Transform parent = CtrlUkazatelParentField != null ? (CtrlUkazatelParentField.GetValue(ctrl) as Transform) : null;
            int max = Mathf.Min(count, tcs.Length);
            for (int s = 0; s < ctrl.ukazatel_pool.Length; s++)
            {
                Ukazatel_repair sign = ctrl.ukazatel_pool[s];
                if (sign == null || !sign.gameObject.activeSelf) continue;
                for (int w = 0; w < max; w++)
                {
                    if (tcs[w] != null && sign.tc == tcs[w])
                    {
                        sign.tc = null;
                        if (parent != null) sign.transform.SetParent(parent, false);
                        sign.gameObject.SetActive(false);
                        break;
                    }
                }
            }
        }

        public void TryRecoverGhostWithCrane(int targetPlayerId, byte targetSlot, Vector3 hitPoint)
        {
            if (!IsConnected || !levelReady || targetPlayerId < 0 || targetPlayerId == LocalPlayerId) return;
            if (remoteRecoveryRunning) return;

            controls ctrl = controls.CTRL;
            MainTrain craneTrain = ctrl != null ? ctrl.train : null;
            if (craneTrain == null || craneTrain.train_collided || !HasRepairWagon(craneTrain)) return;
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

            const float maxCraneDistSq = 160f * 160f;
            float hitDistSq = SqrDistanceFromCraneToPoint(craneTrain, hitPoint);
            Vector3 headPos;
            Quaternion headRot;
            float headDistSq = ghost.TryGetHeadTransform(out headPos, out headRot)
                ? SqrDistanceFromCraneToPoint(craneTrain, headPos)
                : hitDistSq;
            if (Mathf.Min(hitDistSq, headDistSq) > maxCraneDistSq)
            {
                SetStatus("Подъедьте ближе восстановительным поездом (до 160 м).");
                return;
            }

            StartCoroutine(RunRemoteRecoveryCoroutine(targetPlayerId, targetSlot, null, null));
        }

        public void TryRecoverAiWithCrane(string aiName, Vector3 hitPoint)
        {
            if (!IsConnected || !levelReady || string.IsNullOrEmpty(aiName)) return;
            if (remoteRecoveryRunning) return;

            controls ctrl = controls.CTRL;
            MainTrain craneTrain = ctrl != null ? ctrl.train : null;
            if (craneTrain == null || craneTrain.train_collided || !HasRepairWagon(craneTrain)) return;
            if (craneTrain.speed > 0.3f)
            {
                SetStatus("Остановите восстановительный поезд перед подъёмом.");
                return;
            }

            DummyTrain dt;
            if (Mode == LanMode.Client)
            {
                if (aiSync == null || !aiSync.TryGetAi(aiName, out dt) || dt == null || !dt.train_collided) return;
            }
            else
            {
                dt = null;
                if (aiSync != null) aiSync.TryGetAi(aiName, out dt);
                if (dt == null)
                {
                    DummyTrain[] all = UnityEngine.Object.FindObjectsOfType<DummyTrain>(true);
                    for (int i = 0; i < all.Length; i++)
                    {
                        if (all[i] != null && string.Equals(all[i].name, aiName, StringComparison.Ordinal))
                        {
                            dt = all[i];
                            break;
                        }
                    }
                }
                if (dt == null || !dt.train_collided) return;
            }

            if (Mathf.Min(SqrDistanceFromCraneToPoint(craneTrain, hitPoint), SqrDistanceFromCraneToPoint(craneTrain, dt.pos)) > 160f * 160f)
            {
                SetStatus("Подъедьте ближе восстановительным поездом (до 160 м).");
                return;
            }

            StartCoroutine(RunRemoteRecoveryCoroutine(-1, 0, aiName, null));
        }

        public void TryRecoverLocalFreeTrainWithCrane(FreeTrain ft, Vector3 hitPoint)
        {
            if (!IsConnected || !levelReady || ft == null || !ft.train_collided) return;
            if (remoteRecoveryRunning) return;

            controls ctrl = controls.CTRL;
            MainTrain craneTrain = ctrl != null ? ctrl.train : null;
            if (craneTrain == null || craneTrain.train_collided || !HasRepairWagon(craneTrain)) return;
            if (craneTrain.speed > 0.3f)
            {
                SetStatus("Остановите восстановительный поезд перед подъёмом.");
                return;
            }

            if (Mathf.Min(SqrDistanceFromCraneToPoint(craneTrain, hitPoint), SqrDistanceFromCraneToPoint(craneTrain, ft.pos)) > 160f * 160f)
            {
                SetStatus("Подъедьте ближе восстановительным поездом (до 160 м).");
                return;
            }

            StartCoroutine(RunRemoteRecoveryCoroutine(-1, 0, null, ft));
        }

        private void HandleRecoverAiOnHost(string aiName)
        {
            if (Mode != LanMode.Host || string.IsNullOrEmpty(aiName)) return;
            DummyTrain dt = null;
            if (aiSync != null) aiSync.TryGetAi(aiName, out dt);
            if (dt == null)
            {
                DummyTrain[] all = UnityEngine.Object.FindObjectsOfType<DummyTrain>(true);
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && string.Equals(all[i].name, aiName, StringComparison.Ordinal))
                    {
                        dt = all[i];
                        break;
                    }
                }
            }
            if (dt == null || !dt.train_collided) return;
            try
            {
                dt.StopAllCoroutines();
                dt.speed = 0f;
                dt.calc_speed = 0f;
                dt.crash_brake_force = 0f;
                dt.train_collided = false;
                dt.train_hidden = false;
                controls ctrl = controls.CTRL;
                if (ctrl != null) ClearRepairSignsForTrain(ctrl, dt.wagon_tc, dt.Real_wagon_count);
                ClearCrashFxOnWagons(dt.wagon, dt.Real_wagon_count);
                if (dt.wagon != null)
                {
                    int count = Mathf.Min(dt.Real_wagon_count, dt.wagon.Length);
                    for (int i = 0; i < count; i++)
                    {
                        if (dt.wagon[i] == null) continue;
                        dt.wagon[i].gameObject.SetActive(true);
                        if (dt.wagon[i].transform.childCount > 0) dt.wagon[i].transform.GetChild(0).gameObject.SetActive(true);
                        dt.wagon[i].isKinematic = true;
                        dt.wagon[i].useGravity = false;
                        dt.wagon[i].velocity = Vector3.zero;
                        dt.wagon[i].angularVelocity = Vector3.zero;
                        if (dt.wagon_collided != null && i < dt.wagon_collided.Length) dt.wagon_collided[i] = false;
                        if (dt.wagon_tc != null && i < dt.wagon_tc.Length && dt.wagon_tc[i] != null)
                        {
                            dt.wagon_tc[i].collided = false;
                            dt.wagon_tc[i].need_to_station = false;
                        }
                    }
                }
                dt.enabled = true;
                dt.setpos();
                Physics.SyncTransforms();
                if (dt.wagon != null)
                {
                    int count = Mathf.Min(dt.Real_wagon_count, dt.wagon.Length);
                    for (int i = 0; i < count; i++)
                    {
                        if (dt.wagon[i] != null)
                        {
                            dt.wagon[i].isKinematic = false;
                            dt.wagon[i].useGravity = false;
                        }
                    }
                }
                NotifyHostAiChanged();
            }
            catch (Exception ex)
            {
                Log("HandleRecoverAiOnHost failed: " + ex.Message);
            }
        }

        private System.Collections.IEnumerator RunRemoteRecoveryCoroutine(int targetPlayerId, byte targetSlot, string aiName, FreeTrain localFreeTrain)
        {
            int generation = worldGeneration;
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
                if (generation != worldGeneration) yield break;
            }

            try { ctrl.recover_slider_control(1f, true); } catch { }
            try { ctrl.recover_slider_control_hide_invoke(); } catch { }

            float nowRec = Time.realtimeSinceStartup;
            int effCur = crane.cur;
            int effInc = crane.increment != 0 ? crane.increment : 1;
            Vector3 effPos = crane.pos;
            if ((crane.pos - lastRecoveryCranePos).sqrMagnitude < 40f * 40f &&
                (nowRec - lastRecoveryAt) < 25f &&
                lastRecoveryExtraOffset > 1f &&
                PathAnalizer.PA != null)
            {
                Vector3 shiftedPos;
                int shiftedCur, shiftedInc;
                float shiftedDist;
                bool shiftedDead;
                if (TryWalkAheadSafe(PathAnalizer.PA, crane.cur, effInc, crane.pos, lastRecoveryExtraOffset,
                    out shiftedPos, out shiftedCur, out shiftedInc, out shiftedDist, out shiftedDead) &&
                    !shiftedDead && shiftedDist >= lastRecoveryExtraOffset * 0.6f)
                {
                    effCur = shiftedCur;
                    effInc = shiftedInc;
                    effPos = shiftedPos;
                }
                else if (TryWalkAheadSafe(PathAnalizer.PA, crane.cur, -effInc, crane.pos, lastRecoveryExtraOffset,
                    out shiftedPos, out shiftedCur, out shiftedInc, out shiftedDist, out shiftedDead) &&
                    !shiftedDead && shiftedDist >= lastRecoveryExtraOffset * 0.6f)
                {
                    effCur = shiftedCur;
                    effInc = shiftedInc;
                    effPos = shiftedPos;
                }
            }
            else
            {
                lastRecoveryExtraOffset = 0f;
            }

            if (localFreeTrain != null)
            {
                int[] fpp = crane.points_passed != null ? (int[])crane.points_passed.Clone() : new int[0];
                int[] fppi = crane.points_passed_increment != null ? (int[])crane.points_passed_increment.Clone() : new int[0];
                float ftLen = EstimateFreeTrainLength(localFreeTrain);
                RecoverLocalFreeTrain(ctrl, localFreeTrain, effCur, effInc, effPos, crane.pos_for_reverse, crane.points_passed_cur, fpp, fppi);
                lastRecoveryCranePos = crane.pos;
                lastRecoveryAt = Time.realtimeSinceStartup;
                lastRecoveryExtraOffset += Mathf.Max(80f, ftLen + 30f);
                remoteRecoveryRunning = false;
                yield break;
            }

            if (!string.IsNullOrEmpty(aiName))
            {
                if (Mode == LanMode.Host)
                {
                    HandleRecoverAiOnHost(aiName);
                }
                else if (client != null)
                {
                    client.Send(Protocol.RecoverAi(aiName));
                }
                lastRecoveryCranePos = crane.pos;
                lastRecoveryAt = Time.realtimeSinceStartup;
                lastRecoveryExtraOffset += 110f;
                SetStatus("ИИ-поезд поставлен на рельсы.");
                remoteRecoveryRunning = false;
                yield break;
            }

            int[] ppCopy = crane.points_passed != null ? (int[])crane.points_passed.Clone() : new int[0];
            int[] ppiCopy = crane.points_passed_increment != null ? (int[])crane.points_passed_increment.Clone() : new int[0];
            byte[] msg = Protocol.RecoverTrain(
                targetPlayerId,
                targetSlot,
                effCur,
                effInc,
                effPos,
                crane.pos_for_reverse,
                crane.points_passed_cur,
                ppCopy,
                ppiCopy);

            if (Mode == LanMode.Host && server != null)
            {
                SendToPlayer(targetPlayerId, msg);
            }
            else if (Mode == LanMode.Client && client != null)
            {
                client.Send(msg);
            }

            lastRecoveryCranePos = crane.pos;
            lastRecoveryAt = Time.realtimeSinceStartup;
            lastRecoveryExtraOffset += 120f;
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
                        if (mt.train_collided || (mt.freetrainMirror != null && mt.freetrainMirror.train_collided))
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
                if (targetMt != null && !targetMt.enabled && targetMt.freetrainMirror != null)
                {
                    targetFt = targetMt.freetrainMirror;
                }
            }

            if (targetMt == null && targetFt == null)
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
                        if (mt != null && (mt.train_collided || (mt.freetrainMirror != null && mt.freetrainMirror.train_collided)))
                        {
                            targetMt = mt;
                            break;
                        }
                    }
                }
            }

            if (targetMt == null && targetFt == null)
            {
                Dictionary<string, FreeTrain> added = GetAddedTrains(ctrl);
                if (added != null)
                {
                    foreach (FreeTrain ft in added.Values)
                    {
                        if (ft != null && ft.train_collided && ft.wagon != null && ft.Real_wagon_count > 0)
                        {
                            targetFt = ft;
                            break;
                        }
                    }
                }
                if (targetFt == null && ctrl.freetrainpool != null)
                {
                    for (int i = 0; i < ctrl.freetrainpool.Length; i++)
                    {
                        FreeTrain ft = ctrl.freetrainpool[i];
                        if (ft != null && ft.train_collided && ft.wagon != null && ft.Real_wagon_count > 0)
                        {
                            targetFt = ft;
                            break;
                        }
                    }
                }
            }

            if (targetFt != null && (targetMt == null || !targetMt.enabled))
            {
                RecoverLocalFreeTrain(ctrl, targetFt, craneCur, craneIncrement, cranePos, cranePosForReverse, cranePointsPassedCur, cranePointsPassed, cranePointsPassedInc);
                return;
            }
            if (targetMt != null)
            {
                if (!targetMt.enabled && targetMt.freetrainMirror != null)
                {
                    RecoverLocalFreeTrain(ctrl, targetMt.freetrainMirror, craneCur, craneIncrement, cranePos, cranePosForReverse, cranePointsPassedCur, cranePointsPassed, cranePointsPassedInc);
                }
                else
                {
                    RecoverLocalMainTrain(ctrl, targetMt, craneCur, craneIncrement, cranePos, cranePosForReverse, cranePointsPassedCur, cranePointsPassed, cranePointsPassedInc);
                }
            }
            else
            {
                SetStatus("Не найден сошедший поезд для восстановления (slot=" + slot + ").");
            }
        }

        private static float EstimateFreeTrainLength(FreeTrain ft)
        {
            if (ft == null) return 60f;
            float len = ft.last_axis_distance + 6f;
            int count = Mathf.Min(ft.Real_wagon_count, ft.first_axis_distance != null ? ft.first_axis_distance.Length : 0);
            for (int i = 0; i < count; i++)
            {
                len += ft.first_axis_distance[i] + (ft.second_axis_distance != null && i < ft.second_axis_distance.Length ? ft.second_axis_distance[i] : 0f);
            }
            return len > 20f ? len : 20f;
        }

        private static bool TryWalkAheadSafe(
            PathAnalizer pa,
            int startCur,
            int startInc,
            Vector3 startPos,
            float targetDist,
            out Vector3 endPos,
            out int endCur,
            out int endInc,
            out float walkedDist,
            out bool hitDeadEnd)
        {
            endPos = startPos;
            endCur = startCur;
            endInc = startInc != 0 ? startInc : 1;
            walkedDist = 0f;
            hitDeadEnd = false;

            if (pa == null || pa.points == null || startCur < 0 || startCur >= pa.points.Length) return false;

            int cur = startCur;
            int inc = endInc;
            Vector3 curPos = startPos;
            int guard = 0;
            HashSet<long> visited = new HashSet<long>();
            while (walkedDist < targetDist && guard++ < 400)
            {
                long key = ((long)cur << 2) ^ (inc > 0 ? 1L : 2L);
                if (!visited.Add(key))
                {
                    hitDeadEnd = true;
                    break;
                }
                if (pa.station_border != null && cur < pa.station_border.Length && pa.station_border[cur] == -10)
                {
                    hitDeadEnd = true;
                    break;
                }
                float seg = Vector3.Distance(curPos, pa.points[cur]);
                if (walkedDist + seg >= targetDist && seg > 0.001f)
                {
                    float remain = targetDist - walkedDist;
                    endPos = curPos + (pa.points[cur] - curPos).normalized * remain;
                    endCur = cur;
                    endInc = inc;
                    walkedDist = targetDist;
                    return true;
                }
                walkedDist += seg;
                curPos = pa.points[cur];
                int nCur, nInc;
                pa.get_next_point(cur, inc, out nCur, out nInc);
                if (nCur < 0 || nCur >= pa.points.Length)
                {
                    hitDeadEnd = true;
                    break;
                }
                cur = nCur;
                inc = nInc;
            }
            endPos = curPos;
            endCur = cur;
            endInc = inc;
            return walkedDist > 2f;
        }

        private static void ClearCrashFxOnWagons(Rigidbody[] bodies, int count)
        {
            if (bodies == null || count <= 0) return;
            int max = Mathf.Min(count, bodies.Length);
            for (int i = 0; i < max; i++)
            {
                if (bodies[i] != null)
                {
                    GhostTrain.ClearCrashFxFromObject(bodies[i].gameObject);
                }
            }
        }

        private const float RecoveryAvoidRangeSq = 500f * 500f;

        private static void AddAvoidPoint(List<Vector3> avoid, Vector3 pos, Vector3 origin, float maxSqDist)
        {
            if ((pos - origin).sqrMagnitude <= maxSqDist) avoid.Add(pos);
        }

        private static void AddAvoidBodies(List<Vector3> avoid, Rigidbody[] bodies, int realCount, Vector3 origin, float maxSqDist)
        {
            if (bodies == null || realCount <= 0) return;
            int count = Mathf.Min(realCount, bodies.Length);
            for (int i = 0; i < count; i++)
            {
                if (bodies[i] == null) continue;
                AddAvoidPoint(avoid, bodies[i].transform.position, origin, maxSqDist);
            }
        }

        private static bool IsExcludedFreeTrain(FreeTrain ft, MainTrain excludeMt, FreeTrain excludeFt)
        {
            if (ft == null) return true;
            if (ft == excludeFt) return true;
            if (excludeMt == null) return false;
            if (ft == excludeMt.freetrainMirror) return true;
            if (ft.maintrainMirror == excludeMt) return true;
            if (ft.GetComponent<MainTrain>() == excludeMt) return true;
            if (ft.wagon != null && excludeMt.wagon != null && ft.wagon.Length > 0 && ft.wagon[0] != null)
            {
                int count = Mathf.Min(excludeMt.Real_wagon_count, excludeMt.wagon.Length);
                for (int i = 0; i < count; i++)
                {
                    if (excludeMt.wagon[i] != null && ft.wagon[0] == excludeMt.wagon[i]) return true;
                }
            }
            return false;
        }

        private List<Vector3> CollectRecoveryAvoidPositions(controls ctrl, MainTrain excludeMt, FreeTrain excludeFt, Vector3 cranePos)
        {
            List<Vector3> avoid = new List<Vector3>(96);
            avoid.Add(cranePos);

            // The crane itself. On the recovering player's side ctrl.train is the crane;
            // on the crashed train owner's side the crane is a remote GhostTrain.
            if (ctrl != null && ctrl.train != null && ctrl.train != excludeMt &&
                (excludeFt == null || ctrl.train.freetrainMirror != excludeFt))
            {
                AddAvoidBodies(avoid, ctrl.train.wagon, ctrl.train.Real_wagon_count, cranePos, RecoveryAvoidRangeSq);
            }

            // Every ghost wagon: active players, parked/added trains of other players.
            if (ghosts != null)
            {
                ghosts.CollectWagonPositions(avoid, cranePos, RecoveryAvoidRangeSq);
            }

            // Locally owned trains (including their FreeTrain mirrors).
            for (int i = 0; i < ownedTrains.Count; i++)
            {
                MainTrain mt = ownedTrains[i];
                if (mt == null || mt == excludeMt) continue;
                AddAvoidBodies(avoid, mt.wagon, mt.Real_wagon_count, cranePos, RecoveryAvoidRangeSq);
                if (mt.freetrainMirror != null && mt.freetrainMirror != excludeFt)
                {
                    AddAvoidBodies(avoid, mt.freetrainMirror.wagon, mt.freetrainMirror.Real_wagon_count, cranePos, RecoveryAvoidRangeSq);
                }
            }

            // All other local free trains: added, pooled, scene and dirty scene trains.
            HashSet<FreeTrain> seen = new HashSet<FreeTrain>();
            Dictionary<string, FreeTrain> added = GetAddedTrains(ctrl);
            if (added != null)
            {
                foreach (FreeTrain ft in added.Values)
                {
                    AddAvoidFreeTrain(avoid, ft, excludeMt, excludeFt, seen, cranePos);
                }
            }
            if (ctrl != null && ctrl.freetrainpool != null)
            {
                for (int i = 0; i < ctrl.freetrainpool.Length; i++)
                {
                    AddAvoidFreeTrain(avoid, ctrl.freetrainpool[i], excludeMt, excludeFt, seen, cranePos);
                }
            }
            foreach (FreeTrain ft in dirtySceneFreeTrains)
            {
                AddAvoidFreeTrain(avoid, ft, excludeMt, excludeFt, seen, cranePos);
            }
            GameObject[] sceneTrains = GetSceneTrains(ctrl);
            if (sceneTrains != null)
            {
                for (int i = 0; i < sceneTrains.Length; i++)
                {
                    if (sceneTrains[i] == null) continue;
                    FreeTrain ft = sceneTrains[i].GetComponent<FreeTrain>();
                    if (ft == null || ft.base_train || !ft.enabled || !ft.gameObject.activeInHierarchy) continue;
                    AddAvoidFreeTrain(avoid, ft, excludeMt, excludeFt, seen, cranePos);
                }
            }

            // AI trains (local on host, puppets on clients).
            DummyTrain[] dts = UnityEngine.Object.FindObjectsOfType<DummyTrain>(true);
            for (int i = 0; i < dts.Length; i++)
            {
                DummyTrain dt = dts[i];
                if (dt == null || !dt.enabled || dt.train_hidden || dt.wagon == null) continue;
                AddAvoidBodies(avoid, dt.wagon, dt.Real_wagon_count, cranePos, RecoveryAvoidRangeSq);
            }

            // Short-lived reservations from trains recovered in the last 20s before remote snapshots converge.
            float now = Time.realtimeSinceStartup;
            for (int i = recentRecoveredPoints.Count - 1; i >= 0; i--)
            {
                if (recentRecoveredPoints[i].ExpiresAt <= now)
                {
                    recentRecoveredPoints.RemoveAt(i);
                }
                else
                {
                    AddAvoidPoint(avoid, recentRecoveredPoints[i].Pos, cranePos, RecoveryAvoidRangeSq);
                }
            }

            return avoid;
        }

        private void RecordRecentRecoverySpan(Rigidbody[] bodies, int realCount)
        {
            if (bodies == null || realCount <= 0) return;
            float expires = Time.realtimeSinceStartup + 20f;
            int max = Mathf.Min(realCount, bodies.Length);
            for (int i = 0; i < max; i++)
            {
                if (bodies[i] != null)
                {
                    recentRecoveredPoints.Add(new RecoveryReservation
                    {
                        Pos = bodies[i].transform.position,
                        ExpiresAt = expires
                    });
                }
            }
        }

        private static void AddAvoidFreeTrain(
            List<Vector3> avoid,
            FreeTrain ft,
            MainTrain excludeMt,
            FreeTrain excludeFt,
            HashSet<FreeTrain> seen,
            Vector3 cranePos)
        {
            if (ft == null || !ft.enabled || !ft.gameObject.activeInHierarchy) return;
            if (!seen.Add(ft)) return;
            if (IsExcludedFreeTrain(ft, excludeMt, excludeFt)) return;
            AddAvoidBodies(avoid, ft.wagon, ft.Real_wagon_count, cranePos, RecoveryAvoidRangeSq);
        }

        private static bool IsSegmentClearOfAvoidPositions(Vector3 a, Vector3 b, List<Vector3> avoid, float minSq)
        {
            float segLen = Vector3.Distance(a, b);
            int steps = Mathf.Max(1, Mathf.CeilToInt(segLen / 2.5f));
            for (int s = 0; s <= steps; s++)
            {
                float t = (float)s / steps;
                Vector3 sample = Vector3.Lerp(a, b, t);
                for (int i = 0; i < avoid.Count; i++)
                {
                    if ((sample - avoid[i]).sqrMagnitude < minSq) return false;
                }
            }
            return true;
        }

        private static bool IsWalkDirectionClear(
            PathAnalizer pa,
            int startCur,
            int walkInc,
            Vector3 startPos,
            float checkLen,
            List<Vector3> avoid,
            float minSq)
        {
            int cur = startCur;
            int inc = walkInc != 0 ? walkInc : 1;
            Vector3 prev = startPos;
            float walked = 0f;
            int guard = 0;
            HashSet<long> visited = new HashSet<long>();
            try
            {
                while (walked < checkLen && guard++ < 250)
                {
                    long key = ((long)cur << 2) ^ (inc > 0 ? 1L : 2L);
                    if (!visited.Add(key)) break;
                    if (cur < 0 || cur >= pa.points.Length) break;
                    Vector3 target = pa.points[cur];
                    float seg = Vector3.Distance(prev, target);
                    if (seg > 0.001f)
                    {
                        if (walked + seg >= checkLen)
                        {
                            Vector3 endPt = prev + (target - prev).normalized * (checkLen - walked);
                            if (!IsSegmentClearOfAvoidPositions(prev, endPt, avoid, minSq)) return false;
                            break;
                        }
                        if (!IsSegmentClearOfAvoidPositions(prev, target, avoid, minSq)) return false;
                        walked += seg;
                    }
                    prev = target;
                    int nCur, nInc;
                    pa.get_next_point(cur, inc, out nCur, out nInc);
                    if (nCur < 0 || nCur >= pa.points.Length) break;
                    cur = nCur;
                    inc = nInc;
                }
            }
            catch { }
            return true;
        }

        private static bool IsSpanClearOfAvoidPositions(
            PathAnalizer pa,
            int noseCur,
            int noseInc,
            Vector3 nosePos,
            float trainLen,
            List<Vector3> avoid)
        {
            if (avoid == null || avoid.Count == 0 || pa == null || pa.points == null) return true;
            const float minDist = 3.8f;
            const float minSq = minDist * minDist;
            for (int a = 0; a < avoid.Count; a++)
            {
                if ((nosePos - avoid[a]).sqrMagnitude < minSq) return false;
            }
            int dir = noseInc != 0 ? noseInc : 1;
            if (!IsWalkDirectionClear(pa, noseCur, dir, nosePos, 10f, avoid, minSq)) return false;
            if (!IsWalkDirectionClear(pa, noseCur, -dir, nosePos, trainLen + 10f, avoid, minSq)) return false;
            return true;
        }

        private bool TryComputeTrackPosAheadOfCrane(
            float[] firstAxisDist,
            float[] secondAxisDist,
            float lastAxisDist,
            int realWagonCount,
            int craneCur,
            int craneIncrement,
            Vector3 cranePos,
            int targetPpLen,
            List<Vector3> avoidPositions,
            out Vector3 outPos,
            out Vector3 outPosForRev,
            out int outCur,
            out int outIncrement,
            out int outPpCur,
            out int[] outPp,
            out int[] outPpi)
        {
            outPos = cranePos;
            outPosForRev = cranePos;
            outCur = craneCur;
            outIncrement = craneIncrement != 0 ? craneIncrement : 1;
            int ppLen = targetPpLen > 4 ? targetPpLen : 122;
            outPpCur = ppLen - 1;
            outPp = new int[ppLen];
            outPpi = new int[ppLen];

            PathAnalizer pa = PathAnalizer.PA;
            if (pa == null || pa.points == null || craneCur < 0 || craneCur >= pa.points.Length)
            {
                return false;
            }

            float totalLen = lastAxisDist + 6f;
            for (int i = 0; i < realWagonCount && firstAxisDist != null && i < firstAxisDist.Length; i++)
            {
                totalLen += firstAxisDist[i] + (secondAxisDist != null && i < secondAxisDist.Length ? secondAxisDist[i] : 0f);
            }
            if (totalLen < 20f) totalLen = 20f;

            int dir = craneIncrement != 0 ? craneIncrement : 1;
            float[] forwardMargins = new float[] { 40f, 80f, 130f, 190f, 260f, 340f };
            float[] backwardMargins = new float[] { 110f, 150f, 200f, 260f, 330f };

            bool found = false;
            // 1. Try ahead of crane nose (+dir) with increasing margins until completely clear of crane/other trains.
            for (int m = 0; m < forwardMargins.Length && !found; m++)
            {
                float req = totalLen + forwardMargins[m];
                Vector3 candPos;
                int candCur, candInc;
                float candDist;
                bool candDead;
                try
                {
                    if (TryWalkAheadSafe(pa, craneCur, dir, cranePos, req, out candPos, out candCur, out candInc, out candDist, out candDead) &&
                        !candDead && candDist >= req - 0.5f &&
                        IsSpanClearOfAvoidPositions(pa, candCur, candInc, candPos, totalLen, avoidPositions))
                    {
                        outPos = candPos;
                        outCur = candCur;
                        outIncrement = candInc;
                        found = true;
                    }
                }
                catch { }
            }

            // 2. If ahead is blocked/dead-end, try behind the crane (-dir) stepping past the entire crane body (95..330m) + train length.
            for (int m = 0; m < backwardMargins.Length && !found; m++)
            {
                float req = backwardMargins[m] + totalLen;
                Vector3 candPos;
                int candCur, candInc;
                float candDist;
                bool candDead;
                try
                {
                    if (TryWalkAheadSafe(pa, craneCur, -dir, cranePos, req, out candPos, out candCur, out candInc, out candDist, out candDead) &&
                        !candDead && candDist >= req - 0.5f &&
                        IsSpanClearOfAvoidPositions(pa, candCur, candInc, candPos, totalLen, avoidPositions))
                    {
                        outPos = candPos;
                        outCur = candCur;
                        outIncrement = candInc;
                        found = true;
                    }
                }
                catch { }
            }

            // 3. Systematic fallback: search progressively farther along the track in both
            //    directions until a span is completely clear. Never return an overlapping
            //    position - if nothing is clear, refuse the recovery instead of stacking trains.
            if (!found)
            {
                float[] fallbackSteps = new float[] { 120f, 180f, 260f, 360f, 480f, 620f, 780f };
                for (int m = 0; m < fallbackSteps.Length && !found; m++)
                {
                    float reqForward = totalLen + fallbackSteps[m];
                    Vector3 candPos;
                    int candCur, candInc;
                    float candDist;
                    bool candDead;
                    try
                    {
                        if (TryWalkAheadSafe(pa, craneCur, dir, cranePos, reqForward, out candPos, out candCur, out candInc, out candDist, out candDead) &&
                            !candDead && candDist >= reqForward - 0.5f &&
                            IsSpanClearOfAvoidPositions(pa, candCur, candInc, candPos, totalLen, avoidPositions))
                        {
                            outPos = candPos;
                            outCur = candCur;
                            outIncrement = candInc;
                            found = true;
                        }
                    }
                    catch { }

                    if (found) break;

                    float reqBackward = totalLen + 95f + fallbackSteps[m];
                    try
                    {
                        if (TryWalkAheadSafe(pa, craneCur, -dir, cranePos, reqBackward, out candPos, out candCur, out candInc, out candDist, out candDead) &&
                            !candDead && candDist >= reqBackward - 0.5f &&
                            IsSpanClearOfAvoidPositions(pa, candCur, candInc, candPos, totalLen, avoidPositions))
                        {
                            outPos = candPos;
                            outCur = candCur;
                            outIncrement = candInc;
                            found = true;
                        }
                    }
                    catch { }
                }
            }

            if (!found) return false;

            // Fill points_passed backward from outCur just like FreeTrain.reinit_passed_points() does.
            int pCur = outCur;
            int pInc = -outIncrement;
            try
            {
                for (int idx = ppLen - 1; idx >= 0; idx--)
                {
                    int nCur, nInc;
                    pa.get_next_point(pCur, pInc, out nCur, out nInc);
                    if (nCur >= 0 && nCur < pa.points.Length)
                    {
                        pCur = nCur;
                        pInc = nInc;
                    }
                    outPp[idx] = pCur;
                    outPpi[idx] = -pInc;
                }
                outPosForRev = pa.points[outPp[ppLen - 1]];
            }
            catch
            {
                for (int idx = 0; idx < ppLen; idx++)
                {
                    outPp[idx] = outCur;
                    outPpi[idx] = outIncrement;
                }
                outPosForRev = cranePos;
            }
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

            mt.StopAllCoroutines();

            Vector3 newPos;
            Vector3 newPosRev;
            int newCur, newInc, newPpCur;
            int[] newPp;
            int[] newPpi;
            int ppLen = mt.points_passed != null ? mt.points_passed.Length : 122;
            List<Vector3> avoid = CollectRecoveryAvoidPositions(ctrl, mt, null, cranePos);
            if (!TryComputeTrackPosAheadOfCrane(mt.first_axis_distance, mt.second_axis_distance, mt.last_axis_distance,
                mt.Real_wagon_count, craneCur, craneIncrement, cranePos, ppLen, avoid,
                out newPos, out newPosRev, out newCur, out newInc, out newPpCur, out newPp, out newPpi))
            {
                SetStatus("Нет свободного пути для восстановления состава — освободите путь.");
                return;
            }

            ClearRepairSignsForTrain(ctrl, mt.wagon_tc, mt.Real_wagon_count);
            ClearCrashFxOnWagons(mt.wagon, mt.Real_wagon_count);

            int count = Mathf.Min(mt.Real_wagon_count, mt.wagon.Length);
            for (int i = 0; i < count; i++)
            {
                if (mt.wagon[i] == null) continue;
                mt.wagon[i].gameObject.SetActive(true);
                if (mt.wagon[i].transform.childCount > 0)
                {
                    mt.wagon[i].transform.GetChild(0).gameObject.SetActive(true);
                }
                mt.wagon[i].isKinematic = true;
                mt.wagon[i].useGravity = false;
                mt.wagon[i].velocity = Vector3.zero;
                mt.wagon[i].angularVelocity = Vector3.zero;
                if (mt.wagon_collided != null && i < mt.wagon_collided.Length) mt.wagon_collided[i] = false;
                if (mt.wagon_tc != null && i < mt.wagon_tc.Length && mt.wagon_tc[i] != null)
                {
                    mt.wagon_tc[i].collided = false;
                    mt.wagon_tc[i].need_to_station = false;
                }
            }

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

            mt.speed = 0f;
            mt.calc_speed = 0f;
            mt.speed_sign = 1;
            mt.reversed = false;
            mt.engine_force_mult = 0f;
            mt.brake_force_mult = 0f;
            mt.crash_brake_force = 0f;
            mt.train_collided = false;
            mt.train_disabled = false;
            if (LanPatches.MtFirstAxisField != null && LanPatches.MtFirstAxisPosMethod != null)
            {
                try
                {
                    LanPatches.MtFirstAxisField.SetValue(mt, Delegate.CreateDelegate(LanPatches.MtFirstAxisField.FieldType, mt, LanPatches.MtFirstAxisPosMethod));
                }
                catch { }
            }

            try { if (CrashCollidersManager.CCM != null) CrashCollidersManager.CCM.Restart(); } catch { }
            LanPatches.EnsureMainTrainRuntimeRefs(mt);
            mt.enabled = true;
            mt.setpos();
            Physics.SyncTransforms();

            for (int i = 0; i < count; i++)
            {
                if (mt.wagon[i] == null) continue;
                mt.wagon[i].isKinematic = false;
                mt.wagon[i].useGravity = false;
                mt.wagon[i].velocity = Vector3.zero;
                mt.wagon[i].angularVelocity = Vector3.zero;
            }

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
            if (ctrl.train == mt && ctrl.cameracontrol != null)
            {
                try { ctrl.cameracontrol.set_camera_point_from_mem(); } catch { }
            }
            GhostCollisionGraceUntil = Time.realtimeSinceStartup + 2.5f;
            if (ghosts != null) ghosts.DisarmCollidersNear(mt);
            RecordRecentRecoverySpan(mt.wagon, mt.Real_wagon_count);
            PlayerSnapshot recSnap = CaptureTrainSnapshot(mt, ctrl.train == mt ? (byte)0 : GetOrAssignSlot(mt, 1, 15));
            if (recSnap != null) SendSnapshot(recSnap);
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
            ft.repair_train_running = false;
            EnsureFreeTrainRuntimeRefs(ft);

            Vector3 newPos;
            Vector3 newPosRev;
            int newCur, newInc, newPpCur;
            int[] newPp;
            int[] newPpi;
            int ppLen = ft.points_passed != null ? ft.points_passed.Length : 122;
            List<Vector3> avoid = CollectRecoveryAvoidPositions(ctrl, null, ft, cranePos);
            if (!TryComputeTrackPosAheadOfCrane(ft.first_axis_distance, ft.second_axis_distance, ft.last_axis_distance,
                ft.Real_wagon_count, craneCur, craneIncrement, cranePos, ppLen, avoid,
                out newPos, out newPosRev, out newCur, out newInc, out newPpCur, out newPp, out newPpi))
            {
                SetStatus("Нет свободного пути для восстановления состава — освободите путь.");
                return;
            }

            ClearRepairSignsForTrain(ctrl, ft.wagon_tc, ft.Real_wagon_count);
            ClearCrashFxOnWagons(ft.wagon, ft.Real_wagon_count);

            int count = Mathf.Min(ft.Real_wagon_count, ft.wagon.Length);
            for (int i = 0; i < count; i++)
            {
                if (ft.wagon[i] == null) continue;
                ft.wagon[i].gameObject.SetActive(true);
                if (ft.wagon[i].transform.childCount > 0)
                {
                    ft.wagon[i].transform.GetChild(0).gameObject.SetActive(true);
                }
                ft.wagon[i].isKinematic = true;
                ft.wagon[i].useGravity = false;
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

            ft.pos = newPos;
            ft.pos_for_reverse = newPosRev;
            ft.cur = newCur;
            ft.increment = newInc;
            ft.reversed = false;
            ft.points_passed_cur = newPpCur;
            if (newPp != null && ft.points_passed != null && newPp.Length == ft.points_passed.Length)
            {
                Array.Copy(newPp, ft.points_passed, newPp.Length);
            }
            if (newPpi != null && ft.points_passed_increment != null && newPpi.Length == ft.points_passed_increment.Length)
            {
                Array.Copy(newPpi, ft.points_passed_increment, newPpi.Length);
            }

            ft.speed = 0f;
            ft.calc_speed = 0f;
            ft.train_collided = false;
            if (ft.maintrainMirror != null)
            {
                ft.maintrainMirror.train_collided = false;
                ft.maintrainMirror.train_disabled = false;
            }

            try { if (CrashCollidersManager.CCM != null) CrashCollidersManager.CCM.Restart(); } catch { }
            ft.enabled = true;
            ft.setpos();
            Physics.SyncTransforms();

            for (int i = 0; i < count; i++)
            {
                if (ft.wagon[i] == null) continue;
                ft.wagon[i].isKinematic = false;
                ft.wagon[i].useGravity = false;
                ft.wagon[i].velocity = Vector3.zero;
                mtSetZeroVel(ft.wagon[i]);
            }

            ft.occupy_all_points();
            GhostCollisionGraceUntil = Time.realtimeSinceStartup + 2.5f;
            if (ctrl.train != null && ghosts != null) ghosts.DisarmCollidersNear(ctrl.train);
            RecordRecentRecoverySpan(ft.wagon, ft.Real_wagon_count);
            byte ftSlot = FindAssignedSlotByFreeTrain(ft, ft.maintrainMirror);
            if (ftSlot > 0)
            {
                PlayerSnapshot ftSnap = CaptureFreeTrainSnapshot(ft, ftSlot);
                if (ftSnap != null) SendSnapshot(ftSnap);
            }
            SetStatus("Восстановительный поезд поставил состав на рельсы!");
        }

        private static void mtSetZeroVel(Rigidbody rb)
        {
            if (rb == null) return;
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }

        public void TryRequestSwitchToGhost(int ownerId, byte slot)
        {
            if (!IsConnected || !levelReady || slot == 0 || ownerId == LocalPlayerId) return;

            float now = Time.realtimeSinceStartup;
            if (now - lastClaimAt < 1.0f) return;

            controls ctrl = controls.CTRL;
            MainTrain localTrain = ctrl != null ? ctrl.train : null;
            bool moveRunning = localTrain != null && FreeTrainMoveRunningField != null && (bool)FreeTrainMoveRunningField.GetValue(localTrain);
            if (localTrain == null || moveRunning) return;
            if (!localTrain.train_collided && localTrain.speed > 0.3f)
            {
                SetStatus("Остановите поезд перед переключением на другой состав.");
                return;
            }

            GhostTrain ghost;
            if (ghosts == null || !ghosts.TryGetGhost(ownerId, slot, out ghost)) return;
            LanPlayer owner = FindPlayer(ownerId);
            if (Reconnecting || owner?.Away == true)
            {
                SetStatus("Нет связи с владельцем поезда.");
                return;
            }
            if (!ghost.AccessOpen || (slot <= 15 && owner != null && !owner.AccessOpen))
            {
                SetStatus("Владелец закрыл доступ к этому поезду.");
                return;
            }
            if (!ghost.Switchable || ghost.Collided || ghost.CurrentSpeed > 0.3f)
            {
                SetStatus("Этот состав нельзя переключить сейчас.");
                return;
            }

            lastClaimAt = now;
            if (Mode == LanMode.Host && server != null)
            {
                SendToPlayer(ownerId, Protocol.ClaimTrain(0, ownerId, slot));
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
            if (mt == null) return null;
            if (requireSwitchable && mt.train_disabled) mt.train_disabled = false;

            string sourceName = ResolveTrainPrefabName(mt, ft);
            if (string.IsNullOrEmpty(sourceName))
            {
                string rawFt = !string.IsNullOrEmpty(ft.sourceName)
                    ? ResolveCleanPrefabString(ft.sourceName)
                    : ResolveBaseTrainName(ft.gameObject);
                if (!string.IsNullOrEmpty(rawFt) && DoesPrefabExist(rawFt)) sourceName = rawFt;
            }
            int wCount = Mathf.Min(ft.Real_wagon_count, ft.wagon.Length);
            string[] wagonSources = new string[wCount];
            int[] wagonTexVersions = new int[wCount];
            byte[] cargo = new byte[wCount];
            int[] wagonRev = new int[wCount];
            float[] wDoorAnims = new float[wCount];
            int[] wDoorSides = new int[wCount];
            float[] firstDist = new float[wCount];
            float[] secondDist = new float[wCount];
            int defaultTex = ft.texture_version != 0 ? ft.texture_version : mt.texture_version;
            for (int i = 0; i < wCount; i++)
            {
                TrainCollisionMain tc = (ft.wagon_tc != null && i < ft.wagon_tc.Length) ? ft.wagon_tc[i] : null;
                string wSrc = ResolveWagonSourceName(ft.wagon[i], tc);
                wagonSources[i] = (!string.IsNullOrEmpty(wSrc) && DoesPrefabExist(wSrc)) ? wSrc : (sourceName ?? "");
                cargo[i] = GetCargo(ft.wagon[i]);
                wagonTexVersions[i] = ResolveWagonTextureVersion(mt, ft.wagon[i], tc, defaultTex);
                wagonRev[i] = tc != null ? tc.reversed_int : 1;
                wDoorAnims[i] = tc != null ? tc.door_anim : 0f;
                wDoorSides[i] = tc != null ? tc.station_side_cur : 0;
                firstDist[i] = (ft.first_axis_distance != null && i < ft.first_axis_distance.Length) ? ft.first_axis_distance[i] : 0f;
                secondDist[i] = (ft.second_axis_distance != null && i < ft.second_axis_distance.Length) ? ft.second_axis_distance[i] : 0f;
            }

            if (string.IsNullOrEmpty(sourceName) && wCount > 0)
            {
                sourceName = wagonSources[0];
            }
            if (string.IsNullOrEmpty(sourceName)) return null;

            int customIdx = sourceName.IndexOf("_custom_", StringComparison.Ordinal);
            if (customIdx > 0) sourceName = sourceName.Substring(0, customIdx);

            int baseTexVer = defaultTex;
            if (baseTexVer < 0)
            {
                baseTexVer = (wCount > 0 && wagonTexVersions[0] >= 0) ? wagonTexVersions[0] : 0;
            }

            TrainTransferData transfer = new TrainTransferData
            {
                TargetPlayerId = targetPlayerId,
                SourceOwnerId = LocalPlayerId,
                SourceSlot = slot,
                SourceName = sourceName,
                TextureVersion = baseTexVer,
                BornWagonCount = wCount,
                WagonSourceNames = wagonSources,
                WagonTextureVersions = wagonTexVersions,
                WagonCargo = cargo,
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
                if ((ft == null || !ft.enabled) && mt.freetrain != null && mt.freetrain.enabled)
                {
                    ft = mt.freetrain;
                }
            }
            else if (ft != null)
            {
                mt = ft.GetComponent<MainTrain>();
            }

            if (!LocalAccessOpen && (slot <= 15 || IsUserAddedFreeTrain(ft)))
            {
                return;
            }

            TrainTransferData transfer = ExtractAndReleaseLocalTrain(ctrl, ft, mt, requesterId, slot, obj, true);
            if (transfer == null) return;

            byte[] msg = Protocol.TransferTrain(transfer);
            if (Mode == LanMode.Host && server != null)
            {
                SendToPlayer(requesterId, msg);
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
            GhostCollisionGraceUntil = Time.realtimeSinceStartup + 1.5f;
            HideLocalDuplicatesForTransfer(data.SourceName, data.Pos);
            if (ghosts != null) ghosts.RemoveSlot(data.SourceOwnerId, data.SourceSlot);
            StartCoroutine(ApplyTransferredTrainCoroutine(data));
        }

        private void HideLocalDuplicatesForTransfer(string sourceName, Vector3 pos)
        {
            controls ctrl = controls.CTRL;
            if (ctrl == null || string.IsNullOrEmpty(sourceName)) return;

            HashSet<FreeTrain> seen = new HashSet<FreeTrain>();
            GameObject[] sceneTrains = GetSceneTrains(ctrl);
            if (sceneTrains != null)
            {
                for (int i = 0; i < sceneTrains.Length; i++)
                {
                    if (sceneTrains[i] == null) continue;
                    TryHideTransferDuplicate(ctrl, sceneTrains[i].GetComponent<FreeTrain>(), sourceName, pos, seen);
                }
            }

            Dictionary<string, FreeTrain> added = GetAddedTrains(ctrl);
            if (added != null)
            {
                foreach (FreeTrain ft in added.Values)
                {
                    TryHideTransferDuplicate(ctrl, ft, sourceName, pos, seen);
                }
            }
            if (ctrl.freetrainpool != null)
            {
                for (int i = 0; i < ctrl.freetrainpool.Length; i++)
                {
                    TryHideTransferDuplicate(ctrl, ctrl.freetrainpool[i], sourceName, pos, seen);
                }
            }
        }

        private void TryHideTransferDuplicate(
            controls ctrl,
            FreeTrain ft,
            string sourceName,
            Vector3 pos,
            HashSet<FreeTrain> seen)
        {
            if (ft == null || !seen.Add(ft)) return;
            if (ft.base_train || !ft.enabled || !ft.gameObject.activeInHierarchy) return;
            if (hiddenSceneFreeTrains.Contains(ft)) return;
            if (ft.wagon == null || ft.Real_wagon_count <= 0) return;
            if (ft.wagon[0] != null && IsOwnedWagon(ft.wagon[0])) return;
            if (ctrl != null && ctrl.train != null && ft == ctrl.train.freetrainMirror) return;

            string src = ResolveTrainPrefabName(ft.GetComponent<MainTrain>(), ft);
            if (string.IsNullOrEmpty(src) || !string.Equals(src, sourceName, StringComparison.Ordinal)) return;

            Vector3 localHead = ft.wagon[0] != null ? ft.wagon[0].transform.position : ft.pos;
            if ((localHead - pos).sqrMagnitude > 64f) return;

            hiddenSceneFreeTrains.Add(ft);
            dirtySceneFreeTrains.Remove(ft);
            byte slot;
            if (assignedSlots.TryGetValue(ft, out slot))
            {
                assignedSlots.Remove(ft);
                activeSentSlots.Remove(slot);
                if (slot > 0) SendRemoveSlot(slot);
            }
            MainTrain mt = ft.GetComponent<MainTrain>();
            if (mt != null)
            {
                ownedTrains.Remove(mt);
                byte mSlot;
                if (assignedSlots.TryGetValue(mt, out mSlot))
                {
                    assignedSlots.Remove(mt);
                    activeSentSlots.Remove(mSlot);
                    if (mSlot > 0) SendRemoveSlot(mSlot);
                }
            }
            PathAnalizer pa = PathAnalizer.PA;
            if (pa != null)
            {
                ClearTrainIdFromPathAnalizer(pa, ft.train_id);
                if (mt != null) ClearTrainIdFromPathAnalizer(pa, mt.train_id);
            }
            Dictionary<int, TrainCollisionMain> tcDict =
                WagonTcDictField != null ? (WagonTcDictField.GetValue(ctrl) as Dictionary<int, TrainCollisionMain>) : null;
            if (tcDict != null)
            {
                try { ft.RemoveWagonsFromDictionary(ref tcDict); } catch { }
            }
            ft.StopAllCoroutines();
            ft.train_collided = false;
            ft.repair_train_running = false;
            ft.Hide_Train();
        }

        private void SyncTargetsHost(controls ctrl, bool force)
        {
            if (Mode != LanMode.Host || ctrl == null || ctrl.targets == null) return;
            int hash = ctrl.currentTarget * 397;
            for (int i = 0; i < ctrl.targets.Length; i++)
            {
                Targets t = ctrl.targets[i];
                if (t == null) continue;
                unchecked
                {
                    hash = hash * 31 + t.type;
                    hash = hash * 31 + t.station;
                    hash = hash * 31 + t.path;
                    hash = hash * 31 + Mathf.RoundToInt(t.completeTime * 10f);
                }
            }
            if (!force && hash == lastTargetsHash) return;
            lastTargetsHash = hash;
            BroadcastToReady(Protocol.TargetsSync(ctrl.currentTarget, ctrl.targets), -1);
        }

        private void SyncRoadEventsHost(bool force)
        {
            if (Mode != LanMode.Host) return;

            TrackDamage td = TrackDamage.TD;
            TrackDamageObj[] tdPool = (td != null && TdPoolField != null) ? (TdPoolField.GetValue(td) as TrackDamageObj[]) : null;
            TrackRoughness tr = TrackRoughness.TR;
            TrackRoughnessObj[] trPool = tr != null ? tr.trackRoughnessPool : null;
            Snowdrifts sd = Snowdrifts.SD;
            Snowdrift[] sdPool = (sd != null && SdPoolField != null) ? (SdPoolField.GetValue(sd) as Snowdrift[]) : null;
            RailDirtGenerator rdg = RailDirtGenerator.RDG;
            RailDirt[] rdgPool = (rdg != null && RdgPoolField != null) ? (RdgPoolField.GetValue(rdg) as RailDirt[]) : null;

            List<int> activeTd = new List<int>();
            List<int> activeTr = new List<int>();
            List<int> activeSd = new List<int>();
            List<int> activeRdg = new List<int>();
            var wires = Wires;

            int hash = 17;
            unchecked
            {
                if (tdPool != null)
                {
                    for (int i = 0; i < tdPool.Length; i++)
                    {
                        if (tdPool[i] != null && tdPool[i].gameObject.activeSelf)
                        {
                            activeTd.Add(i);
                            hash = hash * 31 + i + tdPool[i].point * 7;
                        }
                    }
                }
                hash = hash * 397 + activeTd.Count;
                if (wires != null)
                    for (int i = 0; i < wires.Length; i++)
                        if (wires[i] != null && wires[i].gameObject.activeSelf)
                            hash = hash * 31 + 1 + i + wires[i].point * 7;

                if (trPool != null)
                {
                    for (int i = 0; i < trPool.Length; i++)
                    {
                        if (trPool[i] != null && trPool[i].gameObject.activeSelf)
                        {
                            activeTr.Add(i);
                            var state = new TrackRoughnessObjData();
                            trPool[i].SaveData(ref state);
                            hash = hash * 31 + i + RoughnessHash(state);
                        }
                    }
                }
                hash = hash * 397 + activeTr.Count;

                if (sdPool != null)
                {
                    for (int i = 0; i < sdPool.Length; i++)
                    {
                        if (sdPool[i] != null && sdPool[i].gameObject.activeSelf && !sdPool[i].IsClear())
                        {
                            activeSd.Add(i);
                            hash = hash * 31 + i;
                        }
                    }
                }
                hash = hash * 397 + activeSd.Count;

                if (rdgPool != null)
                {
                    for (int i = 0; i < rdgPool.Length; i++)
                    {
                        if (rdgPool[i] != null && rdgPool[i].gameObject.activeSelf && !rdgPool[i].IsClear() && rdgPool[i].GetOpacity() >= 0.02f)
                        {
                            activeRdg.Add(i);
                            hash = hash * 31 + i;
                        }
                    }
                }
                hash = hash * 397 + activeRdg.Count;
            }

            if (!force && hash == lastRoadEventsHash) return;
            lastRoadEventsHash = hash;

            byte[] msg = Protocol.RoadEventsSync(w =>
            {
                w.Write((ushort)activeTd.Count);
                for (int k = 0; k < activeTd.Count; k++)
                {
                    int idx = activeTd[k];
                    TrackDamageObj o = tdPool[idx];
                    w.Write((ushort)idx);
                    w.Write(o.point);
                    w.Write(o.pos.x);
                    w.Write(o.pos.y);
                    w.Write(o.pos.z);
                    w.Write(o.speedLimit);
                    w.Write(o.distToSetLimit);
                }

                w.Write((ushort)activeTr.Count);
                for (int k = 0; k < activeTr.Count; k++)
                {
                    int idx = activeTr[k];
                    TrackRoughnessObjData d = new TrackRoughnessObjData();
                    trPool[idx].SaveData(ref d);
                    w.Write((ushort)idx);
                    WriteRoughnessData(w, d);
                }

                w.Write((ushort)activeSd.Count);
                for (int k = 0; k < activeSd.Count; k++)
                {
                    int idx = activeSd[k];
                    Snowdrift o = sdPool[idx];
                    Vector3 p = o.transform.position;
                    Quaternion r = o.transform.rotation;
                    w.Write((ushort)idx);
                    w.Write(p.x);
                    w.Write(p.y);
                    w.Write(p.z);
                    w.Write(r.x);
                    w.Write(r.y);
                    w.Write(r.z);
                    w.Write(r.w);
                    w.Write(o.GetOpacity());
                }

                w.Write((sbyte)(rdg != null && rdg.generationIncrement < 0 ? -1 : 1));
                w.Write((ushort)activeRdg.Count);
                for (int k = 0; k < activeRdg.Count; k++)
                {
                    int idx = activeRdg[k];
                    RailDirt o = rdgPool[idx];
                    Vector3 p = o.transform.position;
                    Quaternion r = o.transform.rotation;
                    w.Write((ushort)idx);
                    w.Write(p.x);
                    w.Write(p.y);
                    w.Write(p.z);
                    w.Write(r.x);
                    w.Write(r.y);
                    w.Write(r.z);
                    w.Write(r.w);
                    w.Write(o.posOnPath.x);
                    w.Write(o.posOnPath.y);
                    w.Write(o.posOnPath.z);
                    w.Write(o.GetOpacity());
                }
                WriteWires(w, wires);
            });

            BroadcastToReady(msg, -1);
        }

        private void ApplyRoadEventsSyncOnClient(BinaryReader r)
        {
            TrackDamage td = TrackDamage.TD;
            TrackDamageObj[] tdPool = (td != null && TdPoolField != null) ? (TdPoolField.GetValue(td) as TrackDamageObj[]) : null;
            TrackRoughness tr = TrackRoughness.TR;
            TrackRoughnessObj[] trPool = tr != null ? tr.trackRoughnessPool : null;
            Snowdrifts sd = Snowdrifts.SD;
            Snowdrift[] sdPool = (sd != null && SdPoolField != null) ? (SdPoolField.GetValue(sd) as Snowdrift[]) : null;
            RailDirtGenerator rdg = RailDirtGenerator.RDG;
            RailDirt[] rdgPool = (rdg != null && RdgPoolField != null) ? (RdgPoolField.GetValue(rdg) as RailDirt[]) : null;

            clientRoadDamageActive.Clear();
            int tdCount = r.ReadUInt16();
            for (int k = 0; k < tdCount; k++)
            {
                int idx = r.ReadUInt16();
                int pt = r.ReadInt32();
                Vector3 pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                int spdLim = r.ReadInt32();
                float distLim = r.ReadSingle();
                clientRoadDamageActive.Add(idx);

                if (td != null && tdPool != null && idx < tdPool.Length && tdPool[idx] != null)
                {
                    TrackDamageObj o = tdPool[idx];
                    if (!o.gameObject.activeSelf || o.point != pt || (o.pos - pos).sqrMagnitude > 1f)
                    {
                        if (TdSetTrackDamageMethod != null)
                        {
                            try
                            {
                                td.StartCoroutine((System.Collections.IEnumerator)TdSetTrackDamageMethod.Invoke(td, new object[] { idx, pt, pos, spdLim, distLim }));
                            }
                            catch { }
                        }
                    }
                }
            }
            if (td != null && tdPool != null)
            {
                for (int i = 0; i < tdPool.Length; i++)
                {
                    if (tdPool[i] != null && tdPool[i].gameObject.activeSelf && !clientRoadDamageActive.Contains(i))
                    {
                        if (TdSetTrackDamageMethod != null)
                        {
                            try
                            {
                                td.StartCoroutine((System.Collections.IEnumerator)TdSetTrackDamageMethod.Invoke(td, new object[] { i, tdPool[i].point, tdPool[i].pos, -1, tdPool[i].distToSetLimit }));
                            }
                            catch { tdPool[i].gameObject.SetActive(false); }
                        }
                        else
                        {
                            tdPool[i].gameObject.SetActive(false);
                        }
                    }
                }
            }

            clientRoadRoughnessActive.Clear();
            int trCount = r.ReadUInt16();
            for (int k = 0; k < trCount; k++)
            {
                int idx = r.ReadUInt16();
                TrackRoughnessObjData d = ReadRoughnessData(r);
                clientRoadRoughnessActive.Add(idx);

                if (trPool != null && idx < trPool.Length && trPool[idx] != null && d != null)
                {
                    try
                    {
                        var obj = trPool[idx];
                        if (obj.gameObject.activeSelf)
                        {
                            var current = new TrackRoughnessObjData();
                            obj.SaveData(ref current);
                            if (RoughnessHash(current) == RoughnessHash(d)) continue;
                            if (current.fullyFound && (!d.fullyFound || current.pointStart != d.pointStart ||
                                current.pointEnd != d.pointEnd))
                                tr.SetSpeedLimits(current.pointStart, current.pointEnd, current.distToSetLimit, -1);
                        }
                        obj.StopAllCoroutines();
                        obj.transform.position = d.pos;
                        obj.gameObject.SetActive(true);
                        // Only the host advances discovery and grinding timers.
                        d.checkIfFullyFound_running = d.checkAllRoughnessAreLower_running = false;
                        obj.LoadData(ref d);
                        obj.ShowIcon(d.showOnMap && controls.CTRL != null && controls.CTRL.minimap_enabled);
                    }
                    catch (Exception ex) { Log("Track roughness sync: " + ex.Message); }
                }
            }
            if (tr != null && trPool != null)
            {
                for (int i = 0; i < trPool.Length; i++)
                {
                    if (trPool[i] != null && trPool[i].gameObject.activeSelf && !clientRoadRoughnessActive.Contains(i))
                    {
                        try { tr.SetSpeedLimits(trPool[i].pointStart, trPool[i].pointEnd, trPool[i].distToSetLimit, -1); } catch { }
                        trPool[i].gameObject.SetActive(false);
                    }
                }
            }

            clientRoadSnowActive.Clear();
            int sdCount = r.ReadUInt16();
            for (int k = 0; k < sdCount; k++)
            {
                int idx = r.ReadUInt16();
                Vector3 pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                Quaternion rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                float op = r.ReadSingle();
                clientRoadSnowActive.Add(idx);

                if (sdPool != null && idx < sdPool.Length && sdPool[idx] != null)
                {
                    Snowdrift o = sdPool[idx];
                    if (!o.gameObject.activeSelf || o.IsClear() || (o.transform.position - pos).sqrMagnitude > 0.25f)
                    {
                        o.gameObject.SetActive(true);
                        o.transform.SetPositionAndRotation(pos, rot);
                        o.ReInit();
                        o.SetOpacity(op);
                        o.SetPos();
                    }
                }
            }
            if (sdPool != null)
            {
                for (int i = 0; i < sdPool.Length; i++)
                {
                    if (sdPool[i] != null && sdPool[i].gameObject.activeSelf && !clientRoadSnowActive.Contains(i))
                    {
                        try { sdPool[i].CleanAllVertex(); } catch { }
                        sdPool[i].gameObject.SetActive(false);
                    }
                }
            }

            clientRoadDirtActive.Clear();
            int dirtDirection = r.ReadSByte();
            if (rdg != null) rdg.generationIncrement = dirtDirection < 0 ? -1 : 1;
            int rdgCount = r.ReadUInt16();
            for (int k = 0; k < rdgCount; k++)
            {
                int idx = r.ReadUInt16();
                Vector3 pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                Quaternion rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                Vector3 posOnPath = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                float op = r.ReadSingle();
                clientRoadDirtActive.Add(idx);

                if (rdgPool != null && idx < rdgPool.Length && rdgPool[idx] != null)
                {
                    RailDirt o = rdgPool[idx];
                    if (!o.gameObject.activeSelf || o.IsClear() || (o.transform.position - pos).sqrMagnitude > 0.25f)
                    {
                        o.gameObject.SetActive(true);
                        o.transform.SetPositionAndRotation(pos, rot);
                        o.posOnPath = posOnPath;
                        o.ReInit();
                        o.SetOpacity(op);
                    }
                }
            }
            if (rdgPool != null)
            {
                for (int i = 0; i < rdgPool.Length; i++)
                {
                    if (rdgPool[i] != null && rdgPool[i].gameObject.activeSelf && !clientRoadDirtActive.Contains(i))
                    {
                        try { rdgPool[i].DisableColliderAndMinimapRender(); } catch { }
                        rdgPool[i].gameObject.SetActive(false);
                    }
                }
            }
            ReadWires(r);
        }

        private void CheckClientRoadEventsFixed()
        {
            if (Mode != LanMode.Client || client == null) return;
            CheckWireRepairs();

            if (clientRoadDamageActive.Count > 0)
            {
                TrackDamage td = TrackDamage.TD;
                TrackDamageObj[] tdPool = (td != null && TdPoolField != null) ? (TdPoolField.GetValue(td) as TrackDamageObj[]) : null;
                if (tdPool != null)
                {
                    List<int> done = null;
                    foreach (int idx in clientRoadDamageActive)
                    {
                        if (idx >= 0 && idx < tdPool.Length && tdPool[idx] != null && !tdPool[idx].gameObject.activeSelf)
                        {
                            if (done == null) done = new List<int>();
                            done.Add(idx);
                        }
                    }
                    if (done != null)
                    {
                        for (int i = 0; i < done.Count; i++)
                        {
                            clientRoadDamageActive.Remove(done[i]);
                            client.Send(Protocol.RoadEventAction(0, (ushort)done[i]));
                        }
                    }
                }
            }

            if (clientRoadSnowActive.Count > 0)
            {
                Snowdrifts sd = Snowdrifts.SD;
                Snowdrift[] sdPool = (sd != null && SdPoolField != null) ? (SdPoolField.GetValue(sd) as Snowdrift[]) : null;
                if (sdPool != null)
                {
                    List<int> done = null;
                    foreach (int idx in clientRoadSnowActive)
                    {
                        if (idx >= 0 && idx < sdPool.Length && sdPool[idx] != null && (!sdPool[idx].gameObject.activeSelf || sdPool[idx].IsClear()))
                        {
                            if (done == null) done = new List<int>();
                            done.Add(idx);
                        }
                    }
                    if (done != null)
                    {
                        for (int i = 0; i < done.Count; i++)
                        {
                            clientRoadSnowActive.Remove(done[i]);
                            client.Send(Protocol.RoadEventAction(2, (ushort)done[i]));
                        }
                    }
                }
            }

            if (clientRoadDirtActive.Count > 0)
            {
                RailDirtGenerator rdg = RailDirtGenerator.RDG;
                RailDirt[] rdgPool = (rdg != null && RdgPoolField != null) ? (RdgPoolField.GetValue(rdg) as RailDirt[]) : null;
                if (rdgPool != null)
                {
                    List<int> done = null;
                    foreach (int idx in clientRoadDirtActive)
                    {
                        if (idx >= 0 && idx < rdgPool.Length && rdgPool[idx] != null &&
                            (!rdgPool[idx].gameObject.activeSelf || rdgPool[idx].IsClear() || rdgPool[idx].GetOpacity() < 0.02f))
                        {
                            if (done == null) done = new List<int>();
                            done.Add(idx);
                        }
                    }
                    if (done != null)
                    {
                        for (int i = 0; i < done.Count; i++)
                        {
                            clientRoadDirtActive.Remove(done[i]);
                            client.Send(Protocol.RoadEventAction(3, (ushort)done[i]));
                        }
                    }
                }
            }
        }

        private static void WriteVector3(BinaryWriter w, Vector3 v)
        {
            w.Write(v.x);
            w.Write(v.y);
            w.Write(v.z);
        }

        private static Vector3 ReadVector3(BinaryReader r)
        {
            return new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        }

        private static void WriteRoughnessData(BinaryWriter w, TrackRoughnessObjData d)
        {
            w.Write(d.line_enabled);
            w.Write(d.objNum);
            w.Write(d.pointStart);
            w.Write(d.pointEnd);
            WriteVector3(w, d.posStart);
            WriteVector3(w, d.posEnd);
            w.Write(d.sqrDist);
            WriteVector3(w, d.pos);
            w.Write(d.distToSetLimit);
            w.Write(d.timer);
            w.Write(d.speedLimit);
            w.Write(d.sqrSpeedLimit);
            w.Write(d.pointsCountInLine);
            w.Write(d.roughnessLevel);
            w.Write(d.cluster);
            w.Write(d.clusterPoint);
            w.Write(d.fullyFound);
            w.Write(d.showOnMap);
            w.Write(d.grindStarted);
            w.Write(d.checkIfFullyFound_running);
            w.Write(d.checkAllRoughnessAreLower_running);
            w.Write(d.finderType);

            int pLen = d.points != null ? d.points.Length : 0;
            w.Write((ushort)pLen);
            for (int i = 0; i < pLen; i++)
            {
                WriteVector3(w, d.points[i]);
                WriteVector3(w, (d.pointsShifted != null && i < d.pointsShifted.Length) ? d.pointsShifted[i] : d.points[i]);
                w.Write(d.pointsFound != null && i < d.pointsFound.Length && d.pointsFound[i]);
                w.Write((d.pointsNoise != null && i < d.pointsNoise.Length) ? d.pointsNoise[i] : 0f);
            }
        }

        private static TrackRoughnessObjData ReadRoughnessData(BinaryReader r)
        {
            TrackRoughnessObjData d = new TrackRoughnessObjData();
            d.line_enabled = r.ReadBoolean();
            d.objNum = r.ReadInt32();
            d.pointStart = r.ReadInt32();
            d.pointEnd = r.ReadInt32();
            d.posStart = ReadVector3(r);
            d.posEnd = ReadVector3(r);
            d.sqrDist = r.ReadSingle();
            d.pos = ReadVector3(r);
            d.distToSetLimit = r.ReadSingle();
            d.timer = r.ReadSingle();
            d.speedLimit = r.ReadInt32();
            d.sqrSpeedLimit = r.ReadSingle();
            d.pointsCountInLine = r.ReadInt32();
            d.roughnessLevel = r.ReadSingle();
            d.cluster = r.ReadInt32();
            d.clusterPoint = r.ReadInt32();
            d.fullyFound = r.ReadBoolean();
            d.showOnMap = r.ReadBoolean();
            d.grindStarted = r.ReadBoolean();
            d.checkIfFullyFound_running = r.ReadBoolean();
            d.checkAllRoughnessAreLower_running = r.ReadBoolean();
            d.finderType = r.ReadInt32();

            int pLen = r.ReadUInt16();
            d.points = new Vector3[pLen];
            d.pointsShifted = new Vector3[pLen];
            d.pointsFound = new bool[pLen];
            d.pointsNoise = new float[pLen];
            for (int i = 0; i < pLen; i++)
            {
                d.points[i] = ReadVector3(r);
                d.pointsShifted[i] = ReadVector3(r);
                d.pointsFound[i] = r.ReadBoolean();
                d.pointsNoise[i] = r.ReadSingle();
            }
            return d;
        }

        private void HandleRoadEventActionOnHost(byte kind, ushort idx)
        {
            if (Mode != LanMode.Host) return;
            switch (kind)
            {
                case 4:
                    if (OverheadWireDamage.OWD != null && OverheadWireDamage.OWD.GetOverheadWireDamageState(idx))
                    {
                        OverheadWireDamage.OWD.RemoveOverheadWireDamage(idx, false);
                        SyncRoadEventsHost(true);
                    }
                    break;
                case 0:
                {
                    TrackDamage td = TrackDamage.TD;
                    TrackDamageObj[] tdPool = (td != null && TdPoolField != null) ? (TdPoolField.GetValue(td) as TrackDamageObj[]) : null;
                    if (td != null && tdPool != null && idx < tdPool.Length && tdPool[idx] != null && tdPool[idx].gameObject.activeSelf)
                    {
                        if (TdSetTrackDamageMethod != null)
                        {
                            try
                            {
                                td.StartCoroutine((System.Collections.IEnumerator)TdSetTrackDamageMethod.Invoke(td, new object[] { (int)idx, tdPool[idx].point, tdPool[idx].pos, -1, tdPool[idx].distToSetLimit }));
                            }
                            catch { tdPool[idx].gameObject.SetActive(false); }
                        }
                        else
                        {
                            tdPool[idx].gameObject.SetActive(false);
                        }
                        SyncRoadEventsHost(true);
                    }
                    break;
                }
                case 2:
                {
                    Snowdrifts sd = Snowdrifts.SD;
                    Snowdrift[] sdPool = (sd != null && SdPoolField != null) ? (SdPoolField.GetValue(sd) as Snowdrift[]) : null;
                    if (sdPool != null && idx < sdPool.Length && sdPool[idx] != null)
                    {
                        try { sdPool[idx].CleanAllVertex(); } catch { }
                        sdPool[idx].gameObject.SetActive(false);
                        SyncRoadEventsHost(true);
                    }
                    break;
                }
                case 3:
                {
                    RailDirtGenerator rdg = RailDirtGenerator.RDG;
                    RailDirt[] rdgPool = (rdg != null && RdgPoolField != null) ? (RdgPoolField.GetValue(rdg) as RailDirt[]) : null;
                    if (rdgPool != null && idx < rdgPool.Length && rdgPool[idx] != null)
                    {
                        try { rdgPool[idx].DisableColliderAndMinimapRender(); } catch { }
                        rdgPool[idx].gameObject.SetActive(false);
                        SyncRoadEventsHost(true);
                    }
                    break;
                }
            }
        }

        private void ApplyTargetsSync(BinaryReader r)
        {
            int curTarget = r.ReadInt32();
            int len = r.ReadUInt16();
            controls ctrl = controls.CTRL;
            if (ctrl == null || ctrl.targets == null) return;

            for (int i = 0; i < len; i++)
            {
                int type = r.ReadInt32();
                if (type == -100)
                {
                    if (i < ctrl.targets.Length && ctrl.targets[i] != null) ctrl.targets[i].type = -100;
                    continue;
                }
                int station = r.ReadInt32();
                int path = r.ReadInt32();
                int dir = r.ReadInt32();
                float start = r.ReadSingle();
                float end = r.ReadSingle();
                string ts = r.ReadString();
                float ct = r.ReadSingle();
                float tl = r.ReadSingle();

                if (i < ctrl.targets.Length)
                {
                    if (ctrl.targets[i] == null)
                    {
                        ctrl.targets[i] = new Targets(type, station, path, start, end, null, ts, ct, tl, 0f, 0f, false, dir);
                    }
                    else
                    {
                        ctrl.targets[i].type = type;
                        ctrl.targets[i].station = station;
                        ctrl.targets[i].path = path;
                        ctrl.targets[i].direction = dir;
                        ctrl.targets[i].start = start;
                        ctrl.targets[i].end = end;
                        ctrl.targets[i].targetString = ts;
                        ctrl.targets[i].completeTime = ct;
                        ctrl.targets[i].timeLimit = tl;
                    }
                }
            }

            if (curTarget >= 0 && curTarget < ctrl.targets.Length)
            {
                ctrl.currentTarget = curTarget;
                if (PathAnalizer.PA != null && ctrl.targets[curTarget] != null)
                {
                    try { PathAnalizer.PA.displaytarget_by_num_queue(ctrl.targets[curTarget].type, curTarget, 1f); } catch { }
                }
            }
        }

        private System.Collections.IEnumerator InstantiateAndRestoreTrainCoroutine(
            TrainTransferData data,
            string nameTag,
            bool registerInAddedTrains,
            Action<GameObject, FreeTrain, MainTrain> onReady,
            bool freshStart = false)
        {
            controls ctrl = controls.CTRL;
            if (ctrl == null || ctrl.train == null) yield break;

            GameObject prefab = LoadTrainPrefabResource(data.SourceName);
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
            if (freshStart)
            {
                pendingClientTrain = go;
                // Both components must run Start before the native switch can copy wagon arrays.
                ft.base_train = mt.base_train = false;
                ft.start_speed = mt.start_speed = 0f;
                ft.enabled = mt.enabled = true;
            }
            int idBase = (LocalPlayerId >= 0 ? LocalPlayerId : 9) * 1000 + 14000 + seq;
            go.name = data.SourceName + nameTag + seq;

            ft.randomizeOrderAtStart = false;
            ft.allow_random_wagon_reverse = false;
            ft.start_cur = data.Cur;
            ft.start_increment = data.Increment;
            ft.texture_version = data.TextureVersion;
            if (!freshStart) ft.bornWagonCount = data.BornWagonCount;
            ft.train_id = idBase;
            ft.sourceName = data.SourceName;

            mt.start_cur = data.Cur;
            mt.start_increment = data.Increment;
            mt.texture_version = data.TextureVersion;
            mt.train_id = idBase;
            mt.mission_complete = 0;

            AudioManager am = AudioManagerField != null ? (AudioManagerField.GetValue(ctrl) as AudioManager) : null;
            if (am != null)
            {
                try { am.SetAddedMaintrainSounds(mt); } catch { }
            }

            bool hasMixedSources = false;
            if (data.WagonSourceNames != null)
            {
                for (int i = 0; i < data.WagonSourceNames.Length; i++)
                {
                    string ws = data.WagonSourceNames[i];
                    if (!string.IsNullOrEmpty(ws) && !string.Equals(ws, data.SourceName, StringComparison.Ordinal))
                    {
                        hasMixedSources = true;
                        break;
                    }
                }
            }

            int targetCount = (data.BornWagonCount > 0 && ft.wagon != null) ? Mathf.Min(data.BornWagonCount, ft.wagon.Length) : 0;
            if (targetCount > 0 && go.transform.childCount > targetCount)
            {
                for (int i = go.transform.childCount - 1; i >= targetCount; i--)
                {
                    Transform excess = go.transform.GetChild(i);
                    excess.parent = null;
                    UnityEngine.Object.Destroy(excess.gameObject);
                }
                ft.Real_wagon_count = go.transform.childCount;
            }

            if (hasMixedSources && targetCount > 0 && ft.wagon != null && ft.wagon_tc != null)
            {
                Transform templateChild = go.transform.childCount > 0 ? go.transform.GetChild(0) : null;
                for (int i = 1; i < targetCount; i++)
                {
                    if (i >= go.transform.childCount && templateChild != null)
                    {
                        string wSrc = (data.WagonSourceNames != null && i < data.WagonSourceNames.Length)
                            ? data.WagonSourceNames[i]
                            : "";
                        GameObject wPrefab = (!string.IsNullOrEmpty(wSrc) && !string.Equals(wSrc, data.SourceName, StringComparison.Ordinal))
                            ? LoadTrainPrefabResource(wSrc)
                            : null;
                        Transform srcChild = (wPrefab != null && wPrefab.transform.childCount > 0 && wPrefab.transform.GetChild(0).GetComponent<Rigidbody>() != null)
                            ? wPrefab.transform.GetChild(0)
                            : templateChild;
                        Transform addedChild = UnityEngine.Object.Instantiate(srcChild);
                        addedChild.parent = go.transform;
                        addedChild.name = srcChild.name + "_" + i;
                        addedChild.gameObject.SetActive(true);
                    }
                    else if (i < go.transform.childCount)
                    {
                        string wSrc = (data.WagonSourceNames != null && i < data.WagonSourceNames.Length)
                            ? data.WagonSourceNames[i]
                            : "";
                        if (!string.IsNullOrEmpty(wSrc) && !string.Equals(wSrc, data.SourceName, StringComparison.Ordinal))
                        {
                            GameObject wPrefab = LoadTrainPrefabResource(wSrc);
                            if (wPrefab != null && wPrefab.transform.childCount > 0 && wPrefab.transform.GetChild(0).GetComponent<Rigidbody>() != null)
                            {
                                Transform oldChild = go.transform.GetChild(i);
                                Transform replacedChild = UnityEngine.Object.Instantiate(wPrefab.transform.GetChild(0));
                                replacedChild.parent = go.transform;
                                replacedChild.SetSiblingIndex(i);
                                replacedChild.name = wPrefab.transform.GetChild(0).name + "_" + i;
                                replacedChild.gameObject.SetActive(true);
                                oldChild.parent = null;
                                UnityEngine.Object.Destroy(oldChild.gameObject);
                            }
                        }
                    }
                }
                int finalCount = Mathf.Min(go.transform.childCount, ft.wagon.Length);
                ft.Real_wagon_count = finalCount;
                for (int j = 0; j < finalCount; j++)
                {
                    Rigidbody wrb = go.transform.GetChild(j).GetComponentInChildren<Rigidbody>();
                    ft.wagon[j] = wrb;
                    TrainCollisionMain wtc = wrb != null ? wrb.GetComponent<TrainCollisionMain>() : null;
                    ft.wagon_tc[j] = wtc;
                    if (wtc != null)
                    {
                        wtc.ft = ft;
                        if (wtc.is_mt_train) wtc.mt_this_train = mt;
                    }
                }
            }

            if (ft.bornWagonCount > 1 && ft.Real_wagon_count < ft.bornWagonCount)
            {
                ft.Add_Wagons();
            }
            ft.set_wagons_ids();

            int firstPositiveWTex = data.TextureVersion > 0 ? data.TextureVersion : 0;
            if (data.WagonTextureVersions != null)
            {
                for (int i = 0; i < data.WagonTextureVersions.Length; i++)
                {
                    if (data.WagonTextureVersions[i] > 0)
                    {
                        firstPositiveWTex = data.WagonTextureVersions[i];
                        break;
                    }
                }
            }
            if (ft.texture_version <= 0 && firstPositiveWTex > 0)
            {
                ft.texture_version = firstPositiveWTex;
                mt.texture_version = firstPositiveWTex;
            }

            if (ft.wagon != null)
            {
                int wMetaCount = Mathf.Min(ft.Real_wagon_count, ft.wagon.Length);
                for (int i = 0; i < wMetaCount; i++)
                {
                    Rigidbody wrb = ft.wagon[i];
                    if (wrb == null) continue;
                    TrainCollisionMain wtc = (ft.wagon_tc != null && i < ft.wagon_tc.Length) ? ft.wagon_tc[i] : wrb.GetComponent<TrainCollisionMain>();
                    string wSrc = (data.WagonSourceNames != null && i < data.WagonSourceNames.Length && !string.IsNullOrEmpty(data.WagonSourceNames[i]))
                        ? data.WagonSourceNames[i]
                        : data.SourceName;
                    if (!string.IsNullOrEmpty(wSrc)) knownWagonSource[wrb] = wSrc;
                    int wTex = (data.WagonTextureVersions != null && i < data.WagonTextureVersions.Length && data.WagonTextureVersions[i] >= 0)
                        ? data.WagonTextureVersions[i]
                        : (data.TextureVersion >= 0 ? data.TextureVersion : 0);
                    if (wTex > 0) knownWagonTexVersion[wrb] = wTex;
                    if (wtc != null && (firstPositiveWTex > 0 || wTex != data.TextureVersion))
                    {
                        wtc.force_texture_version = wTex;
                    }
                }
            }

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

            if (!freshStart && ft.wagon_tc != null)
            {
                int tcClearCount = Mathf.Min(ft.Real_wagon_count, ft.wagon_tc.Length);
                for (int i = 0; i < tcClearCount; i++)
                {
                    if (ft.wagon_tc[i] != null) ft.wagon_tc[i].reversed_at_start = false;
                }
            }

            // Let Awake/Start initialize wagon arrays & textures cleanly.
            int generation = worldGeneration;
            yield return null;

            if (generation != worldGeneration || ft == null || mt == null || ctrl == null || ctrl.train == null)
            {
                DiscardPendingTrain(go);
                yield break;
            }

            if (!hasMixedSources && data.Reversed && !ft.reversed)
            {
                try { ft.reverse(); } catch { }
            }

            ft.cur = data.Cur;
            ft.increment = data.Increment;
            ft.pos = data.Pos;
            ft.pos_for_reverse = data.PosForReverse;
            ft.reversed = data.Reversed;
            if (freshStart)
            {
                // Use this prefab's own axle distances and rebuild the track behind its new spawn.
                ft.speed = ft.calc_speed = 0f;
                ft.reinit_passed_points();
                ft.setpos();
                ft.occupy_all_points();
                onReady?.Invoke(go, ft, mt);
                yield break;
            }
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
                    if (data.WagonCargo != null && i < data.WagonCargo.Length && tc.transform.childCount > 0)
                        ApplyCargo(tc.transform.GetChild(0), data.WagonCargo[i]);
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

        private static int AllocateTransferredAiId()
        {
            // Removing an earlier AI leaves gaps, so 200 + dictionary.Count can
            // duplicate a live train's track owner. Include inactive pooled trains.
            var used = new HashSet<int>();
            foreach (var train in UnityEngine.Object.FindObjectsOfType<DummyTrain>(true))
                if (train != null) used.Add(train.train_id);
            foreach (var train in UnityEngine.Object.FindObjectsOfType<FreeTrain>(true))
                if (train != null) used.Add(train.train_id);
            foreach (var train in UnityEngine.Object.FindObjectsOfType<MainTrain>(true))
                if (train != null) used.Add(train.train_id);
            var pa = PathAnalizer.PA;
            if (pa != null) used.Add(pa.blocker_id);
            int id = 200;
            while (used.Contains(id)) id++;
            return id;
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
                int trainId = AllocateTransferredAiId();
                DummyTrain dummy = new GameObject(aiKey).AddComponent<DummyTrain>();
                dummy.train_id = trainId;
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

                mt.enabled = false;
                mt.train_disabled = false;
                mt.freetrain = ft;
                mt.freetrainMirror = ft;
                ft.enabled = true;
                ft.allow_train_switch = true;
                ft.maintrainMirror = mt;

                if (oldTrain.switch_train(ft, ""))
                {
                    if (oldTrain.raildirtclean_train) oldTrain.EnableRailCleaner(false);
                    FinishTrainSwitch(ctrl, oldTrain, mt);
                    SetStatus("Вы пересели на состав: " + data.SourceName);
                }
            });
        }

        private void FinishTrainSwitch(controls ctrl, MainTrain oldTrain, MainTrain mt)
        {
            ctrl.train = mt;
            if (!ownedTrains.Contains(mt) && ownedTrains.Count < 16)
            {
                ownedTrains.Add(mt);
            }

            mt.set_shock_after_switch();
            mt.SetParamsAtSwitch();
            if (SwitchMainEverywhereMethod != null)
            {
                try { SwitchMainEverywhereMethod.Invoke(ctrl, null); } catch { }
            }
            NotifyLocalTrainSwitched(oldTrain, mt);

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
                try { MinimapMethod.Invoke(ctrl, new object[] { false, false }); } catch { }
            }
            if (!LanPatches.IsGamePaused(ctrl))
            {
                Time.timeScale = 1f;
                AudioListener.pause = false;
            }

            if (mt.headlight_status) mt.TurnOnLights();
            if (CruiseControlEnabledField != null)
            {
                try { CruiseControlEnabledField.SetValue(ctrl, false); } catch { }
            }
        }

        // ------------------------------------------------------------------ Horn sync

        public void NotifyLocalHorn(byte hornType)
        {
            if (!IsConnected || !levelReady) return;
            controls ctrl = controls.CTRL;
            if (!Reconnecting && ctrl != null && !LanPatches.IsGamePaused(ctrl) && Time.timeScale < 0.99f)
            {
                Time.timeScale = 1f;
                AudioListener.pause = false;
            }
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

        public float GetNearestGhostTrackDistance(MainTrain local)
        {
            if (ghosts == null || local == null) return 1000f;
            return ghosts.GetNearestGhostDistanceAlongTrack(local, PathAnalizer.PA, 1000f);
        }

        internal static void ClearTrainIdFromPathAnalizer(PathAnalizer pa, int trainId, bool includeMain = false)
        {
            if (pa == null || trainId < 0 || trainId == pa.blocker_id || (trainId == 0 && !includeMain)) return;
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

        private void AddChat(int playerId, string sender, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Chat.Add(new LanChatLine
            {
                PlayerId = playerId,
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
            if (mode != LoadSceneMode.Single) return;
            if (ghosts != null) ghosts.Clear();
            if (aiSync != null) aiSync.Clear();
            ResetLevelTracking();
            LanPatches.ClearSwitchTracking();
            levelReady = false;
            readySent = false;
            readyAt = 0f;
            sceneLoadedAt = Time.realtimeSinceStartup;

            if (Mode == LanMode.None) return;
            if (sessionLevel != null && scene.name != sessionLevel)
            {
                StopSession("Игровой уровень закрыт — сессия остановлена");
            }
            else if (Mode == LanMode.Host && server != null && sessionLevel != null)
            {
                // A full reload of the same scene also invalidates pending save requests.
                ResetHostLoads();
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
