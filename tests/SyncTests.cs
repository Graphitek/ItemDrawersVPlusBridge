using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using ItemDrawersVPlusBridge;
using Jotunn.Managers;
using Jotunn.Utils;

// Sends settings through Jotunn's own packaging code, with one process playing host and then client.
static class SyncTests
{
    static object Jotunn(string method, params object[] args) =>
        AccessTools.Method(typeof(SynchronizationManager), method).Invoke(SynchronizationManager.Instance, args);

    static void Raise(string name, object args) =>
        ((Delegate)AccessTools.Field(typeof(SynchronizationManager), name).GetValue(null))?.DynamicInvoke(null, args);

    static void Receive(ZPackage package)
    {
        package.SetPos(0);
        Raise("OnSyncingConfiguration", new SyncingConfigurationEventArgs());
        Jotunn("ApplyConfigZPackage", package, null, null);
        Raise("OnConfigurationSynchronized", new ConfigurationSynchronizationEventArgs());
    }

    static ZPackage HostPackage()
    {
        var values = (IEnumerable<Tuple<string, string, string, string>>)Jotunn("GetSyncConfigValues");
        return (ZPackage)Jotunn("GenerateConfigZPackage", true, values.ToList());
    }

    public static void Run()
    {
        string dir = Path.Combine(Path.GetTempPath(), "bridge-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        AccessTools.Property(typeof(BepInEx.Paths), "ConfigPath").SetValue(null, dir, null);
        var config = new ConfigFile(Path.Combine(dir, Plugin.Guid + ".cfg"), true);
        BridgeConfig.Bind(config);

        var check = typeof(Plugin).GetCustomAttribute<NetworkCompatibilityAttribute>();
        Program.Check("sync: everyone must have the mod", check != null && check.EnforceModOnClients == CompatibilityLevel.EveryoneMustHaveMod);
        Program.Check("sync: every setting belongs to the host",
            config.Keys.Count > 20 && config.Keys.All(k => config[k].Description.Tags.OfType<ConfigurationManagerAttributes>().Any(a => a.IsAdminOnly)));

        // Register the plugin the way BepInEx does, so Jotunn finds its config.
        var plugin = (Plugin)FormatterServices.GetUninitializedObject(typeof(Plugin));
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(plugin, new IntPtr(1));
        var info = (PluginInfo)Activator.CreateInstance(typeof(PluginInfo), true);
        AccessTools.Property(typeof(PluginInfo), "Metadata").SetValue(info, typeof(Plugin).GetCustomAttribute<BepInPlugin>(), null);
        AccessTools.Property(typeof(PluginInfo), "Dependencies").SetValue(info, typeof(Plugin).GetCustomAttributes<BepInDependency>().ToList(), null);
        AccessTools.Property(typeof(PluginInfo), "Instance").SetValue(info, plugin, null);
        AccessTools.Field(typeof(BaseUnityPlugin), "<Info>k__BackingField").SetValue(plugin, info);
        AccessTools.Field(typeof(BaseUnityPlugin), "<Config>k__BackingField").SetValue(plugin, config);
        Chainloader.PluginInfos[Plugin.Guid] = info;
        AccessTools.Field(typeof(Chainloader), "_loaded").SetValue(null, true);

        bool world = false, client = false, admin = false;
        ConfigSync.InWorld = () => world;
        ConfigSync.IsClient = () => client;
        ConfigSync.IsAdmin = () => admin;
        ConfigSync.Start(config);
        int reloads = 0;
        config.ConfigReloaded += (s, e) => reloads++;

        config.TryGetEntry("Kiln", "PullFromDrawers", out ConfigEntry<bool> kiln);
        config.TryGetEntry("Smelter", "DepositToDrawers", out ConfigEntry<bool> smelter);

        // Host: kiln off. Client: kiln on, smelter off.
        kiln.Value = false;
        ZPackage package = HostPackage();
        kiln.Value = true;
        smelter.Value = false;
        world = client = true;
        Receive(package);
        Program.Check("sync: client takes the host's values", !kiln.Value && smelter.Value && !BridgeConfig.Allows("Kiln", false) && BridgeConfig.Allows("Smelter", true));

        kiln.Value = true;
        Program.Check("sync: a player's own change is undone", !kiln.Value);
        ConfigSync.Update();
        Program.Check("sync: and is not sent", reloads == 0);

        world = false; // stands in for the host's own game
        kiln.Value = true;
        ZPackage second = HostPackage();
        kiln.Value = false;
        world = true;
        Receive(second);
        Program.Check("sync: a later host change still arrives", kiln.Value);

        admin = true;
        kiln.Value = false;
        ConfigSync.Update();
        Program.Check("sync: an admin's change is kept and sent once", !kiln.Value && reloads == 1);
        ConfigSync.Update();
        Program.Check("sync: nothing is resent without a change", reloads == 1);

        client = false;
        smelter.Value = false;
        ConfigSync.Update();
        Program.Check("sync: a host change is sent", !smelter.Value && reloads == 2);

        world = client = admin = false;
        ConfigSync.Update();
        smelter.Value = true;
        Program.Check("sync: settings are free again after leaving", smelter.Value);
        Directory.Delete(dir, true);
    }
}
