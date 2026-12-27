using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Items;
using UnityEngine;

namespace SulfurNGPlus.Passives;

internal sealed partial class RewardsRuntime
{
    private LootTable? advanced;

    private void InstallBonusLoot(MethodInfo combined)
    {
        var decide = AccessTools.Method(typeof(LootManager), "GetLootTypeDecision", new[] { typeof(bool) });
        var cooldown = AccessTools.Method(typeof(LootManager), "SetDropOnCooldown", new[] { typeof(ItemType) });
        var leave = AccessTools.Method(typeof(LootManager), "SetCooldownsOnLeaveChurch", Type.EmptyTypes);
        if (decide == null || cooldown == null || leave == null ||
            AccessTools.Field(typeof(LootManager), "dropCooldowns")?.FieldType != typeof(float[]))
            throw new MissingMethodException("Bonus loot paths unavailable.");
        patches.Patch(decide, transpiler: Method(nameof(WeightTranspiler)));
        patches.Patch(combined, postfix: Method(nameof(ScrollPostfix)));
        patches.Patch(cooldown, postfix: Method(nameof(CooldownPostfix)));
        patches.Patch(leave, postfix: Method(nameof(DeparturePostfix)));
    }

    // Extend only the local ticket list before the native random draw.
    // A category absent due to cooldown stays absent.
    private static IEnumerable<CodeInstruction> WeightTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var count = AccessTools.PropertyGetter(typeof(List<ItemType>), "Count");
        var range = AccessTools.Method(typeof(UnityEngine.Random), "Range", new[] { typeof(int), typeof(int) });
        var matches = Enumerable.Range(0, code.Count - 1)
            .Where(i => code[i].Calls(count) && code[i + 1].Calls(range)).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException("Expected one bonus category draw.");
        code.Insert(matches[0], new CodeInstruction(OpCodes.Call,
            AccessTools.Method(typeof(RewardsRuntime), nameof(ExtendTickets))));
        return code;
    }

    private static List<ItemType> ExtendTickets(List<ItemType> tickets)
    {
        var runtime = active;
        if (runtime == null || !runtime.TrySelection(out var selection) || selection.Sin == 0) return tickets;
        var rewards = selection.Rewards;
        if (tickets.Contains(ItemType.Weapon))
            for (int i = 0; i < rewards.ExtraWeaponWeight; i++) tickets.Add(ItemType.Weapon);
        if (tickets.Contains(ItemType.Enchantment))
            for (int i = 0; i < rewards.ExtraScrollWeight; i++) tickets.Add(ItemType.Enchantment);
        return tickets;
    }

    private static void CooldownPostfix(ItemType __0, float[] ___dropCooldowns)
    {
        if (__0 != ItemType.Weapon && __0 != ItemType.Enchantment) return;
        var runtime = active;
        if (runtime != null && runtime.TrySelection(out var selection) && selection.Sin > 0)
            ___dropCooldowns[(int)__0] *= selection.Rewards.DropCooldownFactor;
    }

    private static void DeparturePostfix(float[] ___dropCooldowns)
    {
        var runtime = active;
        if (runtime == null || !runtime.TrySelection(out var selection) || selection.Sin == 0) return;
        float factor = selection.Rewards.DepartureCooldownFactor;
        ___dropCooldowns[(int)ItemType.Weapon] *= factor;
        ___dropCooldowns[(int)ItemType.Enchantment] *= factor;
        ___dropCooldowns[(int)ItemType.EnchantmentOil] *= factor;
    }

    private static void ScrollPostfix(bool __0, ref LootTable __result)
    {
        var runtime = active;
        if (!__0 || runtime == null || __result == null) return;
        try
        {
            if (!runtime.TrySelection(out var selection) || selection.Sin == 0 ||
                __result != GameManager.Instance.Settings.LootSettings.enchantmentLootTable ||
                NextRandom() >= selection.Rewards.AdvancedScrollChance) return;
            if (runtime.advanced == null) runtime.advanced = BuildAdvancedTable(__result);
            if (runtime.advanced.entries.Any(e => e.lootItem != null && e.lootItem.AllowedInGame))
                __result = runtime.advanced;
        }
        catch (Exception e) { runtime.Fail("advanced_scroll", e); }
    }

    private static LootTable BuildAdvancedTable(LootTable basic)
    {
        var excluded = new HashSet<ItemDefinition>(basic.entries.Select(e => e.lootItem));
        var full = Resources.FindObjectsOfTypeAll<LootTable>()
            .FirstOrDefault(t => t.name == "Loot_Full_Global_Enchantments");
        var entries = new List<LootEntry>();
        if (full != null)
            entries.AddRange(full.entries.Where(e => e.lootItem != null && !excluded.Contains(e.lootItem)));
        else
        {
            // The full table may not be resident in early environments. These
            // are the non-basic IDs and weights from the startup bundle.
            ushort[] ids = { 45,1064,83,84,85,97,98,100,1061,1062,1087,132,138,1020,166,
                167,1059,1067,184,186,1060,1090,208,218,219,220,1019,227,231,243,1018,
                247,271,1089,283,286,1068,1102,300,1066,304,1063,316,1088 };
            foreach (ushort id in ids)
            {
                var item = new ItemId(id).GetAsset();
                if (item != null && item.ItemType == ItemType.Enchantment && !excluded.Contains(item))
                    entries.Add(new LootEntry { lootItem = item, lootWeight = id == 186 ? 38 : 1 });
            }
        }
        var table = ScriptableObject.CreateInstance<LootTable>();
        table.name = "NGPlus_AdvancedScrolls";
        table.entries = entries;
        return table;
    }
}
