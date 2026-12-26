using System;
using System.IO;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.DataStorage;
using SulfurNGPlus.Profiles;
using SulfurNGPlus.Rules;

namespace SulfurNGPlus;

public sealed partial class Plugin
{
    private CampaignSession? campaign;
    private bool inspectedCompletion;

    private void PatchCampaign()
    {
        var level = new[] { typeof(WorldEnvironmentIds), typeof(int), typeof(LoadingMode), typeof(string) };
        hooks.Patch(AccessTools.Method(typeof(GameManager), "GoToLevel", level), prefix: Callback(nameof(Going)));
        hooks.Patch(AccessTools.Method(typeof(GameManager), "StartLevelRoutineGraph", level), prefix: Callback(nameof(Generating)));
        hooks.Patch(AccessTools.Method(typeof(GameManager), "PlayerDied", Type.EmptyTypes), prefix: Callback(nameof(Died)));
        hooks.Patch(AccessTools.Method(typeof(GameManager), "CompleteLevel", Type.EmptyTypes), prefix: Callback(nameof(Completing)));
        hooks.Patch(AccessTools.Method(typeof(PlayerProgress), "SaveResumeState"), postfix: Callback(nameof(Saved)));
        hooks.Patch(AccessTools.Method(typeof(PlayerProgress), "ClearResumeState"), postfix: Callback(nameof(Forgot)));
        hooks.Patch(AccessTools.Method(typeof(AchievementManager), "OnCompleteEnvironment",
            new[] { typeof(WorldEnvironmentIds), typeof(WorldEnvironmentIds) }), postfix: Callback(nameof(Completed)));
        var witch = typeof(PerfectRandom.Sulfur.Gameplay.WitchBossController);
        hooks.Patch(AccessTools.Method(witch, "WitchDeath"), prefix: Callback(nameof(WitchDying)), postfix: Callback(nameof(WitchKilled)));
    }

    private CampaignSession NewSession(Profile current) =>
        new(store, current, _ => ExpeditionHooksReady, diagnostics.Record);

    private bool BindCampaign(GameManager gm, SulfurSaveState save)
    {
        if (requestedSlot == 0 || ReferenceEquals(previous, save) ||
            save.loadResult != LoadResults.OK || save.HARDCORE_DEAD) return false;
        if (bound == null)
        {
            // A failed native load can construct a replacement character in slot 1.
            if (save.slotIndex != requestedSlot || newSave != ReferenceEquals(constructed, save))
                throw new InvalidDataException("Unconfirmed slot identity.");
            if (newSave) { store.Archive(save.slotIndex); WeaponRuntime?.ArchiveSlot(save.slotIndex); }
            profile = store.Open(save.slotIndex);
            storageProfile = profile;
            bound = save;
            previous = constructed = null;
            diagnostics.Bind(profile);
            campaign = NewSession(profile);
        }
        if (!ReferenceEquals(bound, save) || save.slotIndex != profile!.Slot) return false;
        if (!inspectedCompletion && gm.environmentsInOrder != null && save.CHECKPOINTS != null)
        {
            inspectedCompletion = true;
            float progress = save.GetGameProgress(gm.environmentsInOrder);
            bool reached = PlayerProgress.HasReachedEnvironment(WorldEnvironmentIds.EndlessMode);
            diagnostics.Record($"event=completion_evidence source=native progress={progress:R} endlessCheckpoint={reached}");
            campaign!.Recognize(progress, reached);
            Publish();
        }
        return true;
    }

    private void Publish()
    {
        if (campaign == null) return;
        profile = campaign.Current;
        diagnostics.UpdateProfile(profile);
        diagnostics.Attempt = campaign.Active;
    }

    // Never propagate adapter or storage exceptions into a vanilla save, death or level change.
    private static void Observe(Action<Plugin, GameManager, SulfurSaveState, CampaignSession> action, bool bind = false)
    {
        var plugin = instance;
        if (plugin == null || !plugin.ready) return;
        try
        {
            var gm = GameManager.Instance;
            var save = SulfurSaveState.active;
            if (gm == null || save == null || (!bind && plugin.bound == null) || !plugin.BindCampaign(gm, save)) return;
            action(plugin, gm, save, plugin.campaign!);
            plugin.Publish();
        }
        catch (Exception e) { plugin.Stop(e); }
    }

