using System;
using System.Linq;
using System.Reflection;

namespace BeaverBuddies.TestAutomation
{
    /// <summary>
    /// Optional link to the TimberbornAutomation test mod, found by reflection
    /// so BeaverBuddies neither builds against it nor needs it installed.
    /// Every member does nothing unless that mod is loaded and the game was
    /// started with -automation.
    /// </summary>
    public static class AutomationBridge
    {
        private const string ApiType = "TimberbornAutomation.Automation, TimberbornAutomation";

        private static bool connected = false;
        private static Action<string> raise;
        private static Action<string, int, object> sample;
        private static Action<string, int> increment;
        private static Action<string, string> finish;
        private static Action<string, Func<string, Func<bool>>> registerAction;

        public static bool Enabled { get; private set; } = false;
        public static string Role { get; private set; }

        /// <summary>
        /// Looks for the automation mod. Call once every mod has started
        /// (the main menu); later calls do nothing.
        /// </summary>
        public static void Connect()
        {
            if (connected) return;
            connected = true;

            Type api = Type.GetType(ApiType, false) ?? AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("TimberbornAutomation.Automation", false))
                .FirstOrDefault(t => t != null);
            if (api == null) return;

            try
            {
                if (!(bool)api.GetProperty("Enabled").GetValue(null)) return;
                Role = (string)api.GetProperty("Role").GetValue(null);
                raise = Bind<Action<string>>(api, "Raise");
                sample = Bind<Action<string, int, object>>(api, "Sample");
                increment = Bind<Action<string, int>>(api, "Increment");
                finish = Bind<Action<string, string>>(api, "Finish");
                registerAction = Bind<Action<string, Func<string, Func<bool>>>>(api, "RegisterAction");
                Enabled = true;
            }
            catch (Exception e)
            {
                Plugin.LogWarning($"TimberbornAutomation found but incompatible: {e.Message}");
                return;
            }

            Plugin.Log($"TimberbornAutomation enabled (role {Role})");
            BeaverBuddiesAutomation.Register();
        }

        private static T Bind<T>(Type api, string name) where T : Delegate
        {
            var parameters = typeof(T).GetMethod("Invoke").GetParameters().Select(p => p.ParameterType).ToArray();
            MethodInfo method = api.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, parameters, null)
                ?? throw new MissingMethodException(api.FullName, name);
            return (T)method.CreateDelegate(typeof(T));
        }

        public static void Raise(string checkpoint) => raise?.Invoke(checkpoint);
        public static void Sample(string series, int tick, object values) => sample?.Invoke(series, tick, values);
        public static void Increment(string counter, int amount = 1) => increment?.Invoke(counter, amount);
        public static void Finish(string status, string detail) => finish?.Invoke(status, detail);
        public static void RegisterAction(string name, Func<string, Func<bool>> action) => registerAction?.Invoke(name, action);
    }
}
