using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Jotunn.Utils;
using UnityEngine;

namespace ItemDrawersVPlusBridge
{
    [BepInPlugin(Guid, "Item Drawers - Valheim Plus Bridge", "1.1.1")]
    [BepInDependency("org.bepinex.plugins.valheim_plus")]
    [BepInDependency("mkz.itemdrawers")]
    [BepInDependency(Jotunn.Main.ModGuid)]
    [NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
    [SynchronizationMode(AdminOnlyStrictness.Always)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "graph.itemdrawersvplusbridge";
        internal static ManualLogSource Log;

        // Drawers seen since the last summary line in the log.
        internal static readonly List<DrawerContainer> Pending = new List<DrawerContainer>();
        internal static float LastRegistered;

        private void Awake()
        {
            Log = Logger;
            BridgeConfig.Bind(Config);
            ConfigSync.Start(Config);

            var harmony = new Harmony(Guid);
            try
            {
                Bridge.Install(harmony);
                Log.LogInfo("Valheim Plus stations can now use item drawers.");
            }
            catch (Exception e)
            {
                // Never leave drawers visible without the deposit guard.
                harmony.UnpatchSelf();
                Log.LogWarning("Bridge is off, drawers stay hidden from Valheim Plus. " +
                               $"A mod update probably changed something it needs: {e.Message}");
            }
        }

        private void Update()
        {
            ConfigSync.Update();
            if (Pending.Count == 0 || Time.time - LastRegistered < 5f) return;

            List<DrawerContainer> drawers = Pending.Where(d => d).ToList();
            Pending.Clear();
            int visible = 0;
            foreach (DrawerContainer drawer in drawers)
            {
                var piece = drawer.GetComponentInParent<Piece>();
                if (piece && piece.IsPlacedByPlayer()) visible++;
                else Log.LogWarning($"Drawer at {drawer.transform.position} skipped: Valheim Plus only uses player-placed pieces.");
            }

            Log.LogInfo($"{visible} of {drawers.Count} newly loaded drawer(s) available to stations.");
        }
    }
}
