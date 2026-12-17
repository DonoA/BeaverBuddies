using BeaverBuddies.Connect;
using BeaverBuddies.IO;
using System;
using Timberborn.SingletonSystem;
using Timberborn.TimeSystem;
using UnityEngine;

namespace BeaverBuddies.Autotest
{
    /// <summary>
    /// Runs an autotest session once the co-op game has loaded:
    /// the host unpauses at AutotestArgs.Speed (which is replicated to
    /// clients as a normal SpeedSetEvent), every tick's determinism hashes
    /// are recorded, scenario triggers fire at checkpoints, and once
    /// AutotestArgs.Ticks is reached (or a desync, or a timeout) the results
    /// are written and the game quits.
    /// A new instance is created for every load, including resync reloads.
    /// Only bound when the game is launched with -bbAutotest.
    /// </summary>
    public class AutotestGameService : IUpdatableSingleton
    {
        // After the host finishes, keep it alive briefly so clients can
        // receive the final ticks, quitting early once they disconnect.
        private const float HostLingerSeconds = 30f;
        private const float UnpauseDelaySeconds = 2f;

        // Static: desync events arrive during replay (and may arrive twice:
        // locally and echoed by the host); handle once per epoch.
        private static int lastDesyncEpoch = -1;
        private static string desyncDetail = null;

        private readonly ReplayService _replayService;
        private readonly SpeedManager _speedManager;

        private float loadedTime = -1;
        private bool unpaused = false;
        private float hostDoneTime = -1;

        public AutotestGameService(ReplayService replayService, SpeedManager speedManager)
        {
            _replayService = replayService;
            _speedManager = speedManager;
        }

        /// <summary>Called by ReplayService at the end of each tick's IO.</summary>
        public static void OnTick(int tick, int orderHash, int moveHash, int s0)
        {
            if (!AutotestArgs.Enabled || AutotestResults.Finished) return;
            AutotestResults.RecordTick(tick, orderHash, moveHash, s0);
            AutotestTriggers.Raise(Checkpoints.Tick, tick, null);
        }

        /// <summary>Called when a ClientDesyncedEvent is replayed (on host or client).</summary>
        public static void NotifyDesync(string desyncID, string desyncTrace)
        {
            if (!AutotestArgs.Enabled) return;
            int epoch = ResyncState.Epoch;
            if (lastDesyncEpoch == epoch) return;
            lastDesyncEpoch = epoch;
            desyncDetail = $"epoch={epoch} desyncID={desyncID}\n{desyncTrace}";
            AutotestResults.RecordDesync();
            AutotestTriggers.Raise(Checkpoints.Desync, AutotestResults.LastTick, null);
        }

        public void UpdateSingleton()
        {
            if (AutotestResults.Finished)
            {
                UpdateHostLinger();
                return;
            }

            if (Time.realtimeSinceStartup > AutotestArgs.TimeoutSeconds)
            {
                AutotestResults.Finish("timeout", $"Timed out in game at tick {AutotestResults.LastTick} (epoch {ResyncState.Epoch})");
                AutotestResults.Quit(3);
                return;
            }

            if (desyncDetail != null && AutotestTriggers.Scenario.stopOnDesync)
            {
                AutotestResults.Finish("desync", desyncDetail);
                AutotestResults.Quit(2);
                return;
            }

            AutotestTriggers.RunPending(_replayService);
            if (AutotestResults.Finished) return;

            if (!ReplayService.IsLoaded) return;
            if (loadedTime < 0)
            {
                loadedTime = Time.realtimeSinceStartup;
                Plugin.Log($"[Autotest] Game loaded (epoch {ResyncState.Epoch})");
                if (AutotestArgs.Trace) Settings.TemporarilyDebug = true;
                AutotestTriggers.Raise(Checkpoints.GameLoaded, _replayService.TicksSinceLoad, _replayService);
            }

            if (AutotestArgs.Role == AutotestRole.Host && !unpaused &&
                Time.realtimeSinceStartup - loadedTime > UnpauseDelaySeconds)
            {
                unpaused = true;
                Plugin.Log($"[Autotest] Host setting speed {AutotestArgs.Speed}");
                // Not silent: goes through SpeedChangePatcher, so it's recorded
                // as a SpeedSetEvent and replayed on every client.
                _speedManager.ChangeSpeed(AutotestArgs.Speed);
            }

            if (_replayService.TicksSinceLoad >= AutotestArgs.Ticks)
            {
                AutotestResults.Finish("completed", $"Reached tick {_replayService.TicksSinceLoad} (epoch {ResyncState.Epoch})");
                if (AutotestArgs.Role == AutotestRole.Host)
                {
                    hostDoneTime = Time.realtimeSinceStartup;
                }
                else
                {
                    AutotestResults.Quit(0);
                }
            }
        }

        private void UpdateHostLinger()
        {
            if (hostDoneTime < 0) return;
            bool clientsGone = EventIO.Get() is ServerEventIO server &&
                server.NetBase != null &&
                server.NetBase.GetConnectedClients().Count == 0;
            if (clientsGone || Time.realtimeSinceStartup - hostDoneTime > HostLingerSeconds)
            {
                hostDoneTime = -1;
                AutotestResults.Quit(0);
            }
        }
    }
}
