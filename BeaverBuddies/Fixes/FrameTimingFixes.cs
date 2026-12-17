using BeaverBuddies.IO;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using Timberborn.Automation;
using Timberborn.AutomationBuildings;
using Timberborn.Navigation;
using Timberborn.TickSystem;
using Timberborn.WaterSourceSystem;
using UnityEngine;

namespace BeaverBuddies.Fixes
{
    /// <summary>
    /// Game code that changes simulation state based on rendered frames
    /// rather than ticks. Each player renders at their own frame rate, and a
    /// tick is spread over a varying number of frames, so in co-op this code
    /// runs at different simulation moments (or with different values) on
    /// each machine, and the games desync.
    ///
    /// In co-op (only), these fixes make it tick-based:
    /// - Frame clocks read during the simulation are replaced with tick-based
    ///   ones (DeterministicTime).
    /// - Work the game does every frame (automation re-evaluation, gate
    ///   opening/closing, "instant" navmesh updates) runs instead at fixed
    ///   simulation points: after the tick's own automation/navigation work,
    ///   and right after replayed player events (so a lever flipped while
    ///   paused still takes effect at once, on every machine).
    ///
    /// Found by scanning the game assemblies for Time.* reads and
    /// Update/LateUpdate methods in simulation code (game 1.1).
    /// </summary>
    public class FrameTimingFixService : RegisteredSingleton, IResettableSingleton
    {
        public FrameTimingFixService(ITickService tickService, DistrictMap districtMap,
            RoadNavMeshGraph roadNavMeshGraph, DistrictObstacleService districtObstacleService)
        {
            DeterministicTime.TickIntervalInSeconds = tickService.TickIntervalInSeconds;
            GateConflictDetectorPatcher.SetRegularMaps(districtMap, roadNavMeshGraph, districtObstacleService);
        }

        public void Reset()
        {
            FrameTimingFixes.Reset();
            GateConflictDetectorPatcher.SetRegularMaps(null, null, null);
        }
    }

    public static class DeterministicTime
    {
        public static float TickIntervalInSeconds { get; set; } = 1f;

        private static bool CoOp => !EventIO.IsNull;

        /// <summary>
        /// Replaces Time.time: in co-op, the current tick number, which is
        /// the same on every machine at the same simulation point.
        /// </summary>
        public static float Time => CoOp
            ? SingletonManager.GetSingleton<ReplayService>()?.TicksSinceLoad ?? 0
            : UnityEngine.Time.time;

        /// <summary>
        /// Replaces Time.deltaTime in code that runs once per tick: in co-op,
        /// the game time a tick represents.
        /// </summary>
        public static float DeltaTime => CoOp ? TickIntervalInSeconds : UnityEngine.Time.deltaTime;

        private static readonly MethodInfo UnityTime = AccessTools.PropertyGetter(typeof(UnityEngine.Time), nameof(UnityEngine.Time.time));
        private static readonly MethodInfo UnityDeltaTime = AccessTools.PropertyGetter(typeof(UnityEngine.Time), nameof(UnityEngine.Time.deltaTime));
        private static readonly MethodInfo OurTime = AccessTools.PropertyGetter(typeof(DeterministicTime), nameof(Time));
        private static readonly MethodInfo OurDeltaTime = AccessTools.PropertyGetter(typeof(DeterministicTime), nameof(DeltaTime));

        /// <summary>Transpiler body: swaps Time.time / Time.deltaTime for ours.</summary>
        public static IEnumerable<CodeInstruction> ReplaceFrameTime(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            int replaced = 0;
            foreach (var ins in instructions)
            {
                if (ins.Calls(UnityTime)) { ins.operand = OurTime; replaced++; }
                else if (ins.Calls(UnityDeltaTime)) { ins.operand = OurDeltaTime; replaced++; }
                yield return ins;
            }
            if (replaced == 0)
            {
                // The game's code changed; this fix needs revisiting.
                Plugin.LogWarning($"FrameTimingFixes: no frame-time reads found in {original.DeclaringType.Name}.{original.Name}");
            }
        }
    }

