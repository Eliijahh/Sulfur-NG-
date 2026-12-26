using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Items;
using PerfectRandom.Sulfur.Core.LevelGeneration;
using PerfectRandom.Sulfur.Core.Stats;
using PerfectRandom.Sulfur.Core.World;
using SulfurNGPlus.Profiles;
using SulfurNGPlus.Rules;
using ItemDescription = PerfectRandom.Sulfur.Core.UI.ItemDescription.ItemDescription;
using UnityEngine;

namespace SulfurNGPlus.Weapons;

internal sealed class WeaponBinding
{
    public Guid Id { get; }
    public EnhancementTier Tier { get; }
    public bool IsNew { get; set; }

    public WeaponBinding(Guid id, EnhancementTier tier, bool isNew)
    {
        Id = id;
        Tier = tier;
        IsNew = isNew;
    }

    public WeaponBinding Copy(bool clearNew = false) => new(Id, Tier, clearNew ? false : IsNew);
}

// Instance identity and enhancement tiers for rank-capable guns. Bindings are
// held on the live objects and persisted only in a hash-paired sidecar.
internal sealed class WeaponRuntime
{
    private static WeaponRuntime? active;
    private static readonly ConditionalWeakTable<Pickup, WeaponBinding> PickupBindings = new();
    private static readonly ConditionalWeakTable<InventoryData, WeaponBinding> DataBindings = new();
    private static readonly ConditionalWeakTable<InventoryItem, WeaponBinding> ItemBindings = new();
    private static readonly FieldInfo? PickupText = AccessTools.Field(typeof(Pickup), "itemText");
    private static readonly FieldInfo? PickupItem = AccessTools.Field(typeof(Pickup), "ItemSO");
    private static readonly FieldInfo? DescTitleFull = AccessTools.Field(typeof(ItemDescription), "titleTextFull");
    private static readonly FieldInfo? DescTitleShort = AccessTools.Field(typeof(ItemDescription), "titleTextShort");
    private static readonly FieldInfo? DescFlavor = AccessTools.Field(typeof(ItemDescription), "flavorText");
    private static readonly FieldInfo? FlavorTextComp = AccessTools.Field(typeof(PerfectRandom.Sulfur.Core.ItemDescriptionText), "textComp");

    private readonly Plugin owner;
    private readonly ProfileStore profiles;
    private readonly WeaponStore store;
    private readonly Harmony patches = new("sulfur.ngplus.core.weapons");
    private readonly HashSet<string> failures = new();
    private int lootDepth;
    private Pickup? pickupScope;
    private InventoryItem? dropSource;
    private bool installed;
    private int rolled, loaded, saved;
    private string? lastError;

    private sealed class WriteContext
    {
        public string Path = "";
        public string Sha256 = "";
        public int Slot;
        public bool Backup;
        public bool CallbackError;
        public bool HadFile;
        public DateTime LastWrite;
        public long Length;
        public string BeforeHash = "";
        public WeaponSidecar? Sidecar;
        public SaveResults? LastResult;
        public int Callbacks;
    }

    public WeaponRuntime(Plugin owner, ProfileStore profiles, WeaponStore store)
    {
        this.owner = owner;
        this.profiles = profiles;
        this.store = store;
    }

    public bool Installed => installed;
    public void ArchiveSlot(int slot)
    {
        try { store.Archive(slot); }
        catch (Exception e) { Fail("archive", e); }
    }

