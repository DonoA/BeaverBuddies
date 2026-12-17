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
    /// are recorded, and once AutotestArgs.Ticks is reached (or a desync,
    /// or a timeout) the results are written and the game quits.
    /// Only bound when the game is launched with -bbAutotest.
    /// </summary>
    public class AutotestGameService : IUpdatableSingleton
    {
        // After the host finishes, keep it alive briefly so clients can
        // receive the final ticks, quitting early once they disconnect.
        private const float HostLingerSeconds = 30f;
        private const float UnpauseDelaySeconds = 2f;

        private static string pendingDesync = null;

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

            if (AutotestArgs.Role == AutotestRole.Client && tick == AutotestArgs.InjectDesyncAtTick)
            {
                Plugin.LogWarning($"[Autotest] Injecting desync at tick {tick}");
                _ = UnityEngine.Random.value;
            }
        }

        /// <summary>Called when a ClientDesyncedEvent is replayed (on host or client).</summary>
        public static void NotifyDesync(string desyncID, string desyncTrace)
        {
            if (!AutotestArgs.Enabled) return;
            pendingDesync = $"desyncID={desyncID}\n{desyncTrace}";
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
                AutotestResults.Finish("timeout", $"Timed out in game at tick {AutotestResults.LastTick}");
                AutotestResults.Quit(3);
                return;
            }

            if (pendingDesync != null || _replayService.IsDesynced)
            {
                AutotestResults.Finish("desync", pendingDesync ?? "ReplayService reported desync");
                AutotestResults.Quit(2);
                return;
            }

            if (!ReplayService.IsLoaded) return;
            if (loadedTime < 0)
            {
                loadedTime = Time.realtimeSinceStartup;
                Plugin.Log("[Autotest] Game loaded");
                if (AutotestArgs.Trace) Settings.TemporarilyDebug = true;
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
                AutotestResults.Finish("completed", $"Reached tick {_replayService.TicksSinceLoad}");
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
