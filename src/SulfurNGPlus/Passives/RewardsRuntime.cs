using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Items;
using PerfectRandom.Sulfur.Core.LevelGeneration;
using SulfurNGPlus.Profiles;
using SulfurNGPlus.Rules;
using UnityEngine;

namespace SulfurNGPlus.Passives;

internal sealed class DropContext
{
    public LootManager Manager { get; }
    public Vector3 Position { get; }
    public Room Room { get; }
    public bool DropDisabledMoney { get; }
    public bool FromBreakable { get; }
    public bool BonusApplied { get; set; }
    public double TargetChance { get; set; }

    public DropContext(LootManager manager, Vector3 position, Room room, bool dropDisabledMoney, bool fromBreakable)
    {
        Manager = manager;
        Position = position;
        Room = room;
        DropDisabledMoney = dropDisabledMoney;
        FromBreakable = fromBreakable;
    }
}

// One fail-closed group for all four passive bonuses. Every bonus reads the
// immutable active campaign selection. If any signature or IL pattern fails,
// the entire group is removed, so the Book and departure gate block positive
// ranks instead of promising passive rewards that cannot be applied.
internal sealed partial class RewardsRuntime
{
    private static RewardsRuntime? active;
    private readonly Plugin owner;
    private readonly Harmony patches = new("sulfur.ngplus.core.rewards");
    private readonly RewardTelemetry telemetry = new();
    private readonly Stack<DropContext> drops = new();
    private readonly HashSet<string> failures = new();
    private MethodInfo? getCombinedTable, getBreakableTable, selectItemsFromTable, spawnSelectedItems;
    private bool installed;
    private int syntheticXpFrame = -1;
    private int itemRolls, extraItemDraws, sulfEvents, sulfCoinsAdded, rareAdjusted, xpEvents;
    private double xpBonusAdded;

    public RewardsRuntime(Plugin owner) => this.owner = owner;
    public bool Installed => installed;
    public void ResetTelemetry() => telemetry.Reset();
    public object Snapshot() => BuildSnapshot();

    public bool Install()
    {
        active = this;
        try
        {
            var lootSix = AccessTools.Method(typeof(LootManager), "SpawnLootFromKillOrDestroy",
                new[] { typeof(Vector3), typeof(Room), typeof(int?), typeof(bool), typeof(bool), typeof(bool) });
            var coins = AccessTools.Method(typeof(LootManager), "SpawnCoinsDelayed",
                new[] { typeof(int), typeof(Vector3), typeof(Room), typeof(float) });
            var select = AccessTools.Method(typeof(LootManager), nameof(LootManager.SelectItemsFromTable),
                new[] { typeof(LootTable) });
            var addXp = AccessTools.Method(typeof(InventoryItem), nameof(InventoryItem.AddExperience), new[] { typeof(float) });
            var devType = AccessTools.TypeByName("PerfectRandom.Sulfur.Core.DevTools.DevToolsManager");
            var devXp = devType == null ? null : AccessTools.Method(devType, "AddExperienceToCurrentWeapon", Type.EmptyTypes);
            getCombinedTable = AccessTools.Method(typeof(LootManager), "GetCombinedTable", new[] { typeof(bool) });
            getBreakableTable = AccessTools.Method(typeof(LootManager), "GetBreakableLootTable", Type.EmptyTypes);
            selectItemsFromTable = AccessTools.Method(typeof(LootManager), nameof(LootManager.SelectItemsFromTable),
                new[] { typeof(LootTable) });
            spawnSelectedItems = AccessTools.Method(typeof(LootManager), "SpawnSelectedItems",
                new[] { typeof(List<ItemDefinition>), typeof(Vector3), typeof(Room), typeof(bool) });
            if (lootSix == null || coins == null || select == null || addXp == null || devXp == null ||
                getCombinedTable == null || getBreakableTable == null || selectItemsFromTable == null ||
                spawnSelectedItems == null)
                throw new MissingMethodException("One or more native reward paths could not be resolved.");

            ItemDropPatch.ScaleChance = ScaleDropChance;
            RareLootPatch.Adjust = AdjustRareTicket;
            patches.Patch(lootSix, prefix: Method(nameof(LootPrefix)), postfix: Method(nameof(LootPostfix)),
                transpiler: new HarmonyMethod(typeof(ItemDropPatch), nameof(ItemDropPatch.Transpiler)));
            patches.Patch(coins, prefix: Method(nameof(CoinsPrefix)));
            patches.Patch(select, transpiler: new HarmonyMethod(typeof(RareLootPatch), nameof(RareLootPatch.Transpiler)));
            patches.Patch(addXp, prefix: Method(nameof(ExperiencePrefix)));
            patches.Patch(devXp, prefix: Method(nameof(SyntheticExperiencePrefix)));
            InstallBonusLoot(getCombinedTable);

            installed = true;
            owner.RewardLog("event=rewards_hooks_ready source=native passive=4 itemDrop sulf rareLoot weaponXp");
            return true;
        }
        catch (Exception e)
        {
            Uninstall();
            Fail("install", e);
            return false;
        }
    }

