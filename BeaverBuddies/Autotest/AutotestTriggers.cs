using BeaverBuddies.Connect;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using Timberborn.TimeSystem;

namespace BeaverBuddies.Autotest
{
    /// <summary>What an action gets when it runs.</summary>
    public class TriggerContext
    {
        public Trigger Trigger;
        public string Checkpoint;
        public int Tick;
        public int Epoch;
        /// <summary>Null outside a loaded co-op game (e.g. mainMenu).</summary>
        public ReplayService ReplayService;
        public JObject Args => Trigger.args ?? new JObject();
    }

    /// <summary>
    /// Fires scenario triggers at checkpoints. The mod raises checkpoints
    /// (Raise); scenarios choose what happens at them; actions are looked
    /// up by name in a registry, so new test behaviour is a new registered
    /// action rather than a new command-line flag.
    ///
    /// Timing: actions for the "tick" checkpoint run immediately, at the
    /// tick boundary. All other actions are deferred to the next frame
    /// (RunPending), so they never run inside event replay.
    /// </summary>
    public static class AutotestTriggers
    {
        private static readonly Dictionary<string, Action<TriggerContext>> actions =
            new Dictionary<string, Action<TriggerContext>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Queue<TriggerContext> pending = new Queue<TriggerContext>();

        public static Scenario Scenario { get; private set; } = new Scenario();

        static AutotestTriggers()
        {
            RegisterBuiltInActions();
        }

        /// <summary>Registers (or replaces) a named action.</summary>
        public static void RegisterAction(string name, Action<TriggerContext> action)
        {
            actions[name] = action;
        }

        public static void Load(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            Scenario = Scenario.Load(path);
            foreach (var t in Scenario.triggers)
            {
                if (!actions.ContainsKey(t.action ?? ""))
                {
                    throw new Exception($"Scenario trigger '{t}': unknown action '{t.action}'. " +
                        $"Known: {string.Join(", ", actions.Keys)}");
                }
            }
            Plugin.Log($"[Autotest] Scenario '{Scenario.name}': {Scenario.triggers.Count} trigger(s)");
        }

        /// <summary>
        /// Raises a checkpoint. Matching triggers for this role run now (tick)
        /// or on the next frame (everything else).
        /// </summary>
        public static void Raise(string checkpoint, int tick, ReplayService replayService)
        {
            if (!AutotestArgs.Enabled) return;
            int epoch = ResyncState.Epoch;
            foreach (var trigger in Scenario.triggers)
            {
                if (!Matches(trigger, checkpoint, tick, epoch)) continue;
                trigger.fired++;
                var ctx = new TriggerContext()
                {
                    Trigger = trigger,
                    Checkpoint = checkpoint,
                    Tick = tick,
                    Epoch = epoch,
                    ReplayService = replayService,
                };
                AutotestResults.RecordCheckpoint(checkpoint, tick, epoch, trigger.action);
                if (checkpoint == Checkpoints.Tick) Run(ctx);
                else pending.Enqueue(ctx);
            }
        }

        /// <summary>Runs deferred actions; called once per frame.</summary>
        public static void RunPending(ReplayService replayService)
        {
            while (pending.Count > 0)
            {
                var ctx = pending.Dequeue();
                ctx.ReplayService = ctx.ReplayService ?? replayService;
                Run(ctx);
            }
        }

        private static bool Matches(Trigger t, string checkpoint, int tick, int epoch)
        {
            if (!string.Equals(t.at, checkpoint, StringComparison.OrdinalIgnoreCase)) return false;
            if (t.times > 0 && t.fired >= t.times) return false;
            if (t.epoch.HasValue && t.epoch.Value != epoch) return false;
            if (checkpoint == Checkpoints.Tick && t.tick.HasValue && t.tick.Value != tick) return false;
            string role = (t.role ?? "any").ToLowerInvariant();
            return role == "any" || role == AutotestArgs.RoleName;
        }

        private static void Run(TriggerContext ctx)
        {
            Plugin.Log($"[Autotest] Trigger {ctx.Trigger} at tick {ctx.Tick} (epoch {ctx.Epoch})");
            try
            {
                actions[ctx.Trigger.action](ctx);
            }
            catch (Exception e)
            {
                Plugin.LogError($"[Autotest] Trigger action '{ctx.Trigger.action}' failed: {e}");
            }
        }

        private static void RegisterBuiltInActions()
        {
            // Deliberately advance the RNG so this instance desyncs.
            RegisterAction("injectDesync", ctx =>
            {
                Plugin.LogWarning($"[Autotest] Injecting desync at tick {ctx.Tick}");
                _ = UnityEngine.Random.value;
            });

            // Host: resync all clients (same as the "Resync All Clients" button).
            RegisterAction("resync", ctx =>
            {
                if (ctx.ReplayService == null) throw new Exception("resync needs a loaded game");
                ctx.ReplayService.GetSingleton<RehostingService>().ResyncAllClients(ctx.ReplayService);
            });

            // Change game speed as a player would (replicated to everyone).
            RegisterAction("setSpeed", ctx =>
            {
                if (ctx.ReplayService == null) throw new Exception("setSpeed needs a loaded game");
                float speed = ctx.Args.Value<float?>("speed") ?? AutotestArgs.Speed;
                ctx.ReplayService.GetSingleton<SpeedManager>().ChangeSpeed(speed);
            });

            RegisterAction("log", ctx =>
            {
                Plugin.Log($"[Autotest] {ctx.Args.Value<string>("message")}");
            });

            // End the run now with the given status (default "completed").
            RegisterAction("finish", ctx =>
            {
                string status = ctx.Args.Value<string>("status") ?? "completed";
                AutotestResults.Finish(status, $"Finished by trigger at tick {ctx.Tick}");
                AutotestResults.Quit(status == "completed" ? 0 : 1);
            });
        }
    }
}
