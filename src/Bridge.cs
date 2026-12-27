using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ItemDrawersVPlusBridge
{
    public static class Bridge
    {
        private const string VPlus = "ValheimPlus.";
        private const string Classes = VPlus + "GameClasses.";

        private static AccessTools.FieldRef<Container, uint> lastRevision;
        private static AccessTools.FieldRef<DrawerContainer, ZNetView> view;
        private static AccessTools.FieldRef<DrawerContainer, ItemDrop.ItemData> assignedItem;
        private static AccessTools.FieldRef<DrawerContainer, int> quantity;
        private static Action<DrawerContainer> load;

        private static bool depositing;
        // Drawers offered to the deposit that is running now. Empty at any other time.
        private static readonly Dictionary<Inventory, DrawerContainer> DepositDrawers =
            new Dictionary<Inventory, DrawerContainer>();

        private static bool cooking;
        // Drawers in the search Valheim Plus keeps for cooking stations, which it reuses for a few seconds.
        private static readonly Dictionary<Inventory, DrawerContainer> CookingDrawers =
            new Dictionary<Inventory, DrawerContainer>();

        // Drawers left out of the last pull search, so their stock still counts towards Valheim Plus thresholds.
        private static List<Container> filteredSearch;
        private static readonly List<Container> HiddenDrawers = new List<Container>();

        private static bool warnedPrivacy;

        /// <summary>Applies every patch, or throws. Drawers become visible only through the last one.</summary>
        public static void Install(Harmony harmony)
        {
            Require(AccessTools.Field(typeof(Container), "m_lastRevision"), "Container.m_lastRevision");
            Require(AccessTools.Field(typeof(DrawerContainer), "_nview"), "DrawerContainer._nview");
            Require(AccessTools.Field(typeof(DrawerContainer), "_item"), "DrawerContainer._item");
            Require(AccessTools.Field(typeof(DrawerContainer), "_quantity"), "DrawerContainer._quantity");
            lastRevision = AccessTools.FieldRefAccess<Container, uint>("m_lastRevision");
            view = AccessTools.FieldRefAccess<DrawerContainer, ZNetView>("_nview");
            assignedItem = AccessTools.FieldRefAccess<DrawerContainer, ItemDrop.ItemData>("_item");
            quantity = AccessTools.FieldRefAccess<DrawerContainer, int>("_quantity");
            load = (Action<DrawerContainer>)Delegate.CreateDelegate(typeof(Action<DrawerContainer>),
                Require(AccessTools.Method(typeof(DrawerContainer), "Load"), "DrawerContainer.Load"));

            // Which drawers each search returns.
            Patch(harmony, VPlusMethod(VPlus + "InventoryAssistant", "GetNearbyChests"), postfix: nameof(PlayerSearch));
            Patch(harmony, VPlusMethod(VPlus + "InventoryAssistant", "GetNearbyChestsForMachine"), postfix: nameof(MachineSearch));
            Patch(harmony, VPlusMethod(VPlus + "InventoryAssistant", "GetNearbyChestItemsByContainerList"), postfix: nameof(CountHidden));
            Patch(harmony, VPlusMethod(VPlus + "InventoryAssistant", "ConveyContainerToNetwork"), prefix: nameof(ClaimBeforeSave));

            // Deposits.
            foreach (MethodBase deposit in new[]
                     {
                         VPlusMethod(Classes + "Smelter_Spawn_Patch", "Deposit"),
                         VPlusMethod(Classes + "Fermenter_DelayedTap_Transpiler", "DropItemToNearbyChest"),
                         VPlusMethod(Classes + "Beehive_RPC_Extract_Patch", "Prefix"),
                         VPlusMethod(Classes + "Beehive_UpdateBees_Transpiler", "AutoDepositToChest"),
                         VPlusMethod(Classes + "SapCollectorDeposit", "Deposit"),
                     })
                Patch(harmony, deposit, prefix: nameof(BeginDeposit), finalizer: nameof(EndDeposit));

            Patch(harmony, VPlusMethod(Classes + "CookingStation_FindCookableItem_Transpiler", "PullCookableItemFromNearbyChests"),
                prefix: nameof(BeginCooking), finalizer: nameof(EndCooking));

            Patch(harmony, Require(AccessTools.Method(typeof(Inventory), nameof(Inventory.HaveItem),
                new[] { typeof(string), typeof(bool) }), "Inventory.HaveItem"), prefix: nameof(HaveItem));
            Patch(harmony, Require(AccessTools.Method(typeof(Inventory), nameof(Inventory.AddItem),
                new[] { typeof(ItemDrop.ItemData) }), "Inventory.AddItem"), prefix: nameof(AddItem));

            Patch(harmony, Require(AccessTools.Method(typeof(DrawerContainer), nameof(DrawerContainer.Awake_Drawer)),
                "DrawerContainer.Awake_Drawer"), postfix: nameof(DrawerLoaded));
        }

        private static T Require<T>(T member, string name) where T : class =>
            member ?? throw new MissingMemberException($"{name} not found");

        private static MethodBase VPlusMethod(string type, string method) =>
            Require(AccessTools.Method(Require(AccessTools.TypeByName(type), type), method), $"{type}.{method}");

        private static void Patch(Harmony harmony, MethodBase target, string prefix = null, string postfix = null,
            string finalizer = null)
        {
            HarmonyMethod Own(string name) =>
                name == null ? null : new HarmonyMethod(AccessTools.Method(typeof(Bridge), name)) { priority = Priority.First };

            harmony.Patch(target, Own(prefix), Own(postfix), finalizer: Own(finalizer));
        }

        // Runs for every drawer as it loads, whenever it was built. Awake_Drawer has read its contents by now.
        private static void DrawerLoaded(DrawerContainer __instance)
        {
            ZNetView nview = view(__instance);
            if (!nview || nview.GetZDO() == null) return; // placement preview

            // Valheim Plus skips containers still at uint.MaxValue. Item Drawers tracks its own revision instead.
            lastRevision(__instance) = 0;

            if (__instance.m_privacy != Container.PrivacySetting.Public)
            {
                if (!warnedPrivacy)
                    Plugin.Log?.LogInfo($"Drawers are marked {__instance.m_privacy}; treating them as public so stations can use them.");
                warnedPrivacy = true;
                __instance.m_privacy = Container.PrivacySetting.Public;
            }

            Plugin.Pending.Add(__instance);
            Plugin.LastRegistered = Time.time;
        }

        // Crafting, building and stacking keep ignoring drawers. Only cooking station food goes through this search.
        private static void PlayerSearch(GameObject target, List<Container> __result)
        {
            if (cooking) CookingDrawers.Clear();
            if (__result == null || !__result.Exists(c => c is DrawerContainer)) return;

            string section = cooking ? BridgeConfig.SectionFor(target) : null;
            FilterPull(__result, BridgeConfig.Allows(section, deposit: false));
            if (cooking) RememberForCooking(__result);
        }

        private static void MachineSearch(GameObject machine, List<Container> __result)
        {
            if (__result == null) return;

            filteredSearch = null;
            HiddenDrawers.Clear();
            if (!__result.Exists(c => c is DrawerContainer)) return;

            bool allowed = BridgeConfig.Allows(BridgeConfig.SectionFor(machine), depositing);
            if (depositing)
            {
                FilterDeposit(__result, allowed);
                return;
            }

            if (!allowed && BridgeConfig.IsOn)
            {
                HiddenDrawers.AddRange(__result.FindAll(c => c is DrawerContainer));
                filteredSearch = __result;
            }

            FilterPull(__result, allowed);
        }

        internal static void RememberForCooking(List<Container> chests)
        {
            foreach (Container chest in chests)
                if (chest is DrawerContainer drawer)
                    CookingDrawers[drawer.GetInventory()] = drawer;
        }

        // A drawer torn down this frame can still be found, but has already dropped its contents.
        private static bool IsGone(Container container) =>
            container is DrawerContainer drawer && (!drawer || !view(drawer) || !view(drawer).IsValid());

        internal static void FilterPull(List<Container> chests, bool allowed)
        {
            if (!allowed)
            {
                chests.RemoveAll(c => c is DrawerContainer);
                return;
            }

            chests.RemoveAll(IsGone);

            // Drawers refresh once a second. Catch up first, in case another player just changed one.
            foreach (Container chest in chests)
                if (chest is DrawerContainer drawer)
                    load(drawer);
        }

        internal static void FilterDeposit(List<Container> chests, bool allowed)
        {
            chests.RemoveAll(IsGone);
            List<Container> drawers = chests.FindAll(c => c is DrawerContainer);
            chests.RemoveAll(c => c is DrawerContainer);
            if (!allowed) return;

            foreach (Container container in drawers)
            {
                var drawer = (DrawerContainer)container;
                load(drawer);
                DepositDrawers[drawer.GetInventory()] = drawer;
            }

            // Ahead of chests, nearest first.
            chests.InsertRange(0, drawers);
        }

        // Drawers a station may not pull from still count towards the kiln and windmill stop thresholds.
        private static void CountHidden(List<Container> nearbyChests, List<ItemDrop.ItemData> __result)
        {
            if (filteredSearch == null || !ReferenceEquals(nearbyChests, filteredSearch)) return;
            foreach (Container drawer in HiddenDrawers)
                __result.AddRange(drawer.GetInventory().GetAllItems());
        }

        private static void BeginCooking() => cooking = true;

        private static void EndCooking() => cooking = false;

        private static void BeginDeposit()
        {
            DepositDrawers.Clear();
            depositing = true;
        }

        private static void EndDeposit()
        {
            depositing = false;
            DepositDrawers.Clear();
        }

        // Item Drawers only saves on the owning peer, so an unowned change would be undone and duplicate items.
        private static void ClaimBeforeSave(Container c)
        {
            if (c is DrawerContainer drawer) Claim(drawer);
        }

        private static void Claim(DrawerContainer drawer)
        {
            ZNetView nview = view(drawer);
            if (!nview.IsOwner()) nview.ClaimOwnership();
        }

        // Deposits: report the label, which an emptied drawer keeps.
        // Cooking: an emptied drawer can hold an entry with a count of 0, and Valheim Plus cooks whatever this reports
        // without checking that it got any. The same goes for a drawer destroyed since the last search.
        private static bool HaveItem(Inventory __instance, string name, ref bool __result)
        {
            if (cooking)
            {
                if (!CookingDrawers.TryGetValue(__instance, out DrawerContainer source) ||
                    !IsGone(source) && quantity(source) > 0) return true;
                __result = false;
                return false;
            }

            if (DepositDrawers.Count == 0 || !DepositDrawers.TryGetValue(__instance, out DrawerContainer drawer)) return true;
            __result = Holds(drawer, name);
            return false;
        }

        // The game's own AddItem would let any item into an empty drawer, which then turns it into the labelled item.
        private static bool AddItem(Inventory __instance, ItemDrop.ItemData item, ref bool __result)
        {
            if (DepositDrawers.Count == 0 || !DepositDrawers.TryGetValue(__instance, out DrawerContainer drawer)) return true;

            __result = false;
            if (!Holds(drawer, item.m_shared.m_name)) return false;

            int accepted = Math.Min(item.m_stack, itemdrawers.ItemDrawerPlugin.MaxItems - quantity(drawer));
            if (accepted <= 0) return false;

            Claim(drawer);
            accepted = drawer.AddItem(assignedItem(drawer).m_dropPrefab.name, accepted);
            if (accepted >= item.m_stack) __result = true;
            else item.m_stack -= accepted; // Valheim Plus passes the rest on, as with a partly full chest.
            return false;
        }

        private static bool Holds(DrawerContainer drawer, string itemName)
        {
            ItemDrop.ItemData item = assignedItem(drawer);
            return item != null && item.m_dropPrefab is object && item.m_shared.m_name == itemName;
        }
    }
}
