using HarmonyLib;
using Timberborn.ApplicationSettingsSystem;
using UnityEngine;

namespace BeaverBuddies.Autotest
{
    /// <summary>
    /// The game re-applies the player's "run in background" setting on every
    /// scene load. In autotest mode host and client share one machine, so the
    /// unfocused instance must keep running or the other one stalls.
    /// </summary>
    [HarmonyPatch(typeof(RunInBackgroundController), nameof(RunInBackgroundController.UpdateSetting))]
    public class RunInBackgroundPatcher
    {
        static void Postfix()
        {
            if (AutotestArgs.Enabled) Application.runInBackground = true;
        }
    }
}
