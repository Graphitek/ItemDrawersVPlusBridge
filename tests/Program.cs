using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

// Runs the bridge against the installed DLLs, outside the game. Calls that need the Unity engine are stubbed.
static class Program
{
    const string Game = @"D:\Steam\steamapps\common\Valheim";
    static int failed;

    static int Main()
    {
        string root = Environment.GetEnvironmentVariable("VALHEIM_DIR") ?? Game;
        string[] dirs =
        {
            root + @"\BepInEx\core", root + @"\valheim_Data\Managed",
            root + @"\BepInEx\plugins\ValheimPlus", root + @"\BepInEx\plugins\itemdrawers",
            root + @"\BepInEx\plugins\Jotunn"
        };
        AppDomain.CurrentDomain.AssemblyResolve += (s, a) => dirs
            .Select(d => Path.Combine(d, new AssemblyName(a.Name).Name + ".dll"))
            .Where(File.Exists).Select(Assembly.LoadFrom).FirstOrDefault();
        return Start(root);
    }

    // Separate, so game types load only once the resolver above is in place.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Start(string root) => Tests.Run(root);

    internal static void Check(string name, bool ok)
    {
        System.Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
        if (!ok) failed++;
    }

    internal static int Result() { System.Console.WriteLine(failed == 0 ? "ALL PASSED" : failed + " FAILED"); return failed; }
}

static class Stubs
{
    public static bool Owner = true;
    public static int Claims, Saves;
    public static bool Skip() => false;
    public static bool IsOwner(ref bool __result) { __result = Owner; return false; }
    public static bool Valid = true;
    public static bool IsValid(ref bool __result) { __result = Valid; return false; }
    public static bool Claim() { Claims++; Owner = true; return false; }
    public static bool Save() { Saves++; return false; }
    public static bool MaxItems(ref int __result) { __result = 9999; return false; }
    // Same effect as Item Drawers' AddItem, minus the prefab lookup.
    public static bool DrawerAdd(DrawerContainer __instance, int stack, ref int __result)
    {
        var q = AccessTools.FieldRefAccess<DrawerContainer, int>("_quantity");
        q(__instance) += stack;
        AccessTools.Method(typeof(DrawerContainer), "UpdateInventory").Invoke(__instance, null);
        AccessTools.Method(typeof(DrawerContainer), "OnContainerChanged").Invoke(__instance, null);
        __result = stack;
        return false;
    }
    public static bool PrefabName(ref string __result) { __result = "x"; return false; }
}

static class Tests
{
    static readonly AccessTools.FieldRef<DrawerContainer, int> Quantity = AccessTools.FieldRefAccess<DrawerContainer, int>("_quantity");
    static readonly AccessTools.FieldRef<DrawerContainer, ItemDrop.ItemData> Item = AccessTools.FieldRefAccess<DrawerContainer, ItemDrop.ItemData>("_item");

    static T Fake<T>() where T : UnityEngine.Object
    {
        var o = (T)FormatterServices.GetUninitializedObject(typeof(T));
        AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(o, new IntPtr(1));
        return o;
    }

    static ItemDrop.ItemData Data(string name, int stack)
    {
        var shared = (ItemDrop.ItemData.SharedData)FormatterServices.GetUninitializedObject(typeof(ItemDrop.ItemData.SharedData));
        shared.m_name = name;
        shared.m_maxStackSize = 50;
        return new ItemDrop.ItemData { m_shared = shared, m_stack = stack, m_quality = 1, m_dropPrefab = Fake<GameObject>() };
    }

    static DrawerContainer Drawer(string label, int count)
    {
        var d = Fake<DrawerContainer>();
        AccessTools.Field(typeof(DrawerContainer), "_nview").SetValue(d, Fake<ZNetView>());
        var inv = new Inventory("drawer", null, 1, 1);
        AccessTools.Field(typeof(Container), "m_inventory").SetValue(d, inv);
        inv.m_onChanged = (Action)Delegate.CreateDelegate(typeof(Action), d, AccessTools.Method(typeof(DrawerContainer), "OnInventoryChanged"));
        if (label == null) return d;
        Item(d) = Data(label, 1);
        Quantity(d) = count;
        if (count > 0) inv.GetAllItems().Add(Data(label, count));
        if (count > 0) inv.GetAllItems()[0].m_shared.m_maxStackSize = 9999;
        return d;
    }

