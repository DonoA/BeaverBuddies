using BeaverBuddies.Connect;
using BeaverBuddies.IO;
using Newtonsoft.Json.Linq;
using System;
using Timberborn.GameSaveRepositorySystem;
using Timberborn.GameSceneLoading;
using Timberborn.SingletonSystem;
using UnityEngine;

namespace BeaverBuddies.TestAutomation
{
    /// <summary>
    /// BeaverBuddies' actions, checkpoints and samples for TimberbornAutomation
    /// scenarios (see tools/scenarios/README.md). Only active through
    /// AutomationBridge, i.e. with the automation mod and -automation.
    ///
    /// Actions:     bb.host, bb.connect, bb.resync, bb.trace
    /// Checkpoints: bb.loaded, bb.desync, bb.resyncStarted
    /// Counters:    bb.desyncs, bb.resyncs
    /// Series:      bb.hashes (order, move, s0 at the end of each tick's IO)
    /// </summary>
    public static class BeaverBuddiesAutomation
    {
        private const string Settlement = "Automation";
        private const string Save = "scenario";
        private const float ClientRetrySeconds = 2f;

        // A desync is reported locally and echoed by the host; count it once per resync epoch.
        private static int lastDesyncEpoch = -1;

        public static void Register()
        {
            ResyncState.OnResyncLoad += epoch =>
            {
                AutomationBridge.Increment("bb.resyncs");
                AutomationBridge.Raise("bb.resyncStarted");
            };

            // Host a co-op game: start the server, wait for "clients" clients,
            // then load the save. Args: settlement, save, clients (1), port.
            AutomationBridge.RegisterAction("bb.host", json =>
            {
                JObject args = JObject.Parse(json);
                var menu = AutomationMenuServices.Current ?? throw new Exception("bb.host only works in the main menu");
                SetPort(args);
                int clients = args.Value<int?>("clients") ?? 1;
                SaveReference save = FindSave(menu.SaveRepository,
                    args.Value<string>("settlement") ?? Settlement, args.Value<string>("save") ?? Save);
                byte[] bytes = ServerHostingUtils.GetMapBtyes(menu.SaveRepository, save);

                var server = new ServerEventIO();
                EventIO.Set(server);
                server.Start(bytes);
                if (server.NetBase == null) throw new Exception("Server failed to start (see log above)");
                // Scenarios wait for this line before starting clients.
                Debug.Log($"[BeaverBuddies] Host listening on port {Settings.Port}");

                return () =>
                {
                    if (server.NetBase.GetConnectedClients().Count < clients) return false;
                    Plugin.Log($"[Automation] {clients} client(s) connected; loading {save.SaveName}");
                    // Same order as ServerHostingUtils.LoadAndHost: seed, then load.
                    DeterminismService.InitGameStartState(bytes);
                    menu.SceneLoader.StartSaveGame(save);
                    return true;
                };
            });

            // Join a co-op game, retrying until the host is listening.
            // The normal client flow then loads the map. Args: address, port.
            AutomationBridge.RegisterAction("bb.connect", json =>
            {
                JObject args = JObject.Parse(json);
                var menu = AutomationMenuServices.Current ?? throw new Exception("bb.connect only works in the main menu");
                SetPort(args);
                string address = $"{args.Value<string>("address") ?? "127.0.0.1"}:{Settings.Port}";
                float nextAttempt = 0;
                return () =>
                {
                    if (EventIO.Get() is ClientEventIO client && client.NetBase != null) return true;
                    if (Time.realtimeSinceStartup < nextAttempt) return false;
                    nextAttempt = Time.realtimeSinceStartup + ClientRetrySeconds;
                    Plugin.Log($"[Automation] Connecting to {address}");
                    menu.ConnectionService.TryToConnect(address);
                    return false;
                };
            });

            // Host: resync all clients, as the "Resync All Clients" button does.
            AutomationBridge.RegisterAction("bb.resync", json =>
            {
                var replayService = SingletonManager.GetSingleton<ReplayService>()
                    ?? throw new Exception("bb.resync needs a loaded co-op game");
                replayService.GetSingleton<RehostingService>().ResyncAllClients(replayService);
                return null;
            });

            // Turn on desync tracing for this session.
            AutomationBridge.RegisterAction("bb.trace", json =>
            {
                Settings.TemporarilyDebug = true;
                return null;
            });
        }

        /// <summary>Called when a co-op game has loaded and is ready to play.</summary>
        public static void OnLoaded()
        {
            AutomationBridge.Raise("bb.loaded");
        }

        /// <summary>Called by ReplayService at the end of each tick's IO.</summary>
        public static void OnTick(int tick, int orderHash, int moveHash, int s0)
        {
            if (!AutomationBridge.Enabled) return;
            AutomationBridge.Sample("bb.hashes", tick, new
            {
                order = orderHash.ToString("X8"),
                move = moveHash.ToString("X8"),
                s0 = s0.ToString("X8"),
            });
        }

        /// <summary>Called when a ClientDesyncedEvent is replayed (on host or client).</summary>
        public static void NotifyDesync(string desyncID)
        {
            if (!AutomationBridge.Enabled) return;
            if (lastDesyncEpoch == ResyncState.Epoch) return;
            lastDesyncEpoch = ResyncState.Epoch;
            Plugin.Log($"[Automation] Desync {desyncID} (resync epoch {ResyncState.Epoch})");
            AutomationBridge.Increment("bb.desyncs");
            AutomationBridge.Raise("bb.desync");
        }

        private static void SetPort(JObject args)
        {
            int? port = args.Value<int?>("port");
            if (port.HasValue) Settings.PortOverride = port;
        }

        private static SaveReference FindSave(GameSaveRepository repository, string settlement, string save)
        {
            var settlementRef = new SettlementReference(settlement, repository.DefaultSaveDirectory);
            foreach (SaveReference s in repository.GetSaves(settlementRef))
            {
                if (s.SaveName == save) return s;
            }
            throw new Exception($"Save not found: {settlement}/{save}");
        }
    }

    /// <summary>Main-menu services the automation actions need. Bound only when automation is on.</summary>
    public class AutomationMenuServices : ILoadableSingleton
    {
        public static AutomationMenuServices Current { get; private set; }

        public GameSaveRepository SaveRepository { get; }
        public GameSceneLoader SceneLoader { get; }
        public ClientConnectionService ConnectionService { get; }

        public AutomationMenuServices(GameSaveRepository saveRepository, GameSceneLoader sceneLoader,
            ClientConnectionService connectionService)
        {
            SaveRepository = saveRepository;
            SceneLoader = sceneLoader;
            ConnectionService = connectionService;
            Current = this;
        }

        public void Load() { }
    }
}
