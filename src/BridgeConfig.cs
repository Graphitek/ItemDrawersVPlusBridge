using System.Collections.Generic;
using BepInEx.Configuration;
using Jotunn.Utils;
using UnityEngine;

namespace ItemDrawersVPlusBridge
{
    public static class BridgeConfig
    {
        private class Station
        {
            public ConfigEntry<bool> Pull;
            public ConfigEntry<bool> Deposit;
        }

        private static readonly Dictionary<string, Station> Stations = new Dictionary<string, Station>();
        private static ConfigEntry<bool> enabled;

        // Station names as Valheim Plus matches them.
        private static readonly Dictionary<string, string> SectionByName = new Dictionary<string, string>
        {
            { "$piece_charcoalkiln", "Kiln" },
            { "$piece_smelter", "Smelter" },
            { "$piece_blastfurnace", "BlastFurnace" },
            { "$piece_windmill", "Windmill" },
            { "$piece_spinningwheel", "SpinningWheel" },
            { "$piece_eitrrefinery", "EitrRefinery" },
            { "$piece_frostkiln", "FrigidKiln" },
            { "$piece_bathtub", "HotTub" },
            { "$piece_oven", "Oven" },
            { "$piece_frostfoundry", "FrostFoundry" },
        };

        public static void Bind(ConfigFile config)
        {
            Stations.Clear();
            enabled = Synced(config, "General", "Enabled",
                "Lets Valheim Plus stations use item drawers. Range, wards and autoFuel/autoDeposit are still set in Valheim Plus.");

            foreach (string name in new[]
                     {
                         "Kiln", "Smelter", "BlastFurnace", "Windmill", "SpinningWheel", "EitrRefinery", "FrigidKiln",
                         "Fermenter"
                     })
                Add(config, name, true, true);
            foreach (string name in new[] { "Fires", "CookingStation", "Oven", "FrostFoundry", "HotTub", "ShieldGenerator" })
                Add(config, name, true, false);
            foreach (string name in new[] { "Beehive", "SapCollector" })
                Add(config, name, false, true);
        }

        // Admin only: Jotunn makes everyone use the host's value.
        private static ConfigEntry<bool> Synced(ConfigFile config, string section, string key, string description) =>
            config.Bind(section, key, true, new ConfigDescription(description + " Set by the host in multiplayer.", null,
                new ConfigurationManagerAttributes { IsAdminOnly = true }));

        private static void Add(ConfigFile config, string name, bool pull, bool deposit)
        {
            var station = new Station();
            if (pull)
                station.Pull = Synced(config, name, "PullFromDrawers",
                    "Take materials and fuel from drawers. Only has an effect when Valheim Plus feeds this station.");
            if (deposit)
                station.Deposit = Synced(config, name, "DepositToDrawers",
                    "Put output in drawers labelled with that item. Only has an effect when Valheim Plus autoDeposit is on for it.");
            Stations[name] = station;
        }

        public static bool Allows(string section, bool deposit)
        {
            if (!enabled.Value || section == null || !Stations.TryGetValue(section, out Station station)) return false;
            ConfigEntry<bool> entry = deposit ? station.Deposit : station.Pull;
            return entry != null && entry.Value;
        }

        public static bool IsOn => enabled.Value;

        public static string SectionForName(string stationName) =>
            stationName != null && SectionByName.TryGetValue(stationName, out string section) ? section : null;

        /// <summary>Config section of a station, or null when it isn't one.</summary>
        public static string SectionFor(GameObject target)
        {
            if (!target) return null;
            if (target.TryGetComponent(out Smelter smelter)) return SectionForName(smelter.m_name);
            if (target.TryGetComponent(out CookingStation cooking)) return SectionForName(cooking.m_name) ?? "CookingStation";
            if (target.TryGetComponent(out Fermenter _)) return "Fermenter";
            if (target.TryGetComponent(out Beehive _)) return "Beehive";
            if (target.TryGetComponent(out SapCollector _)) return "SapCollector";
            if (target.TryGetComponent(out ShieldGenerator _)) return "ShieldGenerator";
            if (target.TryGetComponent(out Fireplace _)) return "Fires";
            return null;
        }
    }
}
