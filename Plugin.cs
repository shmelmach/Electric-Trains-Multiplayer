using System;
using BepInEx;
using BepInEx.Configuration;
using ElectricTrainsLan.Net;
using HarmonyLib;
using UnityEngine;

namespace ElectricTrainsLan
{
    [BepInPlugin(Guid, "Electric Trains LAN", Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.electrictrains.lan";
        public const string Name = "Electric Trains LAN";
        public const string Version = "0.12.0";

        internal static Plugin Instance;

        internal static ConfigEntry<int> Port;
        internal static ConfigEntry<string> PlayerName;
        internal static ConfigEntry<int> MaxPlayers;
        internal static ConfigEntry<int> SnapshotRate;
        internal static ConfigEntry<float> InterpolationDelay;
        internal static ConfigEntry<bool> ShowNameTags;
        internal static ConfigEntry<bool> DisableRandomEvents;
        internal static ConfigEntry<bool> ManualMissions;
        internal static ConfigEntry<int> ShiftRecord;
        internal static ConfigEntry<bool> Verbose;

        private GameObject lanObject;
        private Harmony harmony;

        private void Awake()
        {
            Instance = this;
            ShiftRecord = Config.Bind("Game","ShiftRecord",0,"Рекорд Последней смены в секундах.");

            Port = Config.Bind("Network", "Port", 27055,
                "TCP порт для LAN-сессии.");
            PlayerName = Config.Bind("Network", "PlayerName",
                SafeDefaultName(), "Имя игрока в LAN.");
            MaxPlayers = Config.Bind("Network", "MaxPlayers", 4,
                new ConfigDescription("Максимум игроков в сессии, включая хоста.",
                    new AcceptableValueRange<int>(2, 8)));
            SnapshotRate = Config.Bind("Network", "SnapshotRate", 20,
                new ConfigDescription("Сколько раз в секунду отправлять позиции вагонов.",
                    new AcceptableValueRange<int>(5, 60)));
            InterpolationDelay = Config.Bind("Network", "InterpolationDelay", 0.12f,
                new ConfigDescription("Задержка интерполяции призраков, секунды.",
                    new AcceptableValueRange<float>(0f, 0.5f)));
            ShowNameTags = Config.Bind("Interface", "ShowNameTags", true,
                "Показывать имена игроков над чужими поездами.");
            DisableRandomEvents = Config.Bind("Game", "DisableRandomEvents", true,
                "Отключить новые случайные аварии, поломки и препятствия в комнате хоста.");
            ManualMissions = Config.Bind("Game", "ManualMissions", true,
                "Разрешить игрокам вручную запускать задания через J.");
            Verbose = Config.Bind("Diagnostics", "Verbose", false,
                "Подробный лог сетевых событий в LogOutput.log.");

            LanManager.LogAction = message => Logger.LogInfo(message);
            ConnectionHistory.Load();

            lanObject = new GameObject("ElectricTrainsLan");
            UnityEngine.Object.DontDestroyOnLoad(lanObject);

            LanManager manager = lanObject.AddComponent<LanManager>();
            manager.PlayerName = Protocol.SafeName(PlayerName.Value);
            manager.Port = Port.Value;
            manager.MaxPlayers = Mathf.Clamp(MaxPlayers.Value, 2, 8);
            manager.SnapshotRate = Mathf.Clamp(SnapshotRate.Value, 5, 60);
            manager.InterpolationDelay = Mathf.Clamp(InterpolationDelay.Value, 0f, 0.5f);
            manager.ShowNameTags = ShowNameTags.Value;
            manager.Verbose = Verbose.Value;
            manager.DisableRandomEvents = DisableRandomEvents.Value;

            lanObject.AddComponent<LanUI>();

            harmony = new Harmony(Guid);
            harmony.PatchAll();

            Logger.LogInfo(Name + " " + Version + " загружен. Мультиплеер доступен в главном меню.");
        }

        private void OnDestroy()
        {
            if (harmony != null)
            {
                harmony.UnpatchSelf();
                harmony = null;
            }
            if (lanObject != null)
            {
                UnityEngine.Object.Destroy(lanObject);
                lanObject = null;
            }
            if (Instance == this) Instance = null;
        }

        private static string SafeDefaultName()
        {
            return "Player";
        }
    }
}