    public bool Install()
    {
        active = this;
        try
        {
            if (PickupText == null || DescTitleFull == null || DescTitleShort == null || DescFlavor == null || FlavorTextComp == null)
                throw new MissingFieldException("Weapon UI display fields.");
            var spawn = AccessTools.Method(typeof(InteractionManager), nameof(InteractionManager.SpawnPickup),
                new[] { typeof(Vector3), typeof(bool), typeof(ItemDefinition), typeof(Room), typeof(InventoryData), typeof(Container), typeof(float) })
                ?? throw new MissingMethodException("InteractionManager.SpawnPickup");
            var setupAndSpawn = AccessTools.Method(typeof(Pickup), nameof(Pickup.SetupAndSpawn),
                new[] { typeof(Vector3), typeof(bool), typeof(ItemDefinition), typeof(Room), typeof(InventoryData), typeof(Container), typeof(float) })
                ?? throw new MissingMethodException("Pickup.SetupAndSpawn");
            var pickup = AccessTools.Method(typeof(InteractionManager), "ExecutePickup", new[] { typeof(Pickup) })
                ?? throw new MissingMethodException("InteractionManager.ExecutePickup");
            var itemSetup = AccessTools.Method(typeof(InventoryItem), nameof(InventoryItem.Setup),
                new[] { typeof(Vector2), typeof(ItemDefinition), typeof(ItemGrid), typeof(int), typeof(int), typeof(InventoryData), typeof(bool) })
                ?? throw new MissingMethodException("InventoryItem.Setup(full)");
            var dummySetup = AccessTools.Method(typeof(InventoryItem), nameof(InventoryItem.Setup), new[] { typeof(ItemDefinition) })
                ?? throw new MissingMethodException("InventoryItem.Setup(ItemDefinition)");
            var setupStats = AccessTools.Method(typeof(InventoryItem), "SetupStats", new[] { typeof(InventoryData) })
                ?? throw new MissingMethodException("InventoryItem.SetupStats");
            var drop = AccessTools.Method(typeof(InventoryItem), nameof(InventoryItem.DropFromPlayer), Type.EmptyTypes)
                ?? throw new MissingMethodException("InventoryItem.DropFromPlayer");
            var serialized = AccessTools.Method(typeof(InventoryItem), nameof(InventoryItem.GetSerialized), Type.EmptyTypes)
                ?? throw new MissingMethodException("InventoryItem.GetSerialized");
            var baseStats = AccessTools.Method(typeof(ItemStats), nameof(ItemStats.SetBaseAttributes), new[] { typeof(InventoryItem) })
                ?? throw new MissingMethodException("ItemStats.SetBaseAttributes(InventoryItem)");
            var caliber = AccessTools.Method(typeof(InventoryItem), "ChangeWeaponCaliber", new[] { typeof(CaliberTypes) })
                ?? throw new MissingMethodException("InventoryItem.ChangeWeaponCaliber");
            var exp = AccessTools.Method(typeof(InventoryItem), "GetRankLevelProgress", Type.EmptyTypes)
                ?? throw new MissingMethodException("InventoryItem.GetRankLevelProgress");
            var expNorm = AccessTools.Method(typeof(InventoryItem), "GetRankLevelProgressNormalized", Type.EmptyTypes)
                ?? throw new MissingMethodException("InventoryItem.GetRankLevelProgressNormalized");
            var isMax = AccessTools.Method(typeof(InventoryItem), "get_IsMaxRank", Type.EmptyTypes)
                ?? throw new MissingMethodException("InventoryItem.get_IsMaxRank");
            var desc = AccessTools.Method(typeof(ItemDescription), nameof(ItemDescription.Setup), new[] { typeof(InventoryItem) })
                ?? throw new MissingMethodException("ItemDescription.Setup(InventoryItem)");
            var kill = AccessTools.Method(typeof(LootManager), "SpawnLootFromKillOrDestroy",
                new[] { typeof(Vector3), typeof(Room), typeof(int?), typeof(bool), typeof(bool), typeof(bool) })
                ?? throw new MissingMethodException("LootManager.SpawnLootFromKillOrDestroy(6)");
            var lootFrom = AccessTools.Method(typeof(LootManager), "SpawnLootFrom", new[] { typeof(LootTable), typeof(Vector3), typeof(Room) })
                ?? throw new MissingMethodException("LootManager.SpawnLootFrom(table)");
            var write = AccessTools.Method(typeof(FileAccess_PC), nameof(FileAccess_PC.WriteToDisk),
                new[] { typeof(string), typeof(SulfurSaveState), typeof(Action<SaveResults>) })
                ?? throw new MissingMethodException("FileAccess_PC.WriteToDisk(string)");
            var read = AccessTools.Method(typeof(SulfurSaveState), nameof(SulfurSaveState.ReadFromDisk),
                new[] { typeof(int), typeof(bool) })
                ?? throw new MissingMethodException("SulfurSaveState.ReadFromDisk");

            patches.Patch(spawn, postfix: Method(nameof(SpawnPickupPostfix)));
            patches.Patch(setupAndSpawn, prefix: Method(nameof(PickupSetupPrefix)), postfix: Method(nameof(PickupSetupPostfix)));
            patches.Patch(pickup, prefix: Method(nameof(PickupPrefix)), postfix: Method(nameof(PickupPostfix)));
            patches.Patch(itemSetup, prefix: Method(nameof(ItemSetupPrefix)));
            patches.Patch(dummySetup, prefix: Method(nameof(DummySetupPrefix)));
            patches.Patch(setupStats, postfix: Method(nameof(SetupStatsPostfix)));
            patches.Patch(drop, prefix: Method(nameof(DropPrefix)), postfix: Method(nameof(DropPostfix)), finalizer: Method(nameof(DropFinalizer)));
            patches.Patch(serialized, postfix: Method(nameof(SerializedPostfix)));
            patches.Patch(baseStats, postfix: Method(nameof(BaseStatsPostfix)));
            patches.Patch(caliber, postfix: Method(nameof(CaliberPostfix)));
            patches.Patch(exp, postfix: Method(nameof(RankProgressPostfix)));
            patches.Patch(expNorm, postfix: Method(nameof(RankNormalizedPostfix)));
            patches.Patch(isMax, postfix: Method(nameof(IsMaxPostfix)));
            patches.Patch(desc, postfix: Method(nameof(DescriptionPostfix)));
            patches.Patch(kill, prefix: Method(nameof(LootPrefix)), postfix: AfterRewards(nameof(LootPostfix)));
            patches.Patch(lootFrom, prefix: Method(nameof(LootPrefix)), postfix: Method(nameof(LootPostfix)));
            patches.Patch(write, prefix: Method(nameof(WritePrefix)), postfix: Method(nameof(WritePostfix)));
            patches.Patch(read, postfix: Method(nameof(ReadPostfix)));

            installed = true;
            owner.WeaponLog("event=weapon_hooks_ready source=native binding=instance sidecar=hash-paired tiers=Standard,+1,+2,+3,+4");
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
        try { patches.UnpatchSelf(); }
        catch (Exception e) { Fail("unpatch", e); }
        if (ReferenceEquals(active, this)) active = null;
    }

    private static HarmonyMethod Method(string name) => new(typeof(WeaponRuntime), name);
    private static HarmonyMethod AfterRewards(string name)
    {
        var method = Method(name);
        method.after = new[] { "sulfur.ngplus.core.rewards" };
        return method;
    }

    private void Fail(string hook, Exception error)
    {
        if (!failures.Add(hook)) return;
        var detail = (error.GetBaseException().Message ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('"', '\'');
        if (detail.Length > 240) detail = detail.Substring(0, 240);
        lastError = $"{hook}: {error.GetType().Name}";
        owner.WeaponError($"event=weapon_hook_error hook={hook} reason={error.GetType().Name} detail=\"{detail}\"");
    }

    internal object Snapshot()
    {
        var plugin = Plugin.Current;
        return new
        {
            installed,
            sidecar = "native-sha256-paired",
            profileGeneration = plugin?.CurrentProfile?.Progress.SlotGeneration,
            rolls = rolled,
            itemsRestoredFromSidecar = loaded,
            sidecarWrites = saved,
            lastError,
            hookErrors = failures.ToArray(),
            trackedPickups = "live",
            storageDirectory = "BepInEx/config/SulfurNGPlus/saves/weapons"
        };
    }

    private bool TryActive(out SinSelection selection)
    {
        selection = null!;
        if (!installed) return false;
        var plugin = Plugin.Current;
        if (plugin == null || !plugin.Ready) return false;
        var session = plugin.RunningCampaign;
        if (session?.Active == null) return false;
        var gm = GameManager.Instance;
        if (gm == null || gm.IsEndless) return false;
        selection = session.Active.Selection;
        return true;
    }

    private static bool IsEligible(ItemDefinition? definition) =>
        definition is WeaponSO weapon && definition.HasRank && !weapon.IsMelee && !weapon.IsThrowable;

    private static WeaponBinding? BindingFor(InventoryData? data) =>
        data != null && DataBindings.TryGetValue(data, out var b) ? b : null;

    private static string Suffix(WeaponBinding? binding) =>
        binding == null ? "" : EnhancementLabels.Suffix(binding.Tier);

    private static void SetPickupBinding(Pickup pickup, WeaponBinding? binding)
    {
        PickupBindings.Remove(pickup);
        if (binding != null) PickupBindings.Add(pickup, binding);
    }

    private void RefreshPickupLabel(Pickup? pickup)
    {
        try
        {
            if (pickup == null || PickupText?.GetValue(pickup) is not object textObject) return;
            var prop = textObject.GetType().GetProperty("text");
            if (prop?.GetValue(textObject) is not string text) return;
            PickupBindings.TryGetValue(pickup, out var binding);
            string suffix = Suffix(binding);
            if (suffix.Length > 0 && !text.EndsWith(suffix, StringComparison.Ordinal))
                prop.SetValue(textObject, text + suffix);
        }
        catch (Exception e) { Fail("pickup_label", e); }
    }

    // ---------- New loot and pickup identity ----------

    private static void LootPrefix()
    {
        var runtime = active;
        if (runtime != null) runtime.lootDepth++;
    }

    private static void LootPostfix()
    {
        var runtime = active;
        if (runtime != null && runtime.lootDepth > 0) runtime.lootDepth--;
    }

    private static void SpawnPickupPostfix(Pickup? __result)
    {
        var runtime = active;
        if (runtime == null || __result == null) return;
        try { runtime.OnSpawnPickup(__result); }
        catch (Exception e) { runtime.Fail("spawn_pickup", e); }
    }

    private void OnSpawnPickup(Pickup pickup)
    {
        PickupBindings.Remove(pickup);
        var data = pickup.inventoryData;
        WeaponBinding? binding = null;
        if (data != null && DataBindings.TryGetValue(data, out var stored))
            binding = stored.Copy();
        else if (dropSource != null && ItemBindings.TryGetValue(dropSource, out var dropped) &&
                 ReferenceEquals(dropSource.itemDefinition, pickup.ItemSO))
        {
            binding = dropped.Copy();
            if (data != null) SetDataBinding(data, binding);
        }
        else if (data == null && lootDepth > 0 && IsEligible(pickup.ItemSO) &&
                 TryActive(out var selection) && selection.Sin > 0)
        {
            var tier = selection.Rewards.RollEnhancement(ticket => UnityEngine.Random.Range(0, Rewards.Tickets));
            rolled++;
            if (tier != EnhancementTier.Standard)
            {
                binding = new WeaponBinding(Guid.NewGuid(), tier, true);
                owner.WeaponEvent($"event=weapon_roll source=native tier={tier} sin={selection.Sin}");
            }
        }
        if (binding != null) PickupBindings.Add(pickup, binding);
        RefreshPickupLabel(pickup);
    }

    private static void PickupSetupPrefix(Pickup __instance) => PickupBindings.Remove(__instance);

    private static void PickupSetupPostfix(Pickup __instance)
    {
        var runtime = active;
        if (runtime != null) runtime.RefreshPickupLabel(__instance);
    }

    private static void PickupPrefix(Pickup __0)
    {
        if (active != null) active.pickupScope = __0;
    }

    private static void PickupPostfix()
    {
        if (active != null) active.pickupScope = null;
    }

    private static void DropPrefix(InventoryItem __instance)
    {
        if (active != null) active.dropSource = __instance;
    }

    private static void DropPostfix() { if (active != null) active.dropSource = null; }
    private static Exception? DropFinalizer(Exception? __exception)
    {
        if (active != null) active.dropSource = null;
        return __exception;
    }

    // ---------- Inventory item binding, stats and ranks ----------

    private static void ItemSetupPrefix(InventoryItem __instance, ItemDefinition __1, ItemGrid? __2, InventoryData? __5)
    {
        var runtime = active;
        if (runtime == null) return;
        try { runtime.BeforeItemSetup(__instance, __1, __5); }
        catch (Exception e) { runtime.Fail("item_setup_prefix", e); }
    }

    private void BeforeItemSetup(InventoryItem item, ItemDefinition definition, InventoryData? attached)
    {
        ItemBindings.Remove(item);
        WeaponBinding? binding = null;
        if (attached != null)
        {
            if (DataBindings.TryGetValue(attached, out var stored)) binding = stored.Copy(true);
        }
        else if (pickupScope != null && ReferenceEquals(pickupScope.ItemSO, definition) &&
                 PickupBindings.TryGetValue(pickupScope, out var fromPickup))
        {
            binding = fromPickup.Copy();
            pickupScope = null;
        }
        if (binding != null && IsEligible(definition) && binding.Tier != EnhancementTier.Standard)
            ItemBindings.Add(item, binding);
    }

    private static void DummySetupPrefix(InventoryItem __instance) => ItemBindings.Remove(__instance);

    private static void SetupStatsPostfix(InventoryItem __instance, InventoryData? __0)
    {
        var runtime = active;
        if (runtime == null) return;
        try
        {
            if (!ItemBindings.TryGetValue(__instance, out var binding) || binding.Tier == EnhancementTier.Standard) return;
            if (binding.IsNew && __0 == null)
            {
                var stats = __instance.stats;
                if (stats != null)
                {
                    var rules = new EnhancementRules(binding.Tier);
                    if (rules.StartingRank > 0)
                        stats.SetAttributeBaseValue(ItemAttributes.Experience, (float)rules.StartingXp);
                }
                binding.IsNew = false;
            }
        }
        catch (Exception e) { runtime.Fail("setup_stats", e); }
    }

    private static void SerializedPostfix(InventoryItem __instance, InventoryData? __result)
    {
        var runtime = active;
        if (runtime == null || __result == null) return;
        try
        {
            if (ItemBindings.TryGetValue(__instance, out var binding) && binding.Tier != EnhancementTier.Standard)
                SetDataBinding(__result, binding.Copy(true));
        }
        catch (Exception e) { runtime.Fail("serialize", e); }
    }

    private static void SetDataBinding(InventoryData data, WeaponBinding binding)
    {
        DataBindings.Remove(data);
        DataBindings.Add(data, binding);
    }

    private static void BaseStatsPostfix(ItemStats __instance, InventoryItem __0)
    {
        var runtime = active;
        if (runtime == null) return;
        try { runtime.ApplyBaseStats(__instance, __0); }
        catch (Exception e) { runtime.Fail("base_stats", e); }
    }

    private void ApplyBaseStats(ItemStats stats, InventoryItem item)
    {
        if (!ItemBindings.TryGetValue(item, out var binding) || binding.Tier == EnhancementTier.Standard) return;
        var rules = new EnhancementRules(binding.Tier);
        float damage = stats.GetBaseAttribute(ItemAttributes.Damage);
        if (damage > 0) stats.SetAttributeBaseValue(ItemAttributes.Damage, (float)(damage * rules.DamageFactor));
        float durability = stats.GetBaseAttribute(ItemAttributes.MaxDurability);
        if (durability > 0) stats.SetAttributeBaseValue(ItemAttributes.MaxDurability, (float)(durability * rules.DurabilityFactor));
    }

    private static void CaliberPostfix(InventoryItem __instance)
    {
        var runtime = active;
        if (runtime == null) return;
        try
        {
            if (!ItemBindings.TryGetValue(__instance, out var binding) || binding.Tier == EnhancementTier.Standard ||
                __instance.stats == null) return;
            var rules = new EnhancementRules(binding.Tier);
            float damage = __instance.stats.GetBaseAttribute(ItemAttributes.Damage);
            if (damage > 0) __instance.stats.SetAttributeBaseValue(ItemAttributes.Damage, (float)(damage * rules.DamageFactor));
        }
        catch (Exception e) { runtime.Fail("caliber", e); }
    }

    private static void RankProgressPostfix(InventoryItem __instance, ref float __result)
    {
        try
        {
            if (!ItemBindings.TryGetValue(__instance, out var binding) || binding.Tier == EnhancementTier.Standard) return;
            var rules = new EnhancementRules(binding.Tier);
            if (rules.MaxRank <= 5) return;
            float xp = __instance.GetExperience();
            if (xp < EnhancementRules.XpThreshold(5)) return;
            __result = (float)ProgressAt(rules, xp);
        }
        catch (Exception e) { active?.Fail("rank_progress", e); }
    }

    private static double ProgressAt(EnhancementRules rules, double xp)
    {
        for (int rank = 5; rank < rules.MaxRank; rank++)
        {
            double start = EnhancementRules.XpThreshold(rank), end = EnhancementRules.XpThreshold(rank + 1);
            if (xp < end) return rank + (xp - start) / (end - start);
        }
        return rules.MaxRank;
    }

    private static void RankNormalizedPostfix(InventoryItem __instance, ref float __result)
    {
        try
        {
            if (!ItemBindings.TryGetValue(__instance, out var binding) || binding.Tier == EnhancementTier.Standard) return;
            var rules = new EnhancementRules(binding.Tier);
            if (rules.MaxRank <= 5) return;
            double xp = __instance.GetExperience();
            __result = (float)Math.Min(1.0, ProgressAt(rules, xp) / rules.MaxRank);
        }
        catch (Exception e) { active?.Fail("rank_normalized", e); }
    }

    private static void IsMaxPostfix(InventoryItem __instance, ref bool __result)
    {
        try
        {
            if (!ItemBindings.TryGetValue(__instance, out var binding) || binding.Tier == EnhancementTier.Standard) return;
            var rules = new EnhancementRules(binding.Tier);
            if (rules.MaxRank > 5) __result = __instance.GetRankLevel() >= rules.MaxRank;
        }
        catch (Exception e) { active?.Fail("is_max_rank", e); }
    }

    // ---------- Tooltip / pickup display ----------

    private static void DescriptionPostfix(ItemDescription __instance, InventoryItem __0)
    {
        var runtime = active;
        if (runtime == null || __instance == null || __0 == null) return;
        try
        {
            if (!ItemBindings.TryGetValue(__0, out var binding) || binding.Tier == EnhancementTier.Standard) return;
            string suffix = EnhancementLabels.Suffix(binding.Tier);
            AppendText(DescTitleFull?.GetValue(__instance), suffix);
            AppendText(DescTitleShort?.GetValue(__instance), suffix);
            var flavor = DescFlavor?.GetValue(__instance);
            var textComp = flavor == null ? null : FlavorTextComp?.GetValue(flavor);
            if (textComp != null)
            {
                var prop = textComp.GetType().GetProperty("text");
                string text = prop?.GetValue(textComp) as string ?? "";
                string bonus = EnhancementLabels.BonusSummary(binding.Tier);
                prop?.SetValue(textComp, text.Length == 0 ? bonus : text + "\n" + bonus);
                var go = textComp.GetType().GetProperty("gameObject")?.GetValue(textComp) as GameObject;
                if (go != null) go.SetActive(true);
            }
        }
        catch (Exception e) { runtime.Fail("tooltip", e); }
    }

    private static void AppendText(object? textObject, string suffix)
    {
        if (textObject == null) return;
        var prop = textObject.GetType().GetProperty("text");
        if (prop?.GetValue(textObject) is string text && text.Length > 0 && !text.EndsWith(suffix, StringComparison.Ordinal))
            prop.SetValue(textObject, text + suffix);
    }

    // ---------- Sidecar save/load pairing ----------

    private static void WritePrefix(string __0, SulfurSaveState __1, ref Action<SaveResults>? __2, out WriteContext? __state)
    {
        var runtime = active;
        __state = runtime == null ? null : runtime.PrepareWrite(__0, __1, ref __2);
    }

    private WriteContext? PrepareWrite(string path, SulfurSaveState state, ref Action<SaveResults>? callback)
    {
        try
        {
            int slot = state.slotIndex;
            string primary = SulfurSaveState.GetSlotFilePath(slot);
            string backup = BackupPath(primary);
            bool isBackup;
            if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(primary), StringComparison.OrdinalIgnoreCase)) isBackup = false;
            else if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(backup), StringComparison.OrdinalIgnoreCase)) isBackup = true;
            else return null;
            var profile = owner.CurrentProfile;
            if (profile == null || profile.Slot != slot) return null;
            var doc = new WeaponSidecar
            {
                Schema = 1,
                Slot = slot,
                ProfileGeneration = profile.Progress.SlotGeneration,
                GameTick = state.GAME_TICK,
                Weapons = BuildEntries(state)
            };
            var context = new WriteContext { Path = path, Slot = slot, Backup = isBackup, Sidecar = doc };
            if (File.Exists(path))
            {
                context.HadFile = true;
                context.LastWrite = File.GetLastWriteTimeUtc(path);
                context.Length = new FileInfo(path).Length;
                context.BeforeHash = Sha256(path);
            }
            var original = callback;
            callback = result =>
            {
                context.Callbacks++;
                context.LastResult = result;
                if (result != SaveResults.OK) context.CallbackError = true;
                original?.Invoke(result);
            };
            return context;
        }
        catch (Exception e)
        {
            Fail("write_prepare", e);
            return null;
        }
    }

    private static void WritePostfix(WriteContext? __state)
    {
        var runtime = active;
        if (runtime == null || __state == null) return;
        try { runtime.FinishWrite(__state); }
        catch (Exception e) { runtime.Fail("write_finalize", e); }
    }

    private string BackupPath(string primary)
    {
        string dir = Path.GetDirectoryName(primary) ?? "";
        string name = Path.GetFileNameWithoutExtension(primary);
        return Path.Combine(dir, name + "-BACKUP" + Path.GetExtension(primary));
    }

    private void FinishWrite(WriteContext ctx)
    {
        if (ctx.CallbackError || ctx.Sidecar == null) return;
        if (!File.Exists(ctx.Path)) return;
        if (ctx.HadFile && File.GetLastWriteTimeUtc(ctx.Path) == ctx.LastWrite &&
            new FileInfo(ctx.Path).Length == ctx.Length && Sha256(ctx.Path) == ctx.BeforeHash)
            return; // native write failed silently without callback
        ctx.Sidecar.NativeSha256 = Sha256(ctx.Path);
        store.Write(ctx.Slot, ctx.Backup, ctx.Sidecar);
        saved++;
        owner.WeaponEvent($"event=sidecar_write source=native slot={ctx.Slot} backup={ctx.Backup} bindings={ctx.Sidecar.Weapons.Count}");
    }

    private static void ReadPostfix(int __0, bool __1, IEnumerator<SulfurSaveState>? __result)
    {
        var runtime = active;
        if (runtime != null && __result != null)
            __result = new TaggingSaveEnumerator(__result, runtime, __0, __1);
    }

    private sealed class TaggingSaveEnumerator : IEnumerator<SulfurSaveState>
    {
        private readonly IEnumerator<SulfurSaveState> inner;
        private readonly WeaponRuntime runtime;
        private readonly int slot;
        private readonly bool backup;
        public TaggingSaveEnumerator(IEnumerator<SulfurSaveState> inner, WeaponRuntime runtime, int slot, bool backup)
        { this.inner = inner; this.runtime = runtime; this.slot = slot; this.backup = backup; }
        public SulfurSaveState Current => inner.Current;
        object IEnumerator.Current => Current;
        public bool MoveNext()
        {
            if (!inner.MoveNext()) return false;
            var state = inner.Current;
            if (state != null) runtime.OnLoadedState(state, slot, backup);
            return true;
        }
        public void Reset() => inner.Reset();
        public void Dispose() => inner.Dispose();
    }

    private void OnLoadedState(SulfurSaveState state, int slot, bool backup)
    {
        try
        {
            if (state.slotIndex != 0 && state.slotIndex != slot) return;
            var profile = profiles.TryReadExisting(slot);
            if (profile == null) return;
            var doc = store.Read(slot, backup);
            if (doc == null || doc.ProfileGeneration != profile.Progress.SlotGeneration) return;
            string primary = SulfurSaveState.GetSlotFilePath(slot);
            string path = backup ? BackupPath(primary) : primary;
            if (!File.Exists(path) || !string.Equals(Sha256(path), doc.NativeSha256, StringComparison.OrdinalIgnoreCase))
            {
                owner.WeaponWarn($"event=sidecar_reject source=load slot={slot} backup={backup} reason=native_mismatch");
                return;
            }
            var byPath = doc.Weapons.ToDictionary(w => w.Path, StringComparer.Ordinal);
            int applied = 0;
            ForEachStateData(state, (locator, data) =>
            {
                if (!byPath.TryGetValue(locator, out var entry)) return;
                if (entry.ItemId != data.id.ToString() || entry.Fingerprint != Fingerprint(data))
                {
                    owner.WeaponWarn($"event=sidecar_reject source=load slot={slot} path={locator} reason=entry_mismatch");
                    return;
                }
                SetDataBinding(data, new WeaponBinding(entry.Id, (EnhancementTier)entry.Tier, false));
                applied++;
            });
            loaded += applied;
            owner.WeaponEvent($"event=sidecar_loaded source=load slot={slot} backup={backup} bindings={applied}");
        }
        catch (Exception e)
        {
            Fail("sidecar_load", e);
            owner.WeaponWarn($"event=sidecar_reject source=load slot={slot} backup={backup} reason=invalid_sidecar");
        }
    }

    private static List<WeaponBindingEntry> BuildEntries(SulfurSaveState state)
    {
        var result = new List<WeaponBindingEntry>();
        ForEachStateData(state, (locator, data) =>
        {
            if (!DataBindings.TryGetValue(data, out var binding) || binding.Tier == EnhancementTier.Standard) return;
            result.Add(new WeaponBindingEntry
            {
                Path = locator, Id = binding.Id, Tier = (int)binding.Tier,
                ItemId = data.id.ToString(), Fingerprint = Fingerprint(data)
            });
        });
        return result;
    }

    private static void ForEachStateData(SulfurSaveState state, Action<string, InventoryData> visit)
    {
        if (state.INVENTORY != null)
        {
            for (int i = 0; i < state.INVENTORY.Count; i++)
                if (state.INVENTORY[i] != null) visit($"inventory/{i}", state.INVENTORY[i]);
        }
        if (state.INSURED_ITEMS != null)
        {
            for (int i = 0; i < state.INSURED_ITEMS.Count; i++)
                if (state.INSURED_ITEMS[i] != null) visit($"insured/{i}", state.INSURED_ITEMS[i]);
        }
        if (state.STASH is IDictionary stash)
        {
            foreach (string key in SortedKeys(stash))
            {
                if (stash[key] is not object value) continue;
                var listField = value.GetType().GetField("list", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (listField?.GetValue(value) is IEnumerable<InventoryData> items)
                {
                    int i = 0;
                    foreach (var data in items)
                    {
                        if (data != null) visit($"stash/{key}/{i}", data);
                        i++;
                    }
                }
            }
        }
        if (state.SHOPKEEPER_INVENTORY is IDictionary shops)
        {
            foreach (string key in SortedKeys(shops))
            {
                var value = shops[key];
                if (value == null) continue;
                VisitList(value.GetType().GetField("items")?.GetValue(value) as IEnumerable<InventoryData>, $"shop/{key}/items", visit);
                VisitList(value.GetType().GetField("itemsHidden")?.GetValue(value) as IEnumerable<InventoryData>, $"shop/{key}/hidden", visit);
            }
        }
    }

    private static void VisitList(IEnumerable<InventoryData>? items, string prefix, Action<string, InventoryData> visit)
    {
        if (items == null) return;
        int i = 0;
        foreach (var data in items)
        {
            if (data != null) visit($"{prefix}/{i}", data);
            i++;
        }
    }

    private static List<string> SortedKeys(IDictionary dictionary)
    {
        var keys = new List<string>();
        foreach (var key in dictionary.Keys) if (key is string s) keys.Add(s);
        keys.Sort(StringComparer.Ordinal);
        return keys;
    }

    // ---------- Developer test helpers ----------

    internal bool SpawnTestWeapon(int tier, out string message)
    {
        message = "";
        if (tier < 0 || tier > 4) { message = "Enhancement tier must be 0-4."; return false; }
        try
        {
            var gm = GameManager.Instance;
            var player = gm?.PlayerUnit;
            var equipment = gm?.EquipmentManager;
            ItemDefinition? definition = null;
            if (equipment?.EquippedItems != null)
                foreach (var item in equipment.EquippedItems.Values)
                    if (item != null && IsEligible(item.itemDefinition)) { definition = item.itemDefinition; break; }
            if (player == null || definition == null)
            { message = "Equip a rank-capable gun first; it provides the test definition."; return false; }
            var pickup = InteractionManager.Instance?.SpawnPickup(player.transform.position, false, definition,
                player.currentRoom, null, null, 0f);
            if (pickup == null) { message = "The game did not create the test pickup."; return false; }
            PickupBindings.Remove(pickup);
            if (tier > 0)
            {
                PickupBindings.Add(pickup, new WeaponBinding(Guid.NewGuid(), (EnhancementTier)tier, true));
                RefreshPickupLabel(pickup);
            }
            message = $"Spawned {EnhancementLabels.WeaponName(definition.displayName, (EnhancementTier)tier)}.";
            return true;
        }
        catch (Exception e) { Fail("spawn_test_weapon", e); message = "Test spawn failed; see log."; return false; }
    }

    internal bool SetEquippedRank(int rank, out string message)
    {
        message = "";
        try
        {
            InventoryItem? item = null;
            var equipped = GameManager.Instance?.EquipmentManager?.EquippedItems;
            if (equipped != null)
                foreach (var candidate in equipped.Values)
                    if (candidate != null && ItemBindings.TryGetValue(candidate, out _)) { item = candidate; break; }
            if (item == null || !ItemBindings.TryGetValue(item, out var binding) || item.stats == null)
            { message = "Equip an enhanced test weapon first."; return false; }
            var rules = new EnhancementRules(binding.Tier);
            int enchantments = item.enchantments?.Count ?? 0;
            if (!rules.CanSetRank(rank, enchantments))
            { message = $"Rank {rank} is invalid for {rules.Label} with {enchantments} enchantments (cap {rules.MaxRank})."; return false; }
            int oldRank = item.GetRankLevel();
            item.stats.SetAttributeBaseValue(ItemAttributes.Experience, (float)EnhancementRules.XpThreshold(rank));
            if (rank > oldRank) item.OnRankUp();
            message = $"Set {EnhancementLabels.WeaponName(item.itemDefinition.displayName, binding.Tier)} to rank {item.GetRankLevel()}/{rules.MaxRank}.";
            return true;
        }
        catch (Exception e) { Fail("set_rank", e); message = "Rank update failed; see log."; return false; }
    }

    internal int EquippedEnhancementCap()
    {
        try
        {
            var equipped = GameManager.Instance?.EquipmentManager?.EquippedItems;
            if (equipped != null)
                foreach (var candidate in equipped.Values)
                    if (candidate != null && ItemBindings.TryGetValue(candidate, out var binding))
                        return new EnhancementRules(binding.Tier).MaxRank;
        }
        catch { }
        return 0;
    }

    private static string Fingerprint(InventoryData d)
    {
        string pos = d.position == null ? "" : string.Join(",", d.position);
        int ench = d.enchantmentIds?.Length ?? 0;
        return $"{d.id}|{d.inventorySlot}|{pos}|{d.equipped}|{d.rotated}|{d.quantity}|{d.xSize}x{d.ySize}|{d.caliberId}|{ench}";
    }

    private static string Sha256(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }
}