    public void Uninstall()
    {
        installed = false;
        ItemDropPatch.ScaleChance = value => value;
        RareLootPatch.Adjust = (ticket, expanded, totalWeight) => ticket;
        drops.Clear();
        if (advanced != null) UnityEngine.Object.Destroy(advanced);
        advanced = null;
        try { patches.UnpatchSelf(); }
        catch (Exception e) { Fail("unpatch", e); }
        if (ReferenceEquals(active, this)) active = null;
    }

    private static HarmonyMethod Method(string name) => new(typeof(RewardsRuntime), name);
    private static double NextRandom() => UnityEngine.Random.value;

    private void Fail(string hook, Exception error)
    {
        if (!failures.Add(hook)) return;
        var detail = (error.GetBaseException().Message ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('"', '\'');
        if (detail.Length > 240) detail = detail.Substring(0, 240);
        owner.RewardError($"event=reward_hook_error hook={hook} reason={error.GetType().Name} detail=\"{detail}\"");
    }

    private bool TrySelection(out SinSelection selection)
    {
        selection = null!;
        if (!installed) return false;
        var plugin = Plugin.Current;
        if (plugin == null || !plugin.Ready) return false;
        var running = plugin.RunningCampaign;
        if (running?.Active == null) return false;
        var gm = GameManager.Instance;
        if (gm == null || gm.IsEndless) return false;
        selection = running.Active.Selection;
        return true;
    }

    // ---------- Normal loot probability and excess item-only draws ----------

    private void PushDrop(LootManager manager, Vector3 position, Room room, bool dropDisabledMoney, bool fromBreakable) =>
        drops.Push(new DropContext(manager, position, room, dropDisabledMoney, fromBreakable));

    private float ScaleDropChance(float originalChance)
    {
        if (drops.Count == 0 || !TrySelection(out var selection) || !(originalChance > 0f) ||
            float.IsInfinity(originalChance)) return originalChance;
        double factor = selection.Rewards.ItemDropFactor;
        if (!(factor > 1.0)) return originalChance;
        double nativeProbability = Math.Min(1.0, originalChance);
        double target = RewardMath.TargetDropChance(originalChance, factor);
        if (!(target > nativeProbability)) return originalChance;
        var context = drops.Peek();
        context.BonusApplied = true;
        context.TargetChance = target;
        itemRolls++;
        telemetry.Record("item_drop_chance", (float)nativeProbability, (float)target);
        return RewardMath.CappedChance(target);
    }

    private void FinishDrop()
    {
        if (drops.Count == 0) return;
        var context = drops.Pop();
        if (!context.BonusApplied || !(context.TargetChance > 1.0)) return;
        int extra = RewardMath.ExtraItemDraws(context.TargetChance, NextRandom);
        if (extra <= 0) return;
        extraItemDraws += extra;
        for (int i = 0; i < extra; i++) SpawnExtraItem(context);
    }

    private void SpawnExtraItem(DropContext context)
    {
        object? table = context.FromBreakable
            ? getBreakableTable!.Invoke(context.Manager, null)
            : getCombinedTable!.Invoke(context.Manager, new object[] { true });
        if (table == null) return;
        // Use the same item transaction as native drops so cooldowns and luck
        // costs are preserved. Skip an empty selection instead of falling back
        // to coins/ammo: excess draws are item-only.
        var items = (List<ItemDefinition>?)selectItemsFromTable!.Invoke(context.Manager, new[] { table });
        if (items == null || items.Count == 0) return;
        spawnSelectedItems!.Invoke(context.Manager, new object[] { items, context.Position, context.Room, context.DropDisabledMoney });
    }

    private static void LootPrefix(LootManager __instance, Vector3 __0, Room __1, int? __2, bool __3, bool __4, bool __5)
    {
        var runtime = active;
        if (runtime == null) return;
        try { runtime.PushDrop(__instance, __0, __1, __4, __5); }
        catch (Exception e) { runtime.Fail("loot_prefix", e); }
    }

    private static void LootPostfix()
    {
        var runtime = active;
        if (runtime == null) return;
        try { runtime.FinishDrop(); }
        catch (Exception e) { runtime.Fail("loot_postfix", e); }
    }

    // ---------- SULF amount (natural coin drops only) ----------

    private int ScaleCoinAmount(int amount)
    {
        if (!(amount > 0) || !TrySelection(out var selection)) return amount;
        double factor = selection.Rewards.SulfFactor;
        if (!(factor > 1.0)) return amount;
        int scaled = RewardMath.StochasticRound(amount, factor, NextRandom);
        if (scaled != amount)
        {
            sulfEvents++;
            sulfCoinsAdded += scaled - amount;
            telemetry.Record("sulf_amount", amount, scaled);
        }
        return scaled;
    }

    private static void CoinsPrefix(ref int __0)
    {
        var runtime = active;
        if (runtime == null) return;
        try { __0 = runtime.ScaleCoinAmount(__0); }
        catch (Exception e) { runtime.Fail("coins", e); }
    }

    // Dedicated weapon tables use half the Sin bonus. Mixed tables retain
    // the original non-weapon rule, including the quest exclusion.

    private int AdjustRareTicket(int ticket, IList expanded, int totalWeight)
    {
        if (!TrySelection(out var selection) || expanded == null || totalWeight <= 0 ||
            expanded.Count != totalWeight || ticket < 0 || ticket >= totalWeight) return ticket;
        double factor = selection.Rewards.RareLootFactor;
        if (!(factor > 1.0)) return ticket;

        bool weapons = true;
        foreach (var entry in expanded)
            if (!(entry is ItemDefinition definition) || definition.ItemType != ItemType.Weapon)
            {
                weapons = false;
                break;
            }
        if (weapons) factor = selection.Rewards.RareWeaponFactor;
        var rare = new List<int>(totalWeight);
        var ordinary = new List<int>(totalWeight);
        for (int i = 0; i < expanded.Count; i++)
        {
            var item = expanded[i] as ItemDefinition;
            bool eligibleRare = item != null && (weapons || item.ItemType != ItemType.Weapon) &&
                item.ItemType != ItemType.Quest && item.itemQuality >= ItemQuality.Rare;
            (eligibleRare ? rare : ordinary).Add(i);
        }
        if (rare.Count == 0 || ordinary.Count == 0) return ticket;
        int nativeRare = rare.Count;
        if (weapons)
        {
            // Avoid rounding away the bonus on small weapon tables.
            double chance = Math.Min(1, factor * nativeRare / totalWeight);
            var group = NextRandom() < chance || chance >= 1 ? rare : ordinary;
            rareAdjusted++;
            telemetry.Record("rare_weapon_chance", (float)nativeRare / totalWeight, (float)chance);
            return group[UnityEngine.Random.Range(0, group.Count)];
        }
        int threshold = RewardMath.AdjustedRareTicketThreshold(totalWeight, nativeRare, factor);
        if (threshold <= nativeRare) return ticket;
        if (threshold > totalWeight) threshold = totalWeight;

        int picked;
        if (ticket < threshold)
        {
            // Native ticket chooses the group; a fresh within-group draw preserves
            // original relative weights instead of smearing the new total across
            // an unrelated ordering of the expanded ticket list.
            int within = UnityEngine.Random.Range(0, rare.Count);
            picked = rare[within];
        }
        else
        {
            int within = UnityEngine.Random.Range(0, ordinary.Count);
            picked = ordinary[within];
        }
        rareAdjusted++;
        telemetry.Record("rare_loot_chance", (float)nativeRare / totalWeight, (float)threshold / totalWeight);
        return picked;
    }

    // ---------- Earned player weapon XP ----------

    private float ScaleExperience(float baseXp)
    {
        if (syntheticXpFrame == Time.frameCount || !(baseXp > 0f) || float.IsInfinity(baseXp) ||
            !TrySelection(out var selection)) return baseXp;
        float scaled = RewardMath.ScaleWeaponXp(baseXp, selection.Rewards.WeaponXpFactor);
        if (scaled != baseXp)
        {
            xpEvents++;
            xpBonusAdded += scaled - baseXp;
            telemetry.Record("weapon_xp", baseXp, scaled);
        }
        return scaled;
    }

    private static void ExperiencePrefix(InventoryItem __instance, ref float __0)
    {
        var runtime = active;
        if (runtime == null || __instance.IsThrowable || __instance.weaponDefinition == null ||
            __instance.weaponDefinition.IsMelee) return;
        try { __0 = runtime.ScaleExperience(__0); }
        catch (Exception e) { runtime.Fail("weapon_xp", e); }
    }

    private static void SyntheticExperiencePrefix()
    {
        var runtime = active;
        if (runtime != null) runtime.syntheticXpFrame = Time.frameCount;
    }

    // ---------- Diagnostics ----------

    private object BuildSnapshot()
    {
        SinSelection? selection = TrySelection(out var s) ? s : null;
        return new
        {
            installed,
            hooks = new { itemDrops = installed, sulf = installed, rareLoot = installed, weaponXp = installed },
            activeSnapshotSin = selection?.Sin,
            factors = new
            {
                itemDrop = selection == null ? (double?)null : selection.Rewards.ItemDropFactor,
                sulf = selection == null ? (double?)null : selection.Rewards.SulfFactor,
                rareLoot = selection == null ? (double?)null : selection.Rewards.RareLootFactor,
                weaponXp = selection == null ? (double?)null : selection.Rewards.WeaponXpFactor
            },
            counters = new
            {
                itemDropRolls = itemRolls,
                extraItemDraws,
                sulfAmountEvents = sulfEvents,
                sulfCoinsAdded,
                rareSelectionsAdjusted = rareAdjusted,
                weaponXpEvents = xpEvents,
                weaponXpBonusAdded = xpBonusAdded
            },
            samples = telemetry.Snapshot(),
            hookErrors = failures.ToArray()
        };
    }
}

internal sealed class RewardTelemetry
{
    internal sealed class Sample
    {
        public long Count { get; set; }
        public float LastBefore { get; set; }
        public float LastAfter { get; set; }
    }

    private readonly Dictionary<string, Sample> samples = new();

    public void Record(string key, float before, float after)
    {
        if (!samples.TryGetValue(key, out var sample)) samples[key] = sample = new Sample();
        sample.Count++;
        sample.LastBefore = before;
        sample.LastAfter = after;
    }

    public void Reset() => samples.Clear();

    public Dictionary<string, Sample> Snapshot() =>
        samples.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value);
}
