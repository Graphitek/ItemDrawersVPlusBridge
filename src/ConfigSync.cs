using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Jotunn.Managers;

namespace ItemDrawersVPlusBridge
{
    /// <summary>
    /// Jotunn sends the host's admin-only settings to everyone. This closes the gaps it leaves: a player who isn't an
    /// admin cannot change a value while connected, and a change by the host or an admin is sent straight away,
    /// whichever settings window made it.
    /// </summary>
    public static class ConfigSync
    {
        private static ConfigFile file;
        private static readonly Dictionary<ConfigEntryBase, object> HostValues = new Dictionary<ConfigEntryBase, object>();
        private static bool applying;
        private static bool changed;

        // Replaced by the tests.
        internal static Func<bool> InWorld = () => ZNet.instance;
        internal static Func<bool> IsClient = () => ZNet.instance && !ZNet.instance.IsServer();
        internal static Func<bool> IsAdmin = () => SynchronizationManager.Instance.PlayerIsAdmin;

        public static void Start(ConfigFile config)
        {
            file = config;
            SynchronizationManager.OnSyncingConfiguration += (sender, args) => applying = true;
            SynchronizationManager.OnConfigurationSynchronized += (sender, args) => HostValuesReceived();
            config.SettingChanged += (sender, args) => OnSettingChanged(args.ChangedSetting);
        }

        internal static void HostValuesReceived()
        {
            applying = false;
            if (!IsClient()) return;
            foreach (ConfigDefinition key in file.Keys)
                HostValues[file[key]] = file[key].BoxedValue;
        }

        private static void OnSettingChanged(ConfigEntryBase entry)
        {
            if (applying || !InWorld()) return;

            if (IsClient() && !IsAdmin())
            {
                // Nothing received yet means Jotunn is still preparing the entries for this connection.
                if (!HostValues.TryGetValue(entry, out object value) || Equals(entry.BoxedValue, value)) return;
                entry.BoxedValue = value;
                Plugin.Log?.LogWarning($"[{entry.Definition.Section}] {entry.Definition.Key} is set by the server; change undone.");
                return;
            }

            changed = true;
        }

        /// <summary>Called every frame, so several changes in one frame are sent together.</summary>
        internal static void Update()
        {
            if (!InWorld())
            {
                HostValues.Clear();
                applying = changed = false;
                return;
            }

            if (!changed) return;
            changed = false;
            // Jotunn sends changed values when a config reloads. It ignores the file itself on clients.
            file.Reload();
        }
    }
}