    // Detonator (automation): disarms only if its signal turns off "in the
    // same moment" it was armed, compared with Time.time. Make that the same tick.
    [HarmonyPatch(typeof(Detonator), nameof(Detonator.Arm))]
    static class DetonatorArmPatcher
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> i, MethodBase m) => DeterministicTime.ReplaceFrameTime(i, m);
    }

    [HarmonyPatch(typeof(Detonator), nameof(Detonator.Evaluate))]
    static class DetonatorEvaluatePatcher
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> i, MethodBase m) => DeterministicTime.ReplaceFrameTime(i, m);
    }

    // Water sources that were submerged fade back in by FadeInSpeed * Time.deltaTime
    // per tick (the last frame's length, different per machine). Use the tick length.
    [HarmonyPatch(typeof(WaterDepthStrengthModifier), nameof(WaterDepthStrengthModifier.GetStrengthModifier))]
    static class WaterDepthStrengthModifierPatcher
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> i, MethodBase m) => DeterministicTime.ReplaceFrameTime(i, m);
    }

    public static class FrameTimingFixes
    {
        private static AutomationRunner automationRunner;
        private static GateUpdater gateUpdater;
        private static NavigationSynchronizer navigationSynchronizer;
        // Set while we run the per-frame work ourselves at a fixed point.
        internal static bool RunningAtFixedPoint = false;

        internal static bool CoOp => !EventIO.IsNull;

        public static void Reset()
        {
            automationRunner = null;
            gateUpdater = null;
            navigationSynchronizer = null;
            RunningAtFixedPoint = false;
        }

        internal static void Capture(AutomationRunner runner) => automationRunner = runner;
        internal static void Capture(GateUpdater updater) => gateUpdater = updater;
        internal static void Capture(NavigationSynchronizer synchronizer) => navigationSynchronizer = synchronizer;

        /// <summary>
        /// Runs the game's per-frame simulation work now. Called at points
        /// that are the same on every machine.
        /// </summary>
        public static void RunFrameWork(bool evaluateAutomation)
        {
            if (!CoOp) return;
            RunningAtFixedPoint = true;
            try
            {
                if (evaluateAutomation) automationRunner?.EvaluateScheduled(evaluateNext: true);
                gateUpdater?.LateUpdateSingleton();
                navigationSynchronizer?.LateUpdateSingleton();
            }
            finally
            {
                RunningAtFixedPoint = false;
            }
        }

        /// <summary>Called by ReplayService after replaying player events at a tick boundary.</summary>
        public static void AfterEventsReplayed()
        {
            RunFrameWork(evaluateAutomation: true);
        }
    }

    // Automation circuits re-evaluate every frame (evaluating whatever was
    // scheduled since), so outputs (floodgates, detonators...) switch at
    // frame time, part-way through a tick. In co-op, skip that: the tick
    // evaluates scheduled circuits itself, and AfterEventsReplayed covers
    // player input.
    [HarmonyPatch(typeof(AutomationRunner), nameof(AutomationRunner.UpdateSingleton))]
    static class AutomationRunnerUpdatePatcher
    {
        static bool Prefix(AutomationRunner __instance)
        {
            FrameTimingFixes.Capture(__instance);
            return !FrameTimingFixes.CoOp;
        }
    }

    // Gates open/close (changing the navmesh) in LateUpdate. Gates scheduled
    // by this tick's automation are applied right after it, as on a machine
    // that renders a frame after every tick.
    [HarmonyPatch(typeof(AutomationRunner), nameof(AutomationRunner.Tick))]
    static class AutomationRunnerTickPatcher
    {
        static void Postfix(AutomationRunner __instance)
        {
            FrameTimingFixes.Capture(__instance);
            FrameTimingFixes.RunFrameWork(evaluateAutomation: false);
        }
    }

    [HarmonyPatch(typeof(GateUpdater), nameof(GateUpdater.LateUpdateSingleton))]
    static class GateUpdaterLateUpdatePatcher
    {
        static bool Prefix(GateUpdater __instance)
        {
            FrameTimingFixes.Capture(__instance);
            return !FrameTimingFixes.CoOp || FrameTimingFixes.RunningAtFixedPoint;
        }
    }

    // "Instant" navmesh changes (the instant district map, read by walkers
    // and district buildings) are applied in LateUpdate. In co-op, apply
    // them at fixed points; preview changes (local, for placement previews)
    // still update every frame.
    [HarmonyPatch(typeof(NavigationSynchronizer), nameof(NavigationSynchronizer.LateUpdateSingleton))]
    static class NavigationSynchronizerLateUpdatePatcher
    {
        static bool Prefix(NavigationSynchronizer __instance)
        {
            FrameTimingFixes.Capture(__instance);
            if (!FrameTimingFixes.CoOp || FrameTimingFixes.RunningAtFixedPoint) return true;
            __instance.ProcessPreviewChanges();
            __instance.NotifyAllNavmeshChanges();
            return false;
        }
    }

    [HarmonyPatch(typeof(NavigationSynchronizer), nameof(NavigationSynchronizer.Tick))]
    static class NavigationSynchronizerTickPatcher
    {
        static void Postfix(NavigationSynchronizer __instance)
        {
            FrameTimingFixes.Capture(__instance);
            if (!FrameTimingFixes.CoOp) return;
            FrameTimingFixes.RunningAtFixedPoint = true;
            try
            {
                __instance.LateUpdateSingleton();
            }
            finally
            {
                FrameTimingFixes.RunningAtFixedPoint = false;
            }
        }
    }
}

