using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using LevelGeneration;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Stats;
using PerfectRandom.Sulfur.Core.Units;
using SulfurNGPlus.Profiles;
using SulfurNGPlus.Rules;
using UnityEngine;
using CharacterStatModifier = PerfectRandom.Sulfur.Core.CharacterStats.StatModifier;
using CharacterStatModType = PerfectRandom.Sulfur.Core.CharacterStats.StatModType;

namespace SulfurNGPlus.Combat;

internal sealed class EliteBatch
{
    public string Environment { get; }
    public float Original { get; }
    public float Adjusted { get; }
    public int Target { get; }
    public int ReadyCandidates { get; }
    public int SkipPrevent { get; }
    public int SkipEmpty { get; }
    public int SkipNoChoice { get; }
    public Unit[] Units { get; }
    public HashSet<MutationDefinitions>[] Before { get; }

    public EliteBatch(string environment, float original, float adjusted, int target, int readyCandidates,
        int skipPrevent, int skipEmpty, int skipNoChoice, Unit[] units, HashSet<MutationDefinitions>[] before)
    {
        Environment = environment;
        Original = original;
        Adjusted = adjusted;
        Target = target;
        ReadyCandidates = readyCandidates;
        SkipPrevent = skipPrevent;
        SkipEmpty = skipEmpty;
        SkipNoChoice = skipNoChoice;
        Units = units;
        Before = before;
    }
}

// One kill switch for all expedition combat effects. Nothing here changes the
// saved profile or vanilla definitions; each hook reads the immutable snapshot
// carried by CampaignSession.Active. Repeated calls always start from vanilla
// values, so cooldown/speed recomputation cannot compound.
internal sealed class CombatRuntime
{
    // ASCII "NGPH". Pressure reserves 1146114632 for its own max-health modifier.
    internal const uint HealthSourceId = 0x4E475048;
    private const string PressureGuid = "ryuka.sulfur.dynamicpressure";
    private static CombatRuntime? active;
    private static FieldInfo? nextAttackTimeField, attackCooldownField, agentField, maxSpeedField;

    private readonly Plugin owner;
    private readonly Harmony patches = new("sulfur.ngplus.core.combat");
    private readonly CombatTelemetry telemetry = new();
    private readonly HashSet<string> failures = new();
    private readonly HashSet<string> warnings = new();
    private bool installed, movementEverApplied, pressureStackWarned;
    private int eliteBatches, eliteChangedUnits, eliteUnsupported;
    private float eliteLastOriginal, eliteLastAdjusted;
    private int eliteLastCandidates;

    public CombatRuntime(Plugin owner) => this.owner = owner;
    public bool Installed => installed;
    // All nine current modifiers are combat effects. A missing patch group
    // disables every combat rank rather than letting a paid penalty do nothing.
    public bool Supports(Modifier id) => installed;
    public bool CanUse(Modifier id) => installed;
    public void ResetTelemetry() => telemetry.Reset();
    public object Snapshot() => BuildSnapshot();

