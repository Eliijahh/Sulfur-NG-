using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PerfectRandom.Sulfur.Core;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace SulfurNGPlus.TestHarness;

[BepInPlugin("sulfur.ngplus.testharness", "SULFUR NG+ Test Harness", "0.9.1")]
[BepInProcess("Sulfur.exe")]
[BepInDependency("sulfur.ngplus.core", "0.9.1")]
public sealed class HarnessPlugin : BaseUnityPlugin
{
    private const string HarnessFolder = "SulfurNGPlus/harness";
    private readonly JObject result = new();
    private readonly JArray steps = new();
    private string resultPath = "";
    private bool active;

    private void Awake()
    {
        string folder = Path.Combine(Paths.ConfigPath, "SulfurNGPlus", "harness");
        string commandPath = Path.Combine(folder, "command.txt");
        resultPath = Path.Combine(folder, "result.json");
        if (!File.Exists(commandPath)) return;

        var command = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in File.ReadAllLines(commandPath))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            command[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
        }
        try { File.Delete(commandPath); } catch { }
        if (command.TryGetValue("out", out string? custom) && custom.Length > 0)
            resultPath = Path.IsPathRooted(custom) ? custom : Path.Combine(folder, custom);

        active = true;
        Logger.LogInfo("[HARNESS] starting scenario=" + (command.TryGetValue("scenario", out string? s) ? s : "probe"));
        StartCoroutine(SafeRun(command));
    }

    private IEnumerator SafeRun(Dictionary<string, string> command)
    {
        result["scenario"] = Get(command, "scenario", "probe");
        result["startedUtc"] = DateTime.UtcNow.ToString("O");
        result["steps"] = steps;
        Step("awake");
        IEnumerator inner = Run(command);
        while (true)
        {
            bool moved;
            try { moved = inner.MoveNext(); }
            catch (Exception e)
            {
                result["status"] = "error";
                result["error"] = e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace;
                Logger.LogError("[HARNESS] FAILED " + result["error"]);
                break;
            }
            if (!moved)
            {
                result["status"] = "ok";
                break;
            }
            yield return inner.Current;
        }
        result["finishedUtc"] = DateTime.UtcNow.ToString("O");
        WriteResult();
        Step("quitting");
        WriteResult();
        yield return new WaitForSecondsRealtime(0.5f);
        Application.Quit();
    }

    private static JToken V(object? value)
    {
        if (value == null) return JValue.CreateNull();
        if (value is JToken token) return token;
        return JToken.FromObject(value);
    }

    private IEnumerator Run(Dictionary<string, string> command)
    {
        string scenario = Get(command, "scenario", "probe");
        int slot = int.Parse(Get(command, "slot", "3"), CultureInfo.InvariantCulture);
        result["slot"] = slot;

        Step("waiting for main menu");
        object? menu = null;
        float start = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - start < 90f)
        {
            GameManager? existing = GameManager.Instance;
            if (existing != null && existing.currentEnvironment != null) break;
            menu = FindActive("PerfectRandom.Sulfur.Core.UI.MenuManager");
            if (menu != null) break;
            yield return null;
        }
        if (menu == null && GameManager.Instance?.currentEnvironment == null)
            throw new TimeoutException("Main menu did not become active in 90 seconds.");

        GameManager? gm = GameManager.Instance;
        if (gm == null || gm.currentEnvironment == null)
        {
            Step("launching disposable slot " + slot);
            MethodInfo launch = menu!.GetType().GetMethod("LaunchGameForSlot", BindingFlags.Instance | BindingFlags.Public)
                ?? throw new MissingMethodException("MenuManager.LaunchGameForSlot");
            launch.Invoke(menu, new object?[] { slot, false, null, null });
            yield return WaitForStable(120f);
            gm = GameManager.Instance ?? throw new InvalidOperationException("No GameManager after slot load.");
            if (gm.currentEnvironment?.id != WorldEnvironmentIds.ChurchHub)
            {
                Step("resumed in " + (gm.currentEnvironment?.id.ToString() ?? "null") + ", returning to ChurchHub");
                gm.GoToChurchHub(LoadingMode.Normal, null);
                yield return WaitForEnvironment(WorldEnvironmentIds.ChurchHub, 120f);
                yield return new WaitForSecondsRealtime(1.5f);
            }
            Step("ChurchHub running");
        }
        else
        {
            Step("game already loaded");
        }
        yield return new WaitForSecondsRealtime(3f);
        yield return Probe();

        if (scenario != "probe")
            yield return RunScenario(scenario, command, slot);
    }

    private IEnumerator RunScenario(string scenario, Dictionary<string, string> command, int slot)
    {
        switch (scenario.ToLowerInvariant())
        {
            case "combat":
                yield return CombatScenario(command, slot);
                break;
            default:
                throw new NotSupportedException("Unknown scenario: " + scenario);
        }
    }

    private IEnumerator Probe()
    {
        Step("probe");
        GameManager gm = GameManager.Instance ?? throw new InvalidOperationException("No GameManager.");
        var data = new JObject
        {
            ["gameState"] = gm.gameState.ToString(),
            ["environment"] = gm.currentEnvironment == null ? "null" : gm.currentEnvironment.id.ToString(),
            ["levelIndex"] = gm.currentLevelIndex,
            ["isPlayerAtChurch"] = gm.IsPlayerAtChurch,
            ["playerPosition"] = gm.PlayerPosition.ToString(),
            ["units"] = gm.units == null ? -1 : gm.units.Count,
            ["npcs"] = gm.npcs == null ? -1 : gm.npcs.Count,
            ["aliveNpcs"] = gm.aliveNpcs == null ? -1 : gm.aliveNpcs.Count
        };
        result["probe"] = data;

        // Plugin and developer panel state.
        object? plugin = GetStatic("SulfurNGPlus.Plugin", "Current");
        data["pluginFound"] = plugin != null;
        object? panel = plugin == null ? null : GetField(plugin, "panel");
        object? visit = panel == null ? null : GetField(panel, "visit");
        data["panelFound"] = panel != null;
        data["visitFound"] = visit != null;
        object? profile = plugin == null ? null : GetProp(plugin, "CurrentProfile");
        if (profile != null)
        {
            object? progress = GetProp(profile, "Progress");
            data["profile"] = new JObject
            {
                ["slot"] = V(GetProp(profile, "Slot")),
                ["revision"] = V(GetProp(profile, "Revision")),
                ["testModified"] = V(GetProp(profile, "TestModified")),
                ["tier"] = V(progress == null ? null : GetProp(progress, "Tier")),
                ["generation"] = V(progress == null ? null : GetProp(progress, "SlotGeneration")?.ToString())
            };
        }

        data["devTools"] = FindAny("PerfectRandom.Sulfur.Core.DevTools.DevToolsManager") != null;
        object? aal = FindAny("PerfectRandom.Sulfur.Core.AsyncAssetLoading");
        if (aal != null)
        {
            object? idb = GetProp(aal, "itemDatabase");
            object? udb = GetProp(aal, "unitDatabase");
            data["itemDatabaseCount"] = V(idb == null ? null : GetProp(idb, "Count"));
            data["unitDatabaseCount"] = V(udb == null ? null : GetProp(udb, "Count"));
        }
        WriteResult();
        yield return null;
    }

    private IEnumerator CombatScenario(Dictionary<string, string> command, int slot)
    {
        int tier = int.Parse(Get(command, "tier", "8"), CultureInfo.InvariantCulture);
        string ranksArg = Get(command, "ranks", "allocate");
        int[] ranks = ParseRanks(ranksArg, tier);
        result["setup"] = new JObject
        {
            ["tier"] = tier,
            ["ranks"] = JArray.FromObject(ranks),
            ["sin"] = ComputeSin(ranks)
        };

        object? plugin = null;
        yield return PrepareFixture(slot, tier, ranks, p => plugin = p);
        ResetTelemetry(plugin);
        Step("fixture ready tier=" + tier + " ranks=" + string.Join(",", ranks));
        result["fixture"] = new JObject
        {
            ["profile"] = ProfileSummary(plugin)
        };
        WriteResult();

        Step("going to Act_01_Caves");
        GameManager gm = GameManager.Instance ?? throw new InvalidOperationException("No GameManager.");
        gm.GoToLevel(WorldEnvironmentIds.Act_01_Caves, 0, LoadingMode.Normal, null);
        yield return WaitForEnvironment(WorldEnvironmentIds.Act_01_Caves, 120f);
        Step("Act_01_Caves running");
        yield return new WaitForSecondsRealtime(4f);

        gm = GameManager.Instance ?? throw new InvalidOperationException("No GameManager after load.");
        result["environment"] = new JObject
        {
            ["id"] = gm.currentEnvironment?.id.ToString(),
            ["levelIndex"] = gm.currentLevelIndex,
            ["gameState"] = gm.gameState.ToString(),
            ["units"] = gm.units?.Count ?? -1,
            ["aliveNpcs"] = gm.aliveNpcs?.Count ?? -1,
            ["playerPosition"] = gm.PlayerPosition.ToString()
        };
        result["afterLoad"] = Snapshots(plugin);
        WriteResult();

        yield return TriggerCombatProbes(plugin!);
        yield return new WaitForSecondsRealtime(1f);
        result["afterProbes"] = Snapshots(plugin);
        WriteResult();

        Step("returning to ChurchHub");
        gm.GoToChurchHub(LoadingMode.Normal, null);
        yield return WaitForEnvironment(WorldEnvironmentIds.ChurchHub, 120f);
        yield return new WaitForSecondsRealtime(1f);
        Step("ChurchHub restored");
        WriteResult();
    }

    private IEnumerator PrepareFixture(int slot, int tier, int[] ranks, Action<object?> onPlugin)
    {
        object? plugin = null, panel = null, visit = null;
        float start = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - start < 10f)
        {
            plugin = GetStatic("SulfurNGPlus.Plugin", "Current");
            if (plugin != null)
            {
                panel = GetField(plugin, "panel");
                visit = panel == null ? null : GetField(panel, "visit");
                if (visit != null) break;
            }
            yield return null;
        }
        if (plugin == null || panel == null || visit == null)
            throw new InvalidOperationException("Developer panel visit was not available in ChurchHub.");
        onPlugin(plugin);

        Type visitType = visit.GetType();
        Type editType = visitType.Assembly.GetType("SulfurNGPlus.Profiles.Edit")
            ?? throw new TypeLoadException("Edit enum");
        MethodInfo execute = visitType.GetMethod("Execute", BindingFlags.Instance | BindingFlags.Public)
            ?? throw new MissingMethodException("DeveloperSession.Execute");
        Type areaType = execute.GetParameters()[4].ParameterType;
        object area = Enum.Parse(areaType, "Caves");
        bool armed = (bool)(visitType.GetProperty("Armed")?.GetValue(visit) ?? false);
        if (!armed)
        {
            object expected = visitType.GetProperty("Current")?.GetValue(visit)
                ?? throw new InvalidOperationException("No visit profile.");
            object progress = GetProp(expected, "Progress")!;
            int currentSlot = (int)GetProp(expected, "Slot")!;
            Guid generation = (Guid)GetProp(progress, "SlotGeneration")!;
            visitType.GetMethod("Arm", BindingFlags.Instance | BindingFlags.Public)!.Invoke(visit, new object[] { currentSlot, generation });
            Step("armed fixture slot=" + currentSlot);
        }

        object current = visitType.GetProperty("Current")!.GetValue(visit)!;
        object curProgress = GetProp(current, "Progress")!;
        int curTier = (int)GetProp(curProgress, "Tier")!;
        if (curTier != tier)
        {
            object editTier = Enum.Parse(editType, "Tier");
            execute.Invoke(visit, new object?[] { current, editTier, tier, null, area });
            yield return null;
            yield return null;
            current = visitType.GetProperty("Current")!.GetValue(visit)!;
            Step("fixture tier set to " + tier);
        }

        object selection = GetProp(GetProp(current, "Progress")!, "Selection")!;
        int[] existing = ((IEnumerable<int>)GetProp(selection, "Ranks")!).ToArray();
        if (!existing.SequenceEqual(ranks))
        {
            object editRanks = Enum.Parse(editType, "Ranks");
            execute.Invoke(visit, new object?[] { current, editRanks, 0, ranks, area });
            yield return null;
            yield return null;
            Step("fixture ranks set");
        }
        yield return new WaitForSecondsRealtime(0.3f);
        result["fixture"] = new JObject { ["profile"] = ProfileSummary(plugin) };
        WriteResult();
    }

    private JObject ProfileSummary(object? plugin)
    {
        if (plugin == null) return new JObject { ["found"] = false };
        object? profile = GetProp(plugin, "CurrentProfile");
        if (profile == null) return new JObject { ["found"] = false };
        object? progress = GetProp(profile, "Progress");
        object? selection = progress == null ? null : GetProp(progress, "Selection");
        return new JObject
        {
            ["found"] = true,
            ["slot"] = V(GetProp(profile, "Slot")),
            ["revision"] = V(GetProp(profile, "Revision")),
            ["testModified"] = V(GetProp(profile, "TestModified")),
            ["tier"] = V(progress == null ? null : GetProp(progress, "Tier")),
            ["sin"] = V(selection == null ? null : GetProp(selection, "Sin")),
            ["cap"] = V(selection == null ? null : GetProp(selection, "Cap")),
            ["ranks"] = V(selection == null ? null : GetProp(selection, "Ranks")),
            ["generation"] = V(progress == null ? null : GetProp(progress, "SlotGeneration")?.ToString())
        };
    }

    private static int[] ParseRanks(string text, int tier)
    {
        if (text.Equals("allocate", StringComparison.OrdinalIgnoreCase))
            return Allocate(tier);
        if (text.Equals("zero", StringComparison.OrdinalIgnoreCase))
            return new int[9];
        string[] parts = text.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 9) throw new ArgumentException("ranks must be 'allocate', 'zero' or nine comma-separated integers.");
        return parts.Select(p => int.Parse(p.Trim(), CultureInfo.InvariantCulture)).ToArray();
    }

    private static int[] Allocate(int tier)
    {
        Type t = FindType("SulfurNGPlus.Profiles.DeveloperSession") ?? throw new TypeLoadException("DeveloperSession");
        MethodInfo m = t.GetMethod("Allocate", BindingFlags.Static | BindingFlags.Public) ?? throw new MissingMethodException("Allocate");
        return (int[])m.Invoke(null, new object[] { tier })!;
    }

    private static int ComputeSin(int[] ranks)
    {
        // FDD costs in modifier order.
        int[] costs = { 1, 1, 1, 2, 1, 1, 1, 1, 1 };
        int sin = 0;
        for (int i = 0; i < ranks.Length && i < costs.Length; i++) sin += ranks[i] * costs[i];
        return sin;
    }

    private void ResetTelemetry(object? plugin)
    {
        if (plugin == null) return;
        foreach (string field in new[] { "CombatRuntime", "RewardsRuntime" })
        {
            object? runtime = GetField(plugin, field);
            runtime?.GetType().GetMethod("ResetTelemetry", BindingFlags.Instance | BindingFlags.Public)?.Invoke(runtime, null);
        }
    }

    private JObject Snapshots(object? plugin)
    {
        var obj = new JObject();
        if (plugin == null) return obj;
        foreach (string field in new[] { "CombatRuntime", "RewardsRuntime", "WeaponRuntime" })
        {
            object? runtime = GetField(plugin, field);
            if (runtime == null) { obj[field] = "missing"; continue; }
            MethodInfo? snapshot = runtime.GetType().GetMethod("Snapshot",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            try { obj[field] = snapshot == null ? "no Snapshot" : V(snapshot.Invoke(runtime, null)); }
            catch (Exception e) { obj[field] = "error: " + (e.InnerException ?? e).Message; }
        }
        return obj;
    }

    private IEnumerator TriggerCombatProbes(object plugin)
    {
        var report = new JObject();
        result["probes"] = report;
        GameManager gm = GameManager.Instance ?? throw new InvalidOperationException("No GameManager.");
        object? player = GetProp(gm, "PlayerUnit");
        report["playerFound"] = player != null;
        var enemyList = new List<object>();
        if (gm.aliveNpcs != null)
            foreach (object? npc in (IEnumerable)gm.aliveNpcs)
                if (npc != null) enemyList.Add(npc);
        report["aliveNpcCount"] = enemyList.Count;
        var unitReport = new JArray();
        foreach (object e in enemyList)
        {
            unitReport.Add(new JObject
            {
                ["name"] = V(GetProp(GetProp(e, "unitSO"), "name")),
                ["isBoss"] = V(GetProp(e, "IsBoss")),
                ["maxHealth"] = V(HealthOf(e)),
                ["factionId"] = V(GetProp(e, "FactionId")),
                ["hostileToPlayer"] = V(player == null ? null : IsHostile(e, player))
            });
        }
        report["enemies"] = unitReport;
        object? enemy = enemyList.FirstOrDefault(e => IsCombatProbeTarget(e, player)) ?? enemyList.FirstOrDefault();
        report["enemyFound"] = enemy != null;
        if (enemy != null)
        {
            report["enemyName"] = V(GetProp(GetProp(enemy, "unitSO"), "name"));
            report["enemyIsBoss"] = V(GetProp(enemy, "IsBoss"));
            report["enemyMaxHealth"] = V(HealthOf(enemy));
        }
        report["playerMaxHealth"] = V(HealthOf(player));

        if (enemy != null)
            report["reinvokeSpawn"] = TryProbe("spawn", () => ProbeReinvokeSpawn(enemy));
        if (player != null && enemy != null)
            report["incomingDamage"] = TryProbe("enemy_damage", () => ProbeIncomingDamage(player, enemy));
        if (enemy != null)
        {
            report["enemySpeed"] = TryProbe("movement", () => ProbeEnemySpeed(enemy));
            report["enemyCooldown"] = TryProbe("attack_cooldown", () => ProbeEnemyCooldown(enemy));
        }
        if (player != null)
            report["playerHealing"] = TryProbe("healing", () => ProbePlayerHealing(player));
        report["snapshot"] = Snapshots(plugin);
        WriteResult();
        yield return null;
    }

    private static bool IsCombatProbeTarget(object unit, object? player)
    {
        object? def = GetProp(unit, "unitSO");
        string name = GetProp(def, "name") as string ?? "";
        if (name.IndexOf("civilian", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("chicken", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("critter", StringComparison.OrdinalIgnoreCase) >= 0) return false;
        return player == null || Equals(IsHostile(unit, player), true);
    }

    private static object? IsHostile(object unit, object player)
    {
        MethodInfo? m = unit.GetType().GetMethod("IsHostileTo", BindingFlags.Instance | BindingFlags.Public, null, new[] { player.GetType() }, null)
            ?? unit.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public).FirstOrDefault(x => x.Name == "IsHostileTo" && x.GetParameters().Length == 1);
        return m?.Invoke(unit, new[] { player });
    }

    private JObject ProbeReinvokeSpawn(object enemy)
    {
        float? before = HealthOf(enemy) as float?;
        MethodInfo? spawn = enemy.GetType().GetMethod("Spawn", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
        if (spawn == null) return new JObject { ["ok"] = false, ["error"] = "Spawn not found" };
        object? result = spawn.Invoke(enemy, null);
        return new JObject
        {
            ["ok"] = true,
            ["before"] = V(before),
            ["after"] = V(HealthOf(enemy)),
            ["snapshot"] = Snapshots(GetStatic("SulfurNGPlus.Plugin", "Current"))
        };
    }

    private static object? HealthOf(object? unit)
    {
        if (unit == null) return null;
        object? stats = GetProp(unit, "Stats");
        if (stats == null) return null;
        Type? attrs = FindType("PerfectRandom.Sulfur.Core.Stats.EntityAttributes");
        FieldInfo? maxHealth = attrs?.GetField("Stat_MaxHealth", BindingFlags.Public | BindingFlags.Static);
        if (maxHealth == null) return null;
        MethodInfo? getAttribute = stats.GetType().GetMethod("GetAttribute", new[] { maxHealth.FieldType });
        return getAttribute?.Invoke(stats, new[] { maxHealth.GetValue(null) });
    }

    private JObject TryProbe(string name, Func<JObject> action)
    {
        try { return action(); }
        catch (Exception e)
        {
            Exception inner = e is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : e;
            Step("probe " + name + " error: " + inner.GetType().Name + ": " + inner.Message);
            return new JObject { ["ok"] = false, ["error"] = inner.GetType().Name + ": " + inner.Message };
        }
    }

    private JObject ProbeIncomingDamage(object player, object enemy)
    {
        Type unitType = player.GetType();
        Type damageType = FindType("PerfectRandom.Sulfur.Core.Units.DamageSourceData")
            ?? throw new TypeLoadException("DamageSourceData");
        Type hitType = FindType("PerfectRandom.Sulfur.Core.Hitmesh+Data")
            ?? throw new TypeLoadException("Hitmesh.Data");
        object source = Activator.CreateInstance(damageType)!;
        FieldInfo sourceUnit = damageType.GetField("sourceUnit", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException("DamageSourceData.sourceUnit");
        sourceUnit.SetValue(source, enemy);
        MethodInfo receive = unitType.GetMethod("ReceiveDamage", BindingFlags.Instance | BindingFlags.Public, null,
            new[] { typeof(float), damageType, hitType, typeof(Vector3?) }, null)
            ?? throw new MissingMethodException("Unit.ReceiveDamage(float, DamageSourceData, Hitmesh.Data, Vector3?)");
        object? hit = hitType.IsValueType ? Activator.CreateInstance(hitType) : null;
        object? result = receive.Invoke(player, new[] { 10f, source, hit, null });
        return new JObject
        {
            ["ok"] = true,
            ["requested"] = 10.0,
            ["returned"] = V(result),
            ["playerHealthAfter"] = V(HealthOf(player)),
            ["snapshot"] = Snapshots(GetStatic("SulfurNGPlus.Plugin", "Current"))
        };
    }

    private JObject ProbeEnemySpeed(object enemy)
    {
        MethodInfo? setSpeed = enemy.GetType().GetMethod("SetUnitSpeed", BindingFlags.Instance | BindingFlags.Public, null,
            new[] { typeof(float) }, null);
        if (setSpeed == null) return new JObject { ["ok"] = false, ["error"] = "Npc.SetUnitSpeed not found" };
        setSpeed.Invoke(enemy, new object[] { 1f });
        return new JObject { ["ok"] = true, ["requestedSpeed"] = 1.0 };
    }

    private JObject ProbeEnemyCooldown(object enemy)
    {
        MethodInfo? cooldown = enemy.GetType().GetMethod("StartAttackCooldown", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
        if (cooldown == null) return new JObject { ["ok"] = false, ["error"] = "Npc.StartAttackCooldown not found" };
        cooldown.Invoke(enemy, null);
        return new JObject { ["ok"] = true };
    }

    private JObject ProbePlayerHealing(object player)
    {
        object? stats = GetProp(player, "Stats") ?? throw new InvalidOperationException("No Stats on player.");
        Type attrType = FindType("PerfectRandom.Sulfur.Core.Stats.EntityAttribute") ?? throw new TypeLoadException("EntityAttribute");
        Type attrsType = FindType("PerfectRandom.Sulfur.Core.Stats.EntityAttributes") ?? throw new TypeLoadException("EntityAttributes");
        FieldInfo currentHealth = attrsType.GetField("Status_CurrentHealth", BindingFlags.Public | BindingFlags.Static)
            ?? throw new MissingFieldException("EntityAttributes.Status_CurrentHealth");
        object? enumValue = currentHealth.GetValue(null);
        Type assetType = FindType("PerfectRandom.Sulfur.Core.AssetAccess")
            ?? throw new TypeLoadException("AssetAccess");
        MethodInfo getAsset = assetType.GetMethods(BindingFlags.Static | BindingFlags.Public)
            .FirstOrDefault(m => m.Name == "GetAsset" && m.GetParameters().Length == 1 &&
                m.GetParameters()[0].ParameterType == attrsType)
            ?? throw new MissingMethodException("AssetAccess.GetAsset(EntityAttributes)");
        object attribute = getAsset.Invoke(null, new[] { enumValue })
            ?? throw new InvalidOperationException("EntityAttribute asset was null.");
        MethodInfo modify = stats.GetType().GetMethod("ModifyStatus", BindingFlags.Instance | BindingFlags.Public, null,
            new[] { attrType, typeof(float), typeof(bool) }, null)
            ?? throw new MissingMethodException("EntityStats.ModifyStatus(EntityAttribute, float, bool)");
        object? result = modify.Invoke(stats, new[] { attribute, 10f, false });
        return new JObject
        {
            ["ok"] = true,
            ["requested"] = 10.0,
            ["returned"] = V(result),
            ["healthAfter"] = V(HealthOf(player))
        };
    }

    private IEnumerator WaitForStable(float timeout)
    {
        float start = Time.realtimeSinceStartup;
        float nextPress = 0f;
        string last = "";
        float sameSince = 0f;
        while (Time.realtimeSinceStartup - start < timeout)
        {
            GameManager? gm = GameManager.Instance;
            if (gm != null && gm.currentEnvironment != null && gm.gameState == GameState.Running)
            {
                string id = gm.currentEnvironment.id.ToString();
                if (id != last) { last = id; sameSince = Time.realtimeSinceStartup; }
                else if (Time.realtimeSinceStartup - sameSince >= 2f) yield break;
            }
            else
            {
                last = "";
            }
            if (Time.realtimeSinceStartup >= nextPress)
            {
                nextPress = Time.realtimeSinceStartup + 0.75f;
                yield return PressKey(Key.Space);
            }
            yield return null;
        }
        GameManager? final = GameManager.Instance;
        throw new TimeoutException($"Timed out waiting for stable running game; state={final?.gameState} env={final?.currentEnvironment?.id}.");
    }

    private IEnumerator WaitForRunning(float timeout)
    {
        float start = Time.realtimeSinceStartup;
        float nextPress = 0f;
        while (Time.realtimeSinceStartup - start < timeout)
        {
            GameManager? gm = GameManager.Instance;
            if (gm != null && gm.currentEnvironment != null && gm.gameState == GameState.Running)
                yield break;
            if (Time.realtimeSinceStartup >= nextPress)
            {
                nextPress = Time.realtimeSinceStartup + 0.75f;
                yield return PressKey(Key.Space);
            }
            yield return null;
        }
        GameManager? final = GameManager.Instance;
        throw new TimeoutException($"Timed out waiting for running game; state={final?.gameState} env={final?.currentEnvironment?.id}.");
    }

    private IEnumerator WaitForEnvironment(WorldEnvironmentIds expected, float timeout)
    {
        float start = Time.realtimeSinceStartup;
        float nextPress = 0f;
        while (Time.realtimeSinceStartup - start < timeout)
        {
            GameManager? gm = GameManager.Instance;
            if (gm != null)
            {
                var env = gm.currentEnvironment;
                if (env != null && env.id == expected && gm.gameState == GameState.Running)
                    yield break;
                if (Time.realtimeSinceStartup >= nextPress)
                {
                    nextPress = Time.realtimeSinceStartup + 0.75f;
                    yield return PressKey(Key.Space);
                }
            }
            yield return null;
        }
        GameManager? final = GameManager.Instance;
        throw new TimeoutException($"Timed out waiting for {expected}; state={final?.gameState} env={final?.currentEnvironment?.id}.");
    }

    private static IEnumerator PressKey(Key key)
    {
        Keyboard? kb = Keyboard.current;
        if (kb == null) yield break;
        InputSystem.QueueStateEvent(kb, new KeyboardState(key));
        for (int i = 0; i < 3; i++) yield return null;
        InputSystem.QueueStateEvent(kb, new KeyboardState());
        for (int i = 0; i < 2; i++) yield return null;
    }

    private void Step(string name)
    {
        steps.Add(new JObject { ["t"] = DateTime.UtcNow.ToString("HH:mm:ss.fff"), ["step"] = name });
        Logger.LogInfo("[HARNESS] " + name);
        if (active) WriteResult();
    }

    private void WriteResult()
    {
        if (resultPath.Length == 0) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(resultPath)!);
            string tmp = resultPath + ".tmp";
            File.WriteAllText(tmp, result.ToString(Formatting.Indented));
            if (File.Exists(resultPath)) File.Delete(resultPath);
            File.Move(tmp, resultPath);
        }
        catch (Exception e) { Logger.LogWarning("[HARNESS] result write failed: " + e.Message); }
    }

    private static string Get(Dictionary<string, string> d, string key, string fallback) =>
        d.TryGetValue(key, out string? value) && value.Length > 0 ? value : fallback;

    private static Type? FindType(string fullName)
    {
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type? type = asm.GetType(fullName, false);
            if (type != null) return type;
        }
        return null;
    }

    private static object? FindActive(string fullName)
    {
        Type? type = FindType(fullName);
        if (type == null) return null;
        foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(type))
        {
            if (o is Component c && c.gameObject.activeInHierarchy && c.gameObject.scene.IsValid()) return c;
        }
        return null;
    }

    private static object? FindAny(string fullName)
    {
        Type? type = FindType(fullName);
        if (type == null) return null;
        return Resources.FindObjectsOfTypeAll(type).FirstOrDefault();
    }

    private static object? GetStatic(string fullName, string property)
    {
        Type? type = FindType(fullName);
        PropertyInfo? p = type?.GetProperty(property, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        return p?.GetValue(null);
    }

    private static object? GetProp(object target, string name)
    {
        for (Type? t = target.GetType(); t != null; t = t.BaseType)
        {
            PropertyInfo? p = t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (p != null) return p.GetValue(target);
            FieldInfo? f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (f != null) return f.GetValue(target);
        }
        return null;
    }

    private static object? GetField(object target, string name)
    {
        for (Type? t = target.GetType(); t != null; t = t.BaseType)
        {
            FieldInfo? f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (f != null) return f.GetValue(target);
        }
        return null;
    }
}