    // DoStartup reads RESUME_* then GoToLevel immediately clears them. Inspect
    // those fields here, before the native call, never by polling after loading.
    private static void Going(WorldEnvironmentIds __0, int __1, LoadingMode __2) =>
        Observe((p, gm, save, session) =>
        {
            p.LeaveChurch();
            string raw = __0.ToString();
            p.diagnostics.Record($"event=go source=native raw={raw} stage={__1} mode={__2}");
            if (__2 != LoadingMode.Normal || (!Campaign.Resolve(raw).HasValue &&
                __0 != WorldEnvironmentIds.Act_02_Bridge && __0 != WorldEnvironmentIds.Act_03_Canyon))
            {
                session.End(__0 == WorldEnvironmentIds.ChurchHub ? "return" : "not_campaign");
                return;
            }
            if (session.Active != null) return;
            if (save.RESUME_ENVIRONMENT != WorldEnvironmentIds.None)
            {
                if (save.RESUME_ENVIRONMENT != __0 || save.RESUME_LEVEL_INDEX != __1 ||
                    !session.Start(raw, __1, false, save.GAME_TICK))
                    p.Logger.LogWarning("[NG+] Resume mismatch. Campaign credit disabled until return to Church.");
                return;
            }
            session.Start(raw, __1, gm.IsPlayerAtChurch);
        }, bind: true);

    // Linked stages enter this factory directly through SwitchLevelRoutine.
    private static void Generating(WorldEnvironmentIds __0, int __1, LoadingMode __2) =>
        Observe((p, gm, save, session) =>
        {
            if (__2 != LoadingMode.Normal) session.End(__2.ToString());
            else session.Transition(__0.ToString(), __1);
        });

    private static void Saved(WorldEnvironmentIds __0, int __1) =>
        Observe((p, gm, save, session) =>
        {
            if (save.RESUME_ENVIRONMENT == __0 && save.RESUME_LEVEL_INDEX == __1 &&
                gm.currentEnvironment != null && gm.currentEnvironment.id == __0 && gm.currentLevelIndex == __1)
                session.Checkpoint(__0.ToString(), __1, save.GAME_TICK);
        });

    private static void Forgot() => Observe((p, gm, save, session) => session.ForgetCheckpoint());
    private static void Died() => Observe((p, gm, save, session) => session.End("death"));

    private static void Completing() => Observe((p, gm, save, session) =>
    {
        if (!gm.IsEndless && gm.currentEnvironment != null)
            session.BeginExit(gm.currentEnvironment.id.ToString(), gm.currentLevelIndex);
    });

    private static void Completed(WorldEnvironmentIds __0, WorldEnvironmentIds __1) =>
        Observe((p, gm, save, session) =>
        {
            p.diagnostics.Record($"event=exit source=native outgoing={__0} destination={__1} index={gm.currentLevelIndex}");
            if (gm.IsEndless || gm.currentEnvironment == null || gm.currentEnvironment.id != __0 ||
                __0 == WorldEnvironmentIds.Act_03_EndChurch) return;
            session.FinishExit(__0.ToString(), gm.currentLevelIndex);
        });

    private static void WitchDying(out Expedition? __state) => __state = instance?.campaign?.Active;

    private static void WitchKilled(WorldEnvironmentIds ___unlocksEnvironment, Expedition? __state) =>
        Observe((p, gm, save, session) =>
        {
            if (gm.IsEndless || gm.currentEnvironment == null ||
                gm.currentEnvironment.id != WorldEnvironmentIds.Act_03_EndChurch ||
                ___unlocksEnvironment != WorldEnvironmentIds.EndlessMode ||
                !PlayerProgress.HasReachedEnvironment(___unlocksEnvironment))
            {
                p.diagnostics.Record($"event=reject source=native reason=witch_evidence unlock={___unlocksEnvironment}");
                return;
            }
            session.Clear(__state, gm.currentEnvironment.id.ToString(), true);
        });
}