namespace BeaverBuddies.Fixes
{
    /// <summary>
    /// Whether a gate can open (without joining two districts) is decided
    /// with the *preview* navmesh: the real one plus whatever building the
    /// local player is currently placing. Players preview different things,
    /// so the same gate could open for one and stay shut for the other.
    /// In co-op, use the real maps (the preview classes are plain subclasses
    /// of them, so behaviour is otherwise identical).
    /// </summary>
    [HarmonyPatch]
    public static class GateConflictDetectorPatcher
    {
        private static DistrictMap districtMap;
        private static RoadNavMeshGraph roadNavMeshGraph;
        private static DistrictObstacleService districtObstacleService;

        internal static void SetRegularMaps(DistrictMap map, RoadNavMeshGraph graph, DistrictObstacleService obstacles)
        {
            districtMap = map;
            roadNavMeshGraph = graph;
            districtObstacleService = obstacles;
        }

        public static DistrictMap Map(DistrictMap preview) =>
            FrameTimingFixes.CoOp && districtMap != null ? districtMap : preview;
        public static RoadNavMeshGraph Graph(RoadNavMeshGraph preview) =>
            FrameTimingFixes.CoOp && roadNavMeshGraph != null ? roadNavMeshGraph : preview;
        public static DistrictObstacleService Obstacles(DistrictObstacleService preview) =>
            FrameTimingFixes.CoOp && districtObstacleService != null ? districtObstacleService : preview;

        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(GateConflictDetector), nameof(GateConflictDetector.CanOpenGateWithoutConflict));
            yield return AccessTools.Method(typeof(GateConflictDetector), nameof(GateConflictDetector.FindDistrictId));
            yield return AccessTools.Method(typeof(GateConflictDetector), nameof(GateConflictDetector.VisitNode));
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var swaps = new Dictionary<FieldInfo, MethodInfo>
            {
                [AccessTools.Field(typeof(GateConflictDetector), nameof(GateConflictDetector._previewDistrictMap))] = AccessTools.Method(typeof(GateConflictDetectorPatcher), nameof(Map)),
                [AccessTools.Field(typeof(GateConflictDetector), nameof(GateConflictDetector._previewRoadNavMeshGraph))] = AccessTools.Method(typeof(GateConflictDetectorPatcher), nameof(Graph)),
                [AccessTools.Field(typeof(GateConflictDetector), nameof(GateConflictDetector._previewDistrictObstacleService))] = AccessTools.Method(typeof(GateConflictDetectorPatcher), nameof(Obstacles)),
            };
            int swapped = 0;
            foreach (var ins in instructions)
            {
                yield return ins;
                if (ins.opcode == System.Reflection.Emit.OpCodes.Ldfld && ins.operand is FieldInfo f && swaps.TryGetValue(f, out var swap))
                {
                    swapped++;
                    yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Call, swap);
                }
            }
            if (swapped == 0)
            {
                Plugin.LogWarning($"GateConflictDetectorPatcher: no preview map reads found in {original.Name}");
            }
        }
    }
}