    static void Stub(Harmony h, Type t, string method, string stub) =>
        h.Patch(AccessTools.Method(t, method), new HarmonyMethod(typeof(Stubs), stub));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Run(string root)
    {
        Assembly.LoadFrom(root + @"\BepInEx\plugins\ValheimPlus\ValheimPlus.dll");
        var h = new Harmony("bridge.test");
        ItemDrawersVPlusBridge.Bridge.Install(h);
        Program.Check("all patches applied to installed DLLs: " + h.GetPatchedMethods().Count(), h.GetPatchedMethods().Count() == 13);

        var stubs = new Harmony("stubs");
        Stub(stubs, typeof(ZNetView), "IsOwner", nameof(Stubs.IsOwner));
        Stub(stubs, typeof(ZNetView), "IsValid", nameof(Stubs.IsValid));
        Stub(stubs, typeof(ZNetView), "ClaimOwnership", nameof(Stubs.Claim));
        Stub(stubs, typeof(DrawerContainer), "Load", nameof(Stubs.Skip));
        Stub(stubs, typeof(DrawerContainer), "Save", nameof(Stubs.Save));
        Stub(stubs, typeof(DrawerContainer), "UpdateVisuals", nameof(Stubs.Skip));
        Stub(stubs, typeof(DrawerContainer), "AddItem", nameof(Stubs.DrawerAdd));
        Stub(stubs, typeof(Container), "Save", nameof(Stubs.Skip)); // Item Drawers skips this for drawers too
        stubs.Patch(AccessTools.PropertyGetter(typeof(itemdrawers.ItemDrawerPlugin), "MaxItems"), new HarmonyMethod(typeof(Stubs), nameof(Stubs.MaxItems)));
        stubs.Patch(AccessTools.PropertyGetter(typeof(UnityEngine.Object), "name"), new HarmonyMethod(typeof(Stubs), nameof(Stubs.PrefabName)));

        string cfg = Path.GetTempFileName();
        AccessTools.Property(typeof(BepInEx.Paths), "BepInExConfigPath").SetValue(null, cfg + ".core", null);
        var config = new ConfigFile(cfg, true);
        ItemDrawersVPlusBridge.BridgeConfig.Bind(config);
        Program.Check("config: smelter pull and deposit on", ItemDrawersVPlusBridge.BridgeConfig.Allows("Smelter", false) && ItemDrawersVPlusBridge.BridgeConfig.Allows("Smelter", true));
        config.TryGetEntry("Smelter", "PullFromDrawers", out ConfigEntry<bool> pull);
        pull.Value = false;
        Program.Check("config: switches are independent", !ItemDrawersVPlusBridge.BridgeConfig.Allows("Smelter", false) && ItemDrawersVPlusBridge.BridgeConfig.Allows("Smelter", true) && ItemDrawersVPlusBridge.BridgeConfig.Allows("Kiln", false));
        Program.Check("config: unknown stations never use drawers", !ItemDrawersVPlusBridge.BridgeConfig.Allows(null, false));
        Program.Check("config: fires cannot deposit", !ItemDrawersVPlusBridge.BridgeConfig.Allows("Fires", true));

        // Pull through Valheim Plus's own code.
        var assistant = AccessTools.TypeByName("ValheimPlus.InventoryAssistant");
        var remove = AccessTools.Method(assistant, "RemoveItemFromChest", new[] { typeof(Container), typeof(ItemDrop.ItemData), typeof(int) });
        var ore = Drawer("ore", 30);
        Stubs.Owner = false;
        Program.Check("pull: takes 10 of 30", (int)remove.Invoke(null, new object[] { ore, Data("ore", 1), 10 }) == 10 && Quantity(ore) == 20);
        Program.Check("pull: ownership claimed, then saved", Stubs.Claims == 1 && Stubs.Saves > 0);
        Program.Check("pull: takes only what is left", (int)remove.Invoke(null, new object[] { ore, Data("ore", 1), 50 }) == 20 && Quantity(ore) == 0);
        Program.Check("pull: emptied drawer keeps its label", Item(ore)?.m_shared.m_name == "ore" && ore.GetInventory().GetAllItems().Count == 0);

        // Deposit.
        var type = typeof(ItemDrawersVPlusBridge.Bridge);
        void Call(string m, params object[] a) => AccessTools.Method(type, m).Invoke(null, a);
        var chest = Fake<Container>();
        AccessTools.Field(typeof(Container), "m_inventory").SetValue(chest, new Inventory("chest", null, 2, 2));
        var coal = Drawer("coal", 0);
        var blank = Drawer(null, 0);
        var full = Drawer("bar", 9999);
        var nearly = Drawer("bar", 9997);
        var list = new List<Container> { chest, coal, blank, full, nearly };
        Call("BeginDeposit");
        Call("FilterDeposit", list, true);
        Program.Check("deposit: drawers come before chests", list.Count == 5 && list[4] == (object)chest);
        Program.Check("deposit: emptied drawer reports its label only", coal.GetInventory().HaveItem("coal") && !coal.GetInventory().HaveItem("bar"));
        Program.Check("deposit: wrong item refused by emptied drawer", !coal.GetInventory().AddItem(Data("bar", 1)) && Quantity(coal) == 0);
        Program.Check("deposit: unassigned drawer refuses", !blank.GetInventory().AddItem(Data("bar", 1)) && Quantity(blank) == 0);
        Program.Check("deposit: emptied drawer takes its own item", coal.GetInventory().AddItem(Data("coal", 3)) && Quantity(coal) == 3);
        AccessTools.Method(assistant, "ConveyContainerToNetwork").Invoke(null, new object[] { coal });
        Program.Check("deposit: count unchanged by Valheim Plus's save", Quantity(coal) == 3);
        Program.Check("deposit: full drawer refuses", !full.GetInventory().AddItem(Data("bar", 1)) && Quantity(full) == 9999);
        var five = Data("bar", 5);
        Program.Check("deposit: partial fit leaves the rest", !nearly.GetInventory().AddItem(five) && five.m_stack == 3 && Quantity(nearly) == 9999);
        Call("EndDeposit");
        Program.Check("outside deposits: game behaviour untouched", !Drawer("coal", 0).GetInventory().HaveItem("coal"));

        // Emptied by a player: Item Drawers leaves an entry with a count of 0.
        var meat = Drawer("meat", 2);
        void SetCount(DrawerContainer d, int n)
        {
            Quantity(d) = n;
            AccessTools.Method(typeof(DrawerContainer), "UpdateInventory").Invoke(d, null);
        }
        Call("RememberForCooking", new List<Container> { meat });
        SetCount(meat, 0);
        Program.Check("cooking: an emptied drawer would otherwise look stocked", meat.GetInventory().HaveItem("meat"));
        Call("BeginCooking");
        Program.Check("cooking: no free food from an emptied drawer", !meat.GetInventory().HaveItem("meat"));
        SetCount(meat, 2);
        Program.Check("cooking: a stocked drawer still works", meat.GetInventory().HaveItem("meat") && !meat.GetInventory().HaveItem("fish"));
        Stubs.Valid = false;
        Program.Check("cooking: no free food from a destroyed drawer", !meat.GetInventory().HaveItem("meat"));
        Call("EndCooking");

        var gonePull = new List<Container> { meat, chest };
        var goneDeposit = new List<Container> { meat, chest };
        Call("FilterPull", gonePull, true);
        Call("FilterDeposit", goneDeposit, true);
        Program.Check("destroyed drawer: no pull or deposit", gonePull.Count == 1 && goneDeposit.Count == 1);
        Stubs.Valid = true;

        // Relabelled: cleared with the hotkey, then given another item.
        var relabelled = Drawer("coal", 0);
        AccessTools.Method(typeof(DrawerContainer), "Clear").Invoke(relabelled, null);
        Call("BeginDeposit");
        Call("FilterDeposit", new List<Container> { relabelled }, true);
        Program.Check("relabelled: cleared drawer takes nothing", !relabelled.GetInventory().AddItem(Data("coal", 1)));
        Item(relabelled) = Data("bar", 1);
        Program.Check("relabelled: takes the new item, not the old", !relabelled.GetInventory().AddItem(Data("coal", 1)) && relabelled.GetInventory().AddItem(Data("bar", 1)) && Quantity(relabelled) == 1);
        Call("EndDeposit");

        var off = new List<Container> { coal, chest };
        Call("FilterPull", off, false);
        Program.Check("switched off: only chests remain", off.Count == 1 && off[0] == (object)chest);

        // Threshold still sees drawers that may not be pulled from.
        var searched = new List<Container>();
        AccessTools.Field(type, "filteredSearch").SetValue(null, searched);
        ((List<Container>)AccessTools.Field(type, "HiddenDrawers").GetValue(null)).Add(coal);
        var counted = (List<ItemDrop.ItemData>)AccessTools.Method(assistant, "GetNearbyChestItemsByContainerList").Invoke(null, new object[] { searched });
        Program.Check("threshold: counts coal in a drawer the kiln may not use", counted.Sum(i => i.m_stack) == 3);

        File.Delete(cfg);
        File.Delete(cfg + ".core");
        SyncTests.Run();
        return Program.Result();
    }
}
