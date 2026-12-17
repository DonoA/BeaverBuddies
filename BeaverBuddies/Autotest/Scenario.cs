using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.IO;

namespace BeaverBuddies.Autotest
{
    /// <summary>
    /// A test scenario, loaded from the JSON file given with -bbScenario.
    /// The test script reads the run settings (save, ticks, speed, timeout,
    /// expect); the mod reads the triggers and stopOnDesync.
    /// See tools/scenarios/README.md for the format.
    /// </summary>
    public class Scenario
    {
        public string name;
        public string description;

        // Run settings (used by tools/autotest.ps1, passed as -bb* args)
        public string save;
        public int? ticks;
        public float? speed;
        public int? timeoutSec;

        /// <summary>
        /// If true (default), a desync ends the run with status "desync".
        /// Set false when triggers handle the desync (e.g. a resync).
        /// </summary>
        public bool stopOnDesync = true;

        /// <summary>Expected outcome, checked by the test script.</summary>
        public JObject expect;

        public List<Trigger> triggers = new List<Trigger>();

        public static Scenario Load(string path)
        {
            return JsonConvert.DeserializeObject<Scenario>(File.ReadAllText(path)) ?? new Scenario();
        }
    }

    /// <summary>
    /// Runs an action when a checkpoint is reached.
    /// </summary>
    public class Trigger
    {
        /// <summary>Checkpoint name (see Checkpoints).</summary>
        public string at;

        /// <summary>For the "tick" checkpoint: the tick to fire at.</summary>
        public int? tick;

        /// <summary>Optional: only fire in this epoch (0 = before any resync).</summary>
        public int? epoch;

        /// <summary>"host", "client" or "any" (default).</summary>
        public string role = "any";

        /// <summary>Action name (see AutotestTriggers for built-ins).</summary>
        public string action;

        /// <summary>Action-specific arguments.</summary>
        public JObject args = new JObject();

        /// <summary>How many times this trigger may fire; 0 = unlimited.</summary>
        public int times = 1;

        [JsonIgnore]
        public int fired = 0;

        public override string ToString()
        {
            string when = at == Checkpoints.Tick ? $"tick {tick}" : at;
            if (epoch.HasValue) when += $" (epoch {epoch})";
            return $"{when} -> {action} [{role}]";
        }
    }

    /// <summary>Checkpoint names raised by the mod.</summary>
    public static class Checkpoints
    {
        /// <summary>Main menu ready (before hosting/connecting).</summary>
        public const string MainMenu = "mainMenu";
        /// <summary>Co-op game loaded (fires again after each resync reload).</summary>
        public const string GameLoaded = "gameLoaded";
        /// <summary>End of a tick's IO; matched against Trigger.tick.</summary>
        public const string Tick = "tick";
        /// <summary>A desync was detected or reported.</summary>
        public const string Desync = "desync";
        /// <summary>A resync reload is starting.</summary>
        public const string ResyncStarted = "resyncStarted";
    }
}
