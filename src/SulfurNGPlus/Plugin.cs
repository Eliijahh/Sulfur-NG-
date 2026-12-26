using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using System;
using System.IO;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.UI;
using SulfurNGPlus.Combat;
using SulfurNGPlus.Profiles;
using SulfurNGPlus.Passives;
using SulfurNGPlus.Rules;
using SulfurNGPlus.Weapons;
using UnityEngine;

namespace SulfurNGPlus;

[BepInPlugin("sulfur.ngplus.core", "SULFUR NG+", "0.9.0")]
[BepInProcess("Sulfur.exe")]
[BepInDependency(NpcFramework, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(Pressure, BepInDependency.DependencyFlags.SoftDependency)]
public sealed partial class Plugin : BaseUnityPlugin
{
    private const string NpcFramework = "chillvibes.sulfur.npcframework";
    private const string Pressure = "ryuka.sulfur.dynamicpressure";
    private static Plugin? instance;
    internal static Plugin? Current => instance;
    private readonly Harmony hooks = new("sulfur.ngplus.core.profiles");
    private ProfileStore store = null!;
    private Diagnostics diagnostics = null!;
    internal CombatRuntime CombatRuntime = null!;
    internal RewardsRuntime RewardsRuntime = null!;
    internal WeaponRuntime WeaponRuntime = null!;
    internal CampaignSession? RunningCampaign => campaign;
    internal Profile? CurrentProfile => profile ?? storageProfile;
    internal bool Ready => ready;
    internal bool ExpeditionHooksReady =>
        CombatRuntime != null && RewardsRuntime != null && WeaponRuntime != null &&
        CombatRuntime.Installed && RewardsRuntime.Installed && WeaponRuntime.Installed;
    internal void CombatLog(string message) => Logger.LogInfo("[NG+] " + message);
    internal void CombatWarn(string message) => Logger.LogWarning("[NG+] " + message);
    internal void CombatError(string message) => Logger.LogError("[NG+] " + message);
    internal void CombatEvent(string message) => diagnostics?.Record(message);
    internal void RewardLog(string message) => Logger.LogInfo("[NG+] " + message);
    internal void RewardWarn(string message) => Logger.LogWarning("[NG+] " + message);
    internal void RewardError(string message) => Logger.LogError("[NG+] " + message);
    internal void RewardEvent(string message) => diagnostics?.Record(message);
    internal void WeaponLog(string message) => Logger.LogInfo("[NG+] " + message);
    internal void WeaponWarn(string message) => Logger.LogWarning("[NG+] " + message);
    internal void WeaponError(string message) => Logger.LogError("[NG+] " + message);
    internal void WeaponEvent(string message) => diagnostics?.Record(message);
    private ConfigEntry<bool> enabledTools = null!;
    private DebugPanel? panel;
    private SulfurSaveState? bound;
    private SulfurSaveState? constructed;
    private SulfurSaveState? previous;
    private Profile? profile;
    private Profile? storageProfile;
    private int requestedSlot;
    private bool newSave, ready, church;
    private Area lastArea;
    private string environment = "";

    private void Awake()
    {
        Logger.LogInfo("[NG+] Phase 9: verification build (0.9.0). Gameplay features match Phase 8 with save-callback latch and compatibility checks.");
        Logger.LogInfo($"[NG+] Rules: {SinSelection.Definitions.Count} modifiers, " +
            $"{SinSelection.MaxTier} tiers, {SinSelection.MaxSin} maximum Sin.");
        ReportPlugin(NpcFramework);
        ReportPlugin(Pressure);

        enabledTools = Config.Bind("Developer", "Enabled", false, "Enable test tools on next launch. Use disposable saves only.");
        var toggle = Config.Bind("Developer", "ToggleKey", new KeyboardShortcut(KeyCode.F6), "Toggle the NG+ developer panel.");
        var verbose = Config.Bind("Developer", "VerboseLogging", false, "Log profile and simulation events when developer mode is enabled.");
        var root = Path.Combine(Paths.ConfigPath, "SulfurNGPlus");
        store = new ProfileStore(Path.Combine(root, "saves"));
        diagnostics = new Diagnostics(root, Logger, () => enabledTools.Value && verbose.Value);
        CombatRuntime = new CombatRuntime(this);
        RewardsRuntime = new RewardsRuntime(this);
        WeaponRuntime = new WeaponRuntime(this, store, new WeaponStore(Path.Combine(root, "saves", "weapons")));
        diagnostics.ResetExtra = () =>
        {
            CombatRuntime.ResetTelemetry();
            RewardsRuntime.ResetTelemetry();
        };
        diagnostics.ExtraExport = CombatRuntime.Snapshot;
        diagnostics.RewardsExport = RewardsRuntime.Snapshot;
        diagnostics.WeaponsExport = WeaponRuntime.Snapshot;
        var passed = GameProbe.Check(Paths.ManagedPath, diagnostics.Assembly,
            message => Logger.LogWarning($"[NG+] {message}"));
        Logger.LogInfo($"[NG+] Startup probe: {(passed ? "PASS" : "REVIEW REQUIRED")}");
        if (!passed) return;
        try
        {
            instance = this;
            hooks.Patch(AccessTools.Method(typeof(MenuManager), "LaunchGameForSlotRoutine"),
                prefix: Callback(nameof(Launching)));
            hooks.Patch(AccessTools.Constructor(typeof(SulfurSaveState), new[] { typeof(int) }),
                postfix: Callback(nameof(Constructed)));
            hooks.Patch(AccessTools.Method(typeof(SulfurSaveState), "DeleteSlotData"),
                postfix: Callback(nameof(Deleted)));
            hooks.Patch(AccessTools.Method(typeof(GameManager), "GoToMainMenu"),
                prefix: Callback(nameof(Returning)));
            PatchCampaign();
            CombatRuntime.Install();
            RewardsRuntime.Install();
            WeaponRuntime.Install();
            if (enabledTools.Value)
            {
                panel = new DebugPanel(toggle, diagnostics);
                foreach (var method in new[] { "NavigateCancel", "CancelMenu", "PauseMenu" })
                    hooks.Patch(AccessTools.Method(typeof(PerfectRandom.Sulfur.Core.Input.InputReader), method),
                        prefix: Callback(nameof(CancelInput)));
            }
            ready = true;
            Logger.LogInfo($"[NG+] Profile hooks ready. Developer mode={panel != null}");
            Logger.LogInfo($"[NG+] Campaign hooks ready. Expedition effects={(ExpeditionHooksReady ? "ready" : "unavailable")} " +
                $"(combat={CombatRuntime.Installed}, rewards={RewardsRuntime.Installed}, weapons={WeaponRuntime.Installed}).");
        }
        catch (Exception e) { Stop(e); }
    }

    private static HarmonyMethod Callback(string name) => new(typeof(Plugin), name);
    private static void Constructed(SulfurSaveState __instance)
    {
        if (instance != null) instance.constructed = __instance;
    }

    private static void Launching(int __0, bool __1)
    {
        if (instance == null) return;
        instance.Unbind();
        instance.storageProfile = null;
        instance.previous = SulfurSaveState.active;
        instance.requestedSlot = __0;
        instance.newSave = __1;
        instance.constructed = null;
    }

    private static void Returning() => instance?.Unbind();
    private static bool CancelInput() => instance?.panel?.AllowCancel() ?? true;

    private static void Deleted(int __0)
    {
        var owner = instance;
        if (owner == null) return;
        try
        {
            if (owner.requestedSlot == __0) owner.Unbind();
            if (owner.storageProfile?.Slot == __0) owner.storageProfile = null;
            if (!File.Exists(SulfurSaveState.GetSlotFilePath(__0)))
            {
                owner.store.Archive(__0);
                owner.WeaponRuntime.ArchiveSlot(__0);
                owner.diagnostics.Record($"event=archive source=native slot={__0}");
            }
        }
        catch (Exception e) { owner.Stop(e); }
    }

    private void Update()
    {
        if (!ready) return;
        try { Tick(); }
        catch (Exception e) { Stop(e); }
    }

    private void Tick()
    {
        var gm = GameManager.Instance;
        var save = SulfurSaveState.active;
        if (bound != null && (bound != save || bound.slotIndex != profile?.Slot || bound.HARDCORE_DEAD))
            Unbind();
        if (gm == null || save == null || save.HARDCORE_DEAD || save.loadResult != LoadResults.OK ||
            gm.currentEnvironment == null || gm.isDestroyingLastLevel ||
            (gm.gameState != GameState.Running && gm.gameState != GameState.Paused))
        {
            panel?.Close();
            if (gm == null || gm.gameState == GameState.Loading || gm.currentEnvironment == null || gm.isDestroyingLastLevel)
                LeaveChurch();
            return;
        }
        if (bound == null && gm.gameState != GameState.Running) return;
        if (!BindCampaign(gm, save)) return;
        var id = gm.currentEnvironment.id;
        if (environment != id.ToString())
        {
            environment = id.ToString();
            var area = Campaign.Resolve(environment);
            if (area.HasValue) lastArea = area.Value;
            diagnostics.Record($"event=environment source=native raw={environment} area={area?.ToString() ?? "none"}");
        }
        if (panel == null) return;
        if (!enabledTools.Value) { LeaveChurch(); panel.Close(); return; }
        if (book != null) return;
        if (gm.IsPlayerAtChurch && campaign?.Active != null)
        {
            LeaveChurch();
            return;
        }
        if (!gm.IsPlayerAtChurch) LeaveChurch();
        else if (!church)
        {
            panel.Enter(store, profile!, lastArea);
            church = true;
        }
        panel.Tick(gm, environment, profile!, campaign?.Active);
        if (panel.Current != null && panel.Current != profile)
        {
            profile = panel.Current;
            campaign = NewSession(profile);
        }
    }

    private void LeaveChurch()
    {
        book?.Dispose();
        if (church) panel?.Leave();
        church = false;
    }

    private void Unbind()
    {
        LeaveChurch();
        panel?.Close();
        if (profile != null) diagnostics.Unbind();
        campaign = null;
        inspectedCompletion = false;
        bound = null;
        previous = constructed = null;
        profile = null;
        requestedSlot = 0;
        lastArea = Area.Caves;
        environment = "";
    }

    private void OnGUI()
    {
        if (!ready || panel == null) return;
        try { panel.Draw(); }
        catch (ExitGUIException) { throw; }
        catch (Exception e) { Stop(e); }
    }

    private void Stop(Exception error)
    {
        ready = false;
        Logger.LogError($"[NG+] Profile tools disabled: {error.GetType().Name} in {error.TargetSite?.Name}. " +
            "Verify plugin versions and profile/backup files before restarting.");
        Unbind();
        WeaponRuntime?.Uninstall();
        RewardsRuntime?.Uninstall();
        CombatRuntime?.Uninstall();
        hooks.UnpatchSelf();
    }

    private void OnDestroy()
    {
        ready = false;
        Unbind();
        WeaponRuntime?.Uninstall();
        RewardsRuntime?.Uninstall();
        CombatRuntime?.Uninstall();
        hooks.UnpatchSelf();
        instance = null;
    }

    private void ReportPlugin(string id)
    {
        if (Chainloader.PluginInfos.TryGetValue(id, out var plugin))
            Logger.LogInfo($"[NG+] {id} {plugin.Metadata.Version}, instance={plugin.Instance != null}");
        else
            Logger.LogInfo($"[NG+] {id} not registered (optional)");
    }
}
