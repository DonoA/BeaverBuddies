using System;
using System.Globalization;

namespace BeaverBuddies.Autotest
{
    public enum AutotestRole
    {
        Host,
        Client,
    }

    /// <summary>
    /// Command-line options for unattended test runs. Autotest mode is only
    /// active when the game is launched with -bbAutotest; otherwise every
    /// property here is inert and the mod behaves normally.
    ///
    /// Example (host):
    ///   Timberborn.exe -feature-NoSteam -bbAutotest -bbRole host
    ///     -bbSettlement BBAutotest -bbSave scenario -bbTicks 300
    ///     -bbOut C:\results -bbPort 25599 -bbClients 1
    /// </summary>
    public static class AutotestArgs
    {
        private static readonly string[] args = Environment.GetCommandLineArgs();

        public static bool Enabled { get; } = Has("bbAutotest");

        public static AutotestRole Role { get; } =
            string.Equals(GetString("bbRole", "host"), "client", StringComparison.OrdinalIgnoreCase)
                ? AutotestRole.Client
                : AutotestRole.Host;

        public static string RoleName => Role == AutotestRole.Host ? "host" : "client";

        /// <summary>Settlement (save folder) name, used by the host.</summary>
        public static string Settlement { get; } = GetString("bbSettlement", "BBAutotest");

        /// <summary>Save file name without extension, used by the host.</summary>
        public static string Save { get; } = GetString("bbSave", "scenario");

        /// <summary>Number of ticks to run before writing results and quitting.</summary>
        public static int Ticks { get; } = GetInt("bbTicks", 300);

        /// <summary>Game speed the host sets once loaded.</summary>
        public static float Speed { get; } = GetFloat("bbSpeed", 3);

        /// <summary>Number of clients the host waits for before loading.</summary>
        public static int Clients { get; } = GetInt("bbClients", 1);

        /// <summary>Port override for both host and client.</summary>
        public static int? Port { get; } = Has("bbPort") ? GetInt("bbPort", 25565) : (int?)null;

        /// <summary>Wall-clock seconds before the run is abandoned as a timeout.</summary>
        public static int TimeoutSeconds { get; } = GetInt("bbTimeout", 600);

        /// <summary>Directory results are written to.</summary>
        public static string OutDir { get; } = GetString("bbOut", null);

        /// <summary>
        /// Scenario JSON file with triggers (see Scenario / AutotestTriggers).
        /// Test behaviour belongs in scenario triggers, not new flags.
        /// </summary>
        public static string ScenarioPath { get; } = GetString("bbScenario", null);

        /// <summary>Turn on desync tracing (Settings.TemporarilyDebug) for the run.</summary>
        public static bool Trace { get; } = Has("bbTrace");

        private static int IndexOf(string key) => Array.IndexOf(args, "-" + key);

        private static bool Has(string key) => IndexOf(key) >= 0;

        private static string GetString(string key, string fallback)
        {
            int i = IndexOf(key);
            if (i < 0 || i + 1 >= args.Length) return fallback;
            return args[i + 1];
        }

        private static int GetInt(string key, int fallback)
        {
            return int.TryParse(GetString(key, null), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;
        }

        private static float GetFloat(string key, float fallback)
        {
            return float.TryParse(GetString(key, null), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;
        }
    }
}
