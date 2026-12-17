using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace BeaverBuddies.Autotest
{
    public class TickRecord
    {
        public int epoch;
        public int tick;
        public string order;
        public string move;
        public string s0;
    }

    public class CheckpointRecord
    {
        public int epoch;
        public int tick;
        public string checkpoint;
        public string action;
    }

    /// <summary>
    /// Collects everything an autotest run produces (per-tick hashes, errors,
    /// final status) and writes it as JSON to AutotestArgs.OutDir before quitting.
    /// Static so it survives scene changes (main menu -> game).
    /// </summary>
    public static class AutotestResults
    {
        private const int MaxErrors = 50;

        private static readonly object lockObj = new object();
        private static readonly List<TickRecord> ticks = new List<TickRecord>();
        private static readonly List<string> errors = new List<string>();
        private static readonly List<CheckpointRecord> checkpoints = new List<CheckpointRecord>();
        private static int desyncs = 0;
        private static int errorCount = 0;
        private static bool finished = false;

        public static bool Finished => finished;

        public static void Install()
        {
            if (!AutotestArgs.Enabled) return;
            // Host and client share one machine; whichever window is not
            // focused must keep updating or the other side stalls.
            Application.runInBackground = true;
            Application.logMessageReceivedThreaded += OnLog;
            AutotestTriggers.Load(AutotestArgs.ScenarioPath);
            Connect.ResyncState.OnResyncLoad += epoch =>
                AutotestTriggers.Raise(Checkpoints.ResyncStarted, LastTick, null);
            Plugin.Log($"[Autotest] Enabled: role={AutotestArgs.RoleName} " +
                $"save={AutotestArgs.Settlement}/{AutotestArgs.Save} ticks={AutotestArgs.Ticks} " +
                $"port={AutotestArgs.Port} out={AutotestArgs.OutDir}");
        }

        private static void OnLog(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            lock (lockObj)
            {
                errorCount++;
                if (errors.Count < MaxErrors)
                {
                    string entry = $"[{type}] {condition}";
                    if (type == LogType.Exception && !string.IsNullOrEmpty(stackTrace))
                    {
                        entry += "\n" + stackTrace;
                    }
                    errors.Add(entry);
                }
            }
        }

        public static void RecordTick(int tick, int orderHash, int moveHash, int s0)
        {
            lock (lockObj)
            {
                ticks.Add(new TickRecord()
                {
                    epoch = Connect.ResyncState.Epoch,
                    tick = tick,
                    order = orderHash.ToString("X8"),
                    move = moveHash.ToString("X8"),
                    s0 = s0.ToString("X8"),
                });
            }
        }

        public static void RecordCheckpoint(string checkpoint, int tick, int epoch, string action)
        {
            lock (lockObj)
            {
                checkpoints.Add(new CheckpointRecord() { epoch = epoch, tick = tick, checkpoint = checkpoint, action = action });
            }
        }

        public static void RecordDesync()
        {
            lock (lockObj) desyncs++;
        }

        public static int LastTick
        {
            get
            {
                lock (lockObj) return ticks.Count == 0 ? 0 : ticks[ticks.Count - 1].tick;
            }
        }

        /// <summary>
        /// Writes the results file. Status is one of: completed, desync,
        /// timeout, error. Only the first call has any effect.
        /// </summary>
        public static void Finish(string status, string detail = null)
        {
            lock (lockObj)
            {
                if (finished) return;
                finished = true;
            }

            Plugin.Log($"[Autotest] Finished: {status} {detail}");
            if (string.IsNullOrEmpty(AutotestArgs.OutDir))
            {
                Plugin.LogWarning("[Autotest] No -bbOut directory given; results not written.");
                return;
            }

            try
            {
                Directory.CreateDirectory(AutotestArgs.OutDir);
                object result;
                lock (lockObj)
                {
                    result = new
                    {
                        role = AutotestArgs.RoleName,
                        status,
                        detail,
                        modVersion = Plugin.Version,
                        scenario = AutotestTriggers.Scenario.name,
                        targetTicks = AutotestArgs.Ticks,
                        epoch = Connect.ResyncState.Epoch,
                        resyncs = Connect.ResyncState.Epoch,
                        desyncs,
                        checkpoints,
                        lastTick = ticks.Count == 0 ? 0 : ticks[ticks.Count - 1].tick,
                        realtimeSeconds = Time.realtimeSinceStartup,
                        errorCount,
                        errors,
                        ticks,
                    };
                }
                string path = Path.Combine(AutotestArgs.OutDir, $"result-{AutotestArgs.RoleName}.json");
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(result, Formatting.Indented));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
                Plugin.Log($"[Autotest] Wrote {path}");
            }
            catch (Exception e)
            {
                Plugin.LogError($"[Autotest] Failed to write results: {e}");
            }
        }

        public static void Quit(int exitCode)
        {
            Plugin.Log($"[Autotest] Quitting with code {exitCode}");
            Application.Quit(exitCode);
        }
    }
}