    public bool Install()
    {
        active = this;
        try
        {
            var damage = AccessTools.Method(typeof(Unit), nameof(Unit.ReceiveDamage),
                new[] { typeof(float), typeof(DamageSourceData), typeof(Hitmesh.Data), typeof(Vector3?) });
            var spawn = AccessTools.Method(typeof(Unit), nameof(Unit.Spawn), Type.EmptyTypes);
            var speed = AccessTools.Method(typeof(Npc), nameof(Npc.SetUnitSpeed), new[] { typeof(float) });
            var cooldown = AccessTools.Method(typeof(Npc), nameof(Npc.StartAttackCooldown), Type.EmptyTypes);
            var status = AccessTools.Method(typeof(EntityStats), nameof(EntityStats.ModifyStatus),
                new[] { typeof(EntityAttribute), typeof(float), typeof(bool) });
            if (damage == null || spawn == null || speed == null || cooldown == null || status == null)
                throw new MissingMethodException("One or more combat hooks could not be resolved.");

            var spawnPostfix = Method(nameof(SpawnPostfix));
            spawnPostfix.after = new[] { PressureGuid };
            patches.Patch(damage, prefix: Method(nameof(DamagePrefix)));
            patches.Patch(spawn, prefix: Method(nameof(SpawnPrefix)), postfix: spawnPostfix);
            patches.Patch(speed, postfix: Method(nameof(SpeedPostfix)));
            patches.Patch(cooldown, postfix: Method(nameof(CooldownPostfix)));
            patches.Patch(status, prefix: Method(nameof(HealingPrefix)));

            var node = typeof(SpawnEnemiesNode);
            var execute = node.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
                .SingleOrDefault(t => t.Name.StartsWith("<Execute>d__", StringComparison.Ordinal));
            var moveNext = execute == null ? null : AccessTools.Method(execute, "MoveNext", Type.EmptyTypes);
            if (moveNext == null) throw new MissingMethodException("SpawnEnemiesNode execute iterator.");
            DensityPatch.Scale = ScaleDensityValue;
            patches.Patch(moveNext, transpiler: new HarmonyMethod(typeof(DensityPatch), nameof(DensityPatch.Transpiler)));

            var mutate = typeof(FinalizeAndMutateUnitsNode).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .SingleOrDefault(m => m.Name == nameof(FinalizeAndMutateUnitsNode.MutateEnemies) &&
                    m.GetParameters().Length == 4 && m.GetParameters()[3].ParameterType == typeof(float));
            if (mutate == null) throw new MissingMethodException("FinalizeAndMutateUnitsNode.MutateEnemies.");
            patches.Patch(mutate, prefix: Method(nameof(ElitePrefix)), postfix: Method(nameof(ElitePostfix)));

            installed = true;
            owner.CombatLog("event=combat_hooks_ready source=native modifiers=9 healthSource=0x4E475048");
            if (Chainloader.PluginInfos.ContainsKey(PressureGuid))
                owner.CombatLog("event=coexist source=native mod=ryuka.sulfur.dynamicpressure bossHealth=multiplicative");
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
        DensityPatch.Scale = value => value;
        try { patches.UnpatchSelf(); }
        catch (Exception e) { Fail("unpatch", e); }
        if (ReferenceEquals(active, this)) active = null;
    }

    private static HarmonyMethod Method(string name) => new(typeof(CombatRuntime), name);

    private void Fail(string hook, Exception error)
    {
        if (!failures.Add(hook)) return;
        var detail = (error.GetBaseException().Message ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('"', '\'');
        if (detail.Length > 240) detail = detail.Substring(0, 240);
        owner.CombatError($"event=combat_hook_error hook={hook} reason={error.GetType().Name} detail=\"{detail}\"");
    }

    private void WarnOnce(string key, string message)
    {
        if (warnings.Add(key)) owner.CombatWarn(message);
    }

    private bool TrySelection(out SinSelection selection, out CampaignSession session)
    {
        selection = null!;
        session = null!;
        if (!installed) return false;
        var plugin = Plugin.Current;
        if (plugin == null || !plugin.Ready) return false;
        var running = plugin.RunningCampaign;
        if (running?.Active == null) return false;
        var gm = GameManager.Instance;
        if (gm == null || gm.IsEndless) return false;
        session = running;
        selection = running.Active.Selection;
        return true;
    }

    // ---------- Incoming damage (one authoritative overload) ----------

    public float ScaleIncomingDamage(Unit target, float damage, DamageSourceData source)
    {
        if (!TrySelection(out var selection, out _) || target == null || !target.isPlayer) return damage;
        var attacker = source.sourceUnit;
        if (attacker == null && source.sourceWeapon != null) attacker = source.sourceWeapon.owner;
        if (attacker == null || ReferenceEquals(attacker, target) || !attacker.IsHostileTo(target)) return damage;
        bool boss = attacker.unitSO != null && attacker.IsBoss;
        float scaled = CombatMath.ScaleDamage(damage, selection, boss);
        if (scaled != damage) telemetry.Record(boss ? "boss_damage" : "enemy_damage", damage, scaled);
        return scaled;
    }

    private static void DamagePrefix(Unit __instance, ref float __0, DamageSourceData __1)
    {
        var runtime = active;
        if (runtime == null) return;
        try { __0 = runtime.ScaleIncomingDamage(__instance, __0, __1); }
        catch (Exception e) { runtime.Fail("damage", e); }
    }

    // ---------- Spawn health and pooled movement reset ----------

    private void RemoveHealthModifier(Unit unit)
    {
        if (unit == null) return;
        unit.Stats?.RemoveModifier(EntityAttributes.Stat_MaxHealth, HealthSourceId);
    }

    private static void SpawnPrefix(Unit __instance)
    {
        var runtime = active;
        if (runtime == null) return;
        try { runtime.RemoveHealthModifier(__instance); }
        catch (Exception e) { runtime.Fail("spawn_prefix", e); }
    }

    private static void SpawnPostfix(Unit __instance)
    {
        var runtime = active;
        if (runtime == null) return;
        try { runtime.AfterSpawn(__instance); }
        catch (Exception e) { runtime.Fail("spawn_postfix", e); }
    }

    private void AfterSpawn(Unit unit)
    {
        if (!TrySelection(out var selection, out _) || !IsCampaignEnemy(unit)) return;
        if (unit is Npc npc)
        {
            // Recompute from vanilla base fields for pooled reuse. No-op for an
            // untouched baseline until movement has actually been scaled once.
            if (movementEverApplied || selection.MovementFactor > 1)
            {
                var animator = npc.animator;
                npc.SetUnitSpeed(animator != null ? animator.speed : 1f);
            }
        }
        bool boss = unit.IsBoss;
        float factor = (float)selection.HealthFactor(boss);
        if (factor <= 1f) return;
        var stats = unit.Stats;
        if (stats == null || HasHealthSource(stats)) return;
        float before = stats.GetAttribute(EntityAttributes.Stat_MaxHealth);
        stats.AddModifier(EntityAttributes.Stat_MaxHealth,
            new CharacterStatModifier(factor - 1f, CharacterStatModType.PercentMult, HealthSourceId));
        float after = stats.GetAttribute(EntityAttributes.Stat_MaxHealth);
        telemetry.Record(boss ? "boss_health" : "enemy_health", before, after);
        if (factor > 1f) CheckPressureStack(factor);
    }

    private static bool HasHealthSource(EntityStats stats)
    {
        if (!stats.TryGetEntityAttribute(EntityAttributes.Stat_MaxHealth, out var stat)) return false;
        return stat.statModifiers.Any(m => m.SourceId == HealthSourceId);
    }

    private bool IsCampaignEnemy(Unit unit)
    {
        if (unit == null || unit.isPlayer) return false;
        var gm = GameManager.Instance;
        if (gm == null || gm.IsEndless) return false;
        var player = gm.PlayerUnit;
        if (player != null && ReferenceEquals(unit, player)) return false;
        var definition = unit.unitSO;
        if (definition == null || definition.isCivilian || definition.isProtectedNpc) return false;
        // Enemies are spawned before the player during level setup. Hostility
        // must not depend on the player already existing or initial enemies
        // miss health scaling until they respawn.
        if (player == null)
            return Faction.IsFactionHostileToFaction(unit.FactionId, FactionIds.Player);
        return unit.IsHostileTo(player);
    }

    // ---------- Movement speed (movement only; animation speed untouched) ----------

    public float ScaleMovement(float vanillaMaxSpeed)
    {
        if (!TrySelection(out var selection, out _)) return vanillaMaxSpeed;
        float scaled = CombatMath.ScaleMovementSpeed(vanillaMaxSpeed, selection);
        if (scaled != vanillaMaxSpeed)
        {
            movementEverApplied = true;
            telemetry.Record("movement", vanillaMaxSpeed, scaled);
        }
        return scaled;
    }

    private static void SpeedPostfix(Npc __instance)
    {
        var runtime = active;
        if (runtime == null || __instance == null || !runtime.IsCampaignEnemy(__instance)) return;
        try
        {
            agentField ??= AccessTools.Field(typeof(Npc), "navMeshAgent");
            var agent = agentField.GetValue(__instance);
            if (agent == null) return;
            maxSpeedField ??= AccessTools.Field(agent.GetType(), "maxSpeed");
            if (maxSpeedField == null) return;
            float before = (float)maxSpeedField.GetValue(agent);
            float after = runtime.ScaleMovement(before);
            if (after != before) maxSpeedField.SetValue(agent, after);
        }
        catch (Exception e) { runtime.Fail("movement", e); }
    }

    // ---------- Attack cooldown ----------

    public float ScaleCooldown(float vanillaDelay)
    {
        if (!TrySelection(out var selection, out _)) return vanillaDelay;
        float scaled = CombatMath.ScaleAttackCooldown(vanillaDelay, selection);
        if (scaled != vanillaDelay) telemetry.Record("attack_cooldown", vanillaDelay, scaled);
        return scaled;
    }

    private static void CooldownPostfix(Npc __instance)
    {
        var runtime = active;
        if (runtime == null || __instance == null || !runtime.IsCampaignEnemy(__instance)) return;
        try
        {
            nextAttackTimeField ??= AccessTools.Field(typeof(Npc), "nextAttackTime");
            attackCooldownField ??= AccessTools.Field(typeof(Npc), "attackCooldown");
            if (nextAttackTimeField == null || attackCooldownField == null) return;
            float cooldown = (float)attackCooldownField.GetValue(__instance);
            float scaled = runtime.ScaleCooldown(cooldown);
            if (scaled != cooldown) nextAttackTimeField.SetValue(__instance, Time.time + scaled);
        }
        catch (Exception e) { runtime.Fail("attack_cooldown", e); }
    }

    // ---------- Player healing only ----------

    public float ScaleHealing(EntityStats stats, EntityAttribute attribute, float amount)
    {
        if (attribute == null || attribute.id != EntityAttributes.Status_CurrentHealth || !(amount > 0f)) return amount;
        if (!TrySelection(out var selection, out _)) return amount;
        var unit = stats.owner;
        if (unit == null || !unit.isPlayer) return amount;
        float scaled = CombatMath.ScaleHealing(amount, selection);
        if (scaled != amount) telemetry.Record("healing", amount, scaled);
        return scaled;
    }

    private static void HealingPrefix(EntityStats __instance, EntityAttribute __0, ref float __1)
    {
        var runtime = active;
        if (runtime == null) return;
        try { __1 = runtime.ScaleHealing(__instance, __0, __1); }
        catch (Exception e) { runtime.Fail("healing", e); }
    }

    // ---------- Enemy density: one float product before native CeilToInt ----------

    private float ScaleDensity(float product)
    {
        if (!TrySelection(out var selection, out _)) return product;
        float scaled = CombatMath.ScaleDensity(product, selection);
        if (scaled != product) telemetry.Record("density", product, scaled);
        return scaled;
    }

    internal static float ScaleDensityValue(float product)
    {
        var runtime = active;
        if (runtime == null) return product;
        try { return runtime.ScaleDensity(product); }
        catch (Exception e) { runtime.Fail("density", e); return product; }
    }

    // ---------- Elite chance: native batch mutation quota only ----------

    public float AdjustElite(LevelGenerationContext context, List<Unit> units, float original, out EliteBatch? state)
    {
        state = null;
        if (!TrySelection(out var selection, out var session)) return original;
        int rank = selection.Ranks[(int)Modifier.EliteChance];
        if (rank == 0 || float.IsNaN(original) || float.IsInfinity(original)) return original;
        if (context == null || context.currentEnvironment == null || context.gameManager != GameManager.Instance ||
            context.loadingMode != LoadingMode.Normal || session.Route.Length == 0 ||
            context.currentEnvironment.id.ToString() != session.Route)
        {
            UnsupportedElite("context_mismatch");
            return original;
        }
        if (units == null) { UnsupportedElite("missing_units"); return original; }
        if (units.Count == 0) return original;

        var disabled = new HashSet<MutationDefinitions>();
        var settings = GameManager.Instance?.Settings;
        if (settings?.disabledMutations != null) foreach (var id in settings.disabledMutations) disabled.Add(id);
        int ready = 0, skipPrevent = 0, skipEmpty = 0, skipNoChoice = 0;
        var before = new HashSet<MutationDefinitions>[units.Count];
        for (int i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (unit == null) { UnsupportedElite("null_unit"); return original; }
            var definition = unit.unitSO;
            if (definition == null || definition.isProtectedNpc || definition.isCivilian ||
                definition.disableMutations || unit.IsBoss)
            {
                UnsupportedElite("protected_or_boss");
                return original;
            }
            before[i] = new HashSet<MutationDefinitions>(unit.ActiveMutations ?? new List<MutationDefinitions>());
            if (unit.PreventMutations) { skipPrevent++; continue; }
            if (definition.availableMutations == null || definition.availableMutations.Length == 0)
            { skipEmpty++; continue; }
            bool valid = false;
            foreach (var allowed in definition.availableMutations)
            {
                if (disabled.Contains(allowed)) continue;
                var asset = AssetAccess.GetAsset(allowed);
                if (asset != null && asset.chance > 0f && !float.IsNaN(asset.chance) &&
                    !float.IsInfinity(asset.chance))
                {
                    valid = true;
                    break;
                }
            }
            if (valid) ready++; else skipNoChoice++;
        }
        if (ready == 0) { UnsupportedElite("no_valid_choice"); return original; }

        float adjusted = CombatMath.AdjustEliteChance(original, selection);
        int target = (int)(units.Count * adjusted);
        state = new EliteBatch(session.Route, original, adjusted, target, ready, skipPrevent, skipEmpty,
            skipNoChoice, units.ToArray(), before);
        eliteBatches++;
        eliteLastOriginal = original;
        eliteLastAdjusted = adjusted;
        eliteLastCandidates = units.Count;
        telemetry.Record("elite_chance", original, adjusted);
        owner.CombatEvent($"event=elite_batch source=native raw={session.Route} candidates={units.Count} " +
            $"base={original:R} adjusted={adjusted:R} target={target} ready={ready} rank={rank} " +
            $"skipPrevent={skipPrevent} skipEmpty={skipEmpty} skipNoChoice={skipNoChoice}");
        return adjusted;
    }

    private void UnsupportedElite(string reason)
    {
        eliteUnsupported++;
        WarnOnce("elite_unsupported_" + reason,
            $"event=elite_unsupported source=native reason={reason}; leaving native mutation call unchanged");
    }

    public void FinishElite(EliteBatch? state)
    {
        if (state == null) return;
        int changed = 0;
        for (int i = 0; i < state.Units.Length; i++)
        {
            var unit = state.Units[i];
            if (unit == null) continue;
            var after = unit.ActiveMutations ?? new List<MutationDefinitions>();
            if (!state.Before[i].SetEquals(after)) changed++;
            if (i < 8 || changed > 0)
                owner.CombatEvent($"event=elite_unit source=native instance={unit.GetInstanceID()} " +
                    $"before={state.Before[i].Count} after={after.Count} changed={!state.Before[i].SetEquals(after)}");
        }
        eliteChangedUnits += changed;
        owner.CombatEvent($"event=elite_result source=native raw={state.Environment} candidates={state.Units.Length} " +
            $"base={state.Original:R} adjusted={state.Adjusted:R} target={state.Target} changed={changed}");
    }

    private static void ElitePrefix(LevelGenerationContext __0, List<Unit> __2, ref float __3, out EliteBatch? __state)
    {
        __state = null;
        var runtime = active;
        if (runtime == null) return;
        try { __3 = runtime.AdjustElite(__0, __2, __3, out __state); }
        catch (Exception e)
        {
            __state = null;
            runtime.Fail("elite_prefix", e);
            runtime.UnsupportedElite("exception");
        }
    }

    private static void ElitePostfix(EliteBatch? __state)
    {
        var runtime = active;
        if (runtime == null || __state == null) return;
        try { runtime.FinishElite(__state); }
        catch (Exception e) { runtime.Fail("elite_postfix", e); }
    }

    // ---------- Diagnostics ----------

    private void CheckPressureStack(float ourBossFactor)
    {
        if (pressureStackWarned) return;
        var pressure = PressureBossFactor();
        if (pressure.HasValue && pressure.Value > 1f && ourBossFactor > 1f)
        {
            pressureStackWarned = true;
            owner.CombatWarn($"event=boss_health_stack source=native mod=ryuka.sulfur.dynamicpressure " +
                $"ngplusFactor={ourBossFactor:R} pressureFactor={pressure.Value:R} combined={ourBossFactor * pressure.Value:R}");
        }
    }

    private static float? PressureBossFactor()
    {
        try
        {
            var pluginType = AccessTools.TypeByName("Ryuka.Sulfur.DynamicPressure.DynamicPressurePlugin");
            if (pluginType == null) return null;
            var instance = pluginType.GetField("_instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(null);
            if (instance == null) return null;
            var scaler = pluginType.GetField("_bossHealth", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(instance);
            if (scaler == null) return null;
            var property = scaler.GetType().GetProperty("Effective", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return property?.GetValue(scaler) is float value && !float.IsNaN(value) && !float.IsInfinity(value) ? value : (float?)null;
        }
        catch { return null; }
    }

    private object BuildSnapshot()
    {
        SinSelection? selection = TrySelection(out var s, out _) ? s : null;
        float? pressure = PressureBossFactor();
        float? ourBoss = selection == null ? null : (float)selection.HealthFactor(true);
        var supported = SinSelection.Definitions.ToDictionary(d => d.Id.ToString(), d => Supports(d.Id));
        return new
        {
            installed,
            healthSourceId = "0x4E475048",
            supported,
            activeSnapshotSin = selection?.Sin,
            activeBossHealthFactor = ourBoss,
            pressure = new
            {
                registered = Chainloader.PluginInfos.ContainsKey(PressureGuid),
                effectiveBossHealthFactor = pressure,
                stacked = ourBoss.HasValue && ourBoss.Value > 1f && pressure.HasValue && pressure.Value > 1f,
                combinedBossHealthFactor = ourBoss.HasValue && pressure.HasValue ? ourBoss.Value * pressure.Value : (float?)null
            },
            elite = new
            {
                batches = eliteBatches,
                changedUnits = eliteChangedUnits,
                unsupported = eliteUnsupported,
                lastCandidates = eliteLastCandidates,
                lastBaseChance = eliteLastOriginal,
                lastAdjustedChance = eliteLastAdjusted
            },
            samples = telemetry.Snapshot(),
            hookErrors = failures.ToArray()
        };
    }
}

internal sealed class CombatTelemetry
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
