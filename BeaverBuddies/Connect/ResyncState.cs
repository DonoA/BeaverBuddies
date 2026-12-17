using System;

namespace BeaverBuddies.Connect
{
    /// <summary>
    /// Session state for an in-session resync, which must survive the scene
    /// reload (singletons are recreated on load, so this is static).
    ///
    /// Resync protocol:
    /// 1. A client detects a desync, stops playing world events
    ///    (ReplayService.AwaitingResync) and sends a ClientDesyncedEvent.
    /// 2. The host (paused) saves, sends the save in a ResyncLoadEvent, and
    ///    reloads it, holding ticks until every client acknowledges.
    /// 3. Each client reloads the same save with the same seed (exactly like
    ///    the initial join) and sends a ClientResyncedEvent once loaded.
    /// 4. When all acknowledgements arrive the host resumes ticking.
    /// </summary>
    public static class ResyncState
    {
        /// <summary>Host: clients that still need to acknowledge the reload.</summary>
        public static int PendingClientAcks { get; set; } = 0;

        /// <summary>Host: a resync has been started and not finished.</summary>
        public static bool HostResyncInProgress { get; set; } = false;

        /// <summary>Client: the current load is a resync; ack once loaded.</summary>
        public static bool ClientLoadingResync { get; set; } = false;

        /// <summary>Number of resync reloads this session (0 = original load).</summary>
        public static int Epoch { get; private set; } = 0;

        /// <summary>Raised on both host and client when a resync reload begins.</summary>
        public static event Action<int> OnResyncLoad;

        public static void BeginResyncLoad()
        {
            Epoch++;
            Plugin.Log($"Resync: starting reload (epoch {Epoch})");
            OnResyncLoad?.Invoke(Epoch);
        }

        public static void Reset()
        {
            PendingClientAcks = 0;
            HostResyncInProgress = false;
            ClientLoadingResync = false;
            Epoch = 0;
        }
    }
}
