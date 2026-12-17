using BeaverBuddies.Connect;
using BeaverBuddies.IO;
using System;
using Timberborn.GameSaveRepositorySystem;
using Timberborn.GameSceneLoading;
using Timberborn.SingletonSystem;
using UnityEngine;

namespace BeaverBuddies.Autotest
{
    /// <summary>
    /// Drives the main menu during an autotest run, with no user input:
    /// - Host: starts a co-op server with the configured save, waits for
    ///   the expected number of clients, then loads the save.
    /// - Client: connects to the host on localhost (retrying until the host
    ///   is listening); the normal client flow then loads the received map.
    /// Only bound when the game is launched with -bbAutotest.
    /// </summary>
    public class AutotestMainMenuService : IUpdatableSingleton
    {
        // Static: the main menu can be re-entered (e.g. after a failed load),
        // and we must only ever start one session per process.
        private static bool started = false;

        private const float StartDelaySeconds = 2f;
        private const float ClientRetrySeconds = 2f;

        private readonly GameSceneLoader _gameSceneLoader;
        private readonly GameSaveRepository _gameSaveRepository;
        private readonly ClientConnectionService _clientConnectionService;

        private float firstUpdateTime = -1;
        private bool raisedMainMenu = false;
        private float nextClientAttempt = 0;
        private ServerEventIO serverIO;
        private SaveReference hostSave;
        private byte[] hostSaveBytes;
        private bool hostLoading = false;

        public AutotestMainMenuService(
            GameSceneLoader gameSceneLoader,
            GameSaveRepository gameSaveRepository,
            ClientConnectionService clientConnectionService)
        {
            _gameSceneLoader = gameSceneLoader;
            _gameSaveRepository = gameSaveRepository;
            _clientConnectionService = clientConnectionService;
        }

        public void UpdateSingleton()
        {
            if (AutotestResults.Finished) return;

            if (Time.realtimeSinceStartup > AutotestArgs.TimeoutSeconds)
            {
                AutotestResults.Finish("timeout", "Timed out in main menu " +
                    (AutotestArgs.Role == AutotestRole.Host ? "waiting for clients" : "waiting to connect"));
                AutotestResults.Quit(3);
                return;
            }

            // Give the main menu a moment to finish initializing.
            if (firstUpdateTime < 0) firstUpdateTime = Time.realtimeSinceStartup;
            if (Time.realtimeSinceStartup - firstUpdateTime < StartDelaySeconds) return;

            if (!raisedMainMenu)
            {
                raisedMainMenu = true;
                AutotestTriggers.Raise(Checkpoints.MainMenu, 0, null);
            }
            AutotestTriggers.RunPending(null);
            if (AutotestResults.Finished) return;

            try
            {
                if (AutotestArgs.Role == AutotestRole.Host) UpdateHost();
                else UpdateClient();
            }
            catch (Exception e)
            {
                Plugin.LogError($"[Autotest] Main menu failure: {e}");
                AutotestResults.Finish("error", e.ToString());
                AutotestResults.Quit(4);
            }
        }

        private void UpdateHost()
        {
            if (!started)
            {
                started = true;
                // Let the client instance start on this machine.
                SingleInstanceReleaser.Release(name =>
                    name.IndexOf("SingleInstanceMutex", StringComparison.OrdinalIgnoreCase) >= 0);
                hostSave = FindSave();
                hostSaveBytes = ServerHostingUtils.GetMapBtyes(_gameSaveRepository, hostSave);
                Plugin.Log($"[Autotest] Hosting {AutotestArgs.Settlement}/{AutotestArgs.Save} ({hostSaveBytes.Length} bytes)");

                serverIO = new ServerEventIO();
                EventIO.Set(serverIO);
                serverIO.Start(hostSaveBytes);
                if (serverIO.NetBase == null)
                {
                    throw new Exception("Server failed to start (see log above)");
                }
                // The test script waits for this exact line before launching clients.
                Plugin.Log($"[Autotest] Host listening on port {Settings.Port}");
                return;
            }

            if (hostLoading || serverIO == null) return;

            int connected = serverIO.NetBase.GetConnectedClients().Count;
            if (connected < AutotestArgs.Clients) return;

            Plugin.Log($"[Autotest] {connected} client(s) connected; loading save");
            hostLoading = true;
            // Same order as ServerHostingUtils.LoadAndHost: seed, then load.
            DeterminismService.InitGameStartState(hostSaveBytes);
            _gameSceneLoader.StartSaveGame(hostSave);
        }

        private SaveReference FindSave()
        {
            var settlement = new SettlementReference(AutotestArgs.Settlement, _gameSaveRepository.DefaultSaveDirectory);
            foreach (SaveReference save in _gameSaveRepository.GetSaves(settlement))
            {
                if (save.SaveName == AutotestArgs.Save)
                {
                    return save;
                }
            }
            throw new Exception($"Save not found: {AutotestArgs.Settlement}/{AutotestArgs.Save}");
        }

        private void UpdateClient()
        {
            // Connected (or connecting) successfully: the normal client flow
            // loads the map when the host sends it.
            if (EventIO.Get() is ClientEventIO client && client.NetBase != null) return;

            if (Time.realtimeSinceStartup < nextClientAttempt) return;
            nextClientAttempt = Time.realtimeSinceStartup + ClientRetrySeconds;

            started = true;
            string address = $"127.0.0.1:{Settings.Port}";
            Plugin.Log($"[Autotest] Client connecting to {address}");
            _clientConnectionService.TryToConnect(address);
        }
    }
}
