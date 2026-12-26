using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SulfurNGPlus.Profiles;
using Xunit;

namespace SulfurNGPlus.Rules.Tests;

public sealed class CampaignTests : IDisposable
{
    private const string Caves = "Act_01_Caves", Town = "Act_01_Shanty", Witch = "Act_03_EndChurch";
    private readonly string root = Path.Combine(Path.GetTempPath(), "opencode", Guid.NewGuid().ToString("N"));
    private readonly ProfileStore store;
    private readonly List<string> events = new();

    public CampaignTests() => store = new ProfileStore(root);
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    private CampaignSession Load(bool hooksReady = true) => new(store, store.Open(1), _ => hooksReady, events.Add);

    private CampaignSession Seed(int tier, int sin, Area? remaining = null)
    {
        var p = store.Open(1);
        var selection = new SinSelection(tier, BalanceTests.Allocate(sin));
        store.Commit(p, new Progression(p.Progress.SlotGeneration, selection,
            remaining.HasValue ? Progression.RequiredAreas.Where(a => a != remaining) : null), true);
        return Load();
    }

    [Fact]
    public void ExistingCompletionIsPerSlotAndIdempotent()
    {
        var s = Load(false);
        s.Recognize(1, false);
        s.Recognize(0.99f, true);
        s.Recognize(float.NaN, true);
        Assert.Equal(0, store.Open(1).Progress.Tier);
        s.Recognize(1, true);
        Load(false).Recognize(1, true);
        var saved = store.Open(1);
        Assert.Equal(2, saved.Revision);
        Assert.Equal(1, saved.Progress.Tier);
        Assert.False(saved.TestModified);
        Assert.Equal(0, store.Open(2).Progress.Tier);
    }

    [Fact]
    public void FirstWitchRequiresCampaignDeathEvidenceAndDoesNotCreditNewTier()
    {
        var s = Load(false);
        Assert.True(s.Start(Caves, 0, true));
        Assert.Equal(ClearResult.UnmappedArea, s.Clear(s.Active, Witch, true));
        s.Transition(Witch, 0);
        s.BeginExit(Witch, 0);
        Assert.Equal(ClearResult.UnmappedArea, s.FinishExit(Witch, 1));
        Assert.Equal(ClearResult.Unlocked, s.Clear(s.Active, Witch, true));
        Assert.Equal(ClearResult.StaleAttempt, s.Clear(s.Active, Witch, true));
        var saved = store.Open(1);
        Assert.Equal(1, saved.Progress.Tier);
        Assert.Equal(0, saved.Progress.Selection.Sin);
        Assert.Empty(saved.Progress.Cleared);
        Assert.False(saved.TestModified);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void FinalOutgoingClearCommitsOnceAndResumeKeepsOriginalCap(int tier)
    {
        var s = Seed(tier, tier * 5, Area.Caves);
        Assert.True(s.Start(Caves, 0, true));
        var id = s.Active!.AttemptId;
        s.BeginExit(Caves, 0);
        s.Transition(Caves, 1);
        Assert.Equal(ClearResult.StaleAttempt, s.FinishExit(Caves, 2));
        Assert.Equal(9, s.Current.Progress.Cleared.Count);
        s.BeginExit(Caves, 1);
        Assert.Equal(tier == 8 ? ClearResult.Completed : ClearResult.Advanced, s.FinishExit(Caves, 2));
        Assert.Equal(ClearResult.StaleAttempt, s.FinishExit(Caves, 2));
        s.Transition(Town, 0);
        s.Checkpoint(Town, 0, 121);
        var resumed = Load();
        Assert.True(resumed.Start(Town, 0, false, 121));
        resumed.ForgetCheckpoint();
        Assert.Equal(id, resumed.Active!.AttemptId);
        Assert.Equal(tier, resumed.Active.Selection.Tier);
        Assert.Equal(Math.Min(8, tier + 1), resumed.Current.Progress.Tier);
        resumed.BeginExit(Town, 0);
        Assert.Equal(tier == 8 ? ClearResult.Duplicate : ClearResult.StaleAttempt, resumed.FinishExit(Town, 1));
        Assert.Equal(tier == 8 ? 10 : 0, store.Open(1).Progress.Cleared.Count);
        Assert.Null(store.Open(1).Resume);
    }

    [Theory]
    [InlineData("death")]
    [InlineData("return")]
    public void InterruptedRunPreservesEarlierCreditsAndRejectsLateExits(string reason)
    {
        var s = Seed(3, 15);
        s.Start(Caves, 0, true);
        var token = s.Active;
        s.BeginExit(Caves, 0);
        Assert.Equal(ClearResult.Credited, s.FinishExit(Caves, 1));
        s.Transition(Town, 0);
        s.Checkpoint(Town, 0, 10);
        s.BeginExit(Town, 0);
        s.End(reason);
        Assert.Null(store.Open(1).Resume);
        s.Start(Town, 0, true);
        Assert.Equal(ClearResult.StaleAttempt, s.FinishExit(Town, 1));
        Assert.Equal(ClearResult.StaleAttempt, s.Clear(token, Town, false));
        Assert.Equal(new[] { Area.Caves }, store.Open(1).Progress.Cleared);
    }

    [Theory]
    [InlineData(Modifier.EnemyDamage)]
    [InlineData(Modifier.EnemyHealth)]
    [InlineData(Modifier.MovementSpeed)]
    [InlineData(Modifier.AttackSpeed)]
    [InlineData(Modifier.Density)]
    [InlineData(Modifier.EliteChance)]
    [InlineData(Modifier.ReducedHealing)]
    [InlineData(Modifier.BossDamage)]
    [InlineData(Modifier.BossHealth)]
    public void AnyUnavailableRankBlocksDeparture(Modifier missing)
    {
        var initial = store.Open(1);
        var ranks = new int[9];
        ranks[(int)missing] = 1;
        store.Commit(initial, new Progression(initial.Progress.SlotGeneration, new SinSelection(1, ranks)), true);
        var blocked = new CampaignSession(store, store.Open(1), id => id != missing, events.Add);
        Assert.False(blocked.Start(Caves, 0, true));
        Assert.Null(blocked.Active);
        Assert.Contains(events, e => e.Contains("inactive_modifier") && e.Contains(missing.ToString()));
        var allowed = Load();
        Assert.True(allowed.Start(Caves, 0, true));
    }

    [Fact]
    public void LowerSinAndUnavailableHooksCannotAdvance()
    {
        var s = Seed(3, 14, Area.Caves);
        Assert.False(Load(false).Start(Caves, 0, true));
        Assert.Contains(events, e => e.Contains("inactive_modifier"));
        s.Start(Caves, 0, true);
        s.BeginExit(Caves, 0);
        Assert.Equal(ClearResult.BelowCap, s.FinishExit(Caves, 1));
        Assert.Equal(9, store.Open(1).Progress.Cleared.Count);
        Assert.Contains(events, e => e.Contains("below_cap"));
    }

    [Fact]
    public void ResumeNeedsMatchingNativeAndSidecarState()
    {
        var s = Seed(2, 10);
        Assert.False(s.Start(Caves, 0, false, 99));
        s.Start(Caves, 0, true);
        s.Checkpoint(Caves, 0, 99);
        Assert.False(Load().Start(Town, 0, true, 99));
        Assert.False(Load().Start(Caves, 1, false, 99));
        Assert.False(Load().Start(Caves, 0, false, 100));
        var wrong = Load();
        wrong.Current.Resume!.Generation = Guid.NewGuid();
        Assert.False(wrong.Start(Caves, 0, false, 99));
        wrong = Load();
        wrong.Current.Resume!.Ranks!["EnemyDamage"] = 0;
        Assert.False(wrong.Start(Caves, 0, false, 99));
        Assert.Null(wrong.Active);
        var valid = Load();
        Assert.True(valid.Start(Caves, 0, false, 99));
        Assert.Equal(ClearResult.StaleAttempt, valid.Clear(s.Active, Caves, false));
        valid.BeginExit(Caves, 0);
        Assert.Equal(ClearResult.Credited, valid.FinishExit(Caves, 1));
    }

    [Theory]
    [InlineData("EndlessMode")]
    [InlineData("ChallengeEnvironments")]
    [InlineData("DebugChapter")]
    [InlineData("Onboarding")]
    [InlineData("ChurchHub")]
    public void ExcludedRoutesCannotBeginOrContinue(string raw)
    {
        var s = Seed(1, 5);
        Assert.False(s.Start(raw, 0, true));
        Assert.False(s.Start(Caves, 0, false));
        Assert.False(s.Start(Caves, 2, true));
        Assert.True(s.Start(Caves, 0, true));
        s.Transition(raw, 0);
        s.Transition(Town, 0);
        Assert.Null(s.Active);
        Assert.Empty(store.Open(1).Progress.Cleared);
    }

    [Fact]
    public void ConnectorsPreserveIdentityAndAliasesCountOnce()
    {
        var s = Seed(1, 5);
        s.Start("Act_01_HedgemazeFromChurch", 0, true);
        var token = s.Active;
        s.BeginExit("Act_01_Hedgemaze", 0);
        Assert.Equal(ClearResult.Credited, s.FinishExit("Act_01_Hedgemaze", 1));
        foreach (string route in new[] { "Act_02_Bridge", "Act_03_Canyon" })
        {
            s.Transition(route, 0);
            Assert.Equal(ClearResult.UnmappedArea, s.Clear(token, route, false));
        }
        s.Transition("Act_01_Hedgemaze", 0);
        Assert.Equal(ClearResult.Duplicate, s.Clear(token, "Act_01_Hedgemaze", false));
        Assert.Single(store.Open(1).Progress.Cleared);
    }

    [Fact]
    public void LinkedCampaignThroughWitchAdvancesOnlyAfterLastClear()
    {
        var s = Seed(1, 5);
        Assert.True(s.Start(Caves, 0, true));
        var token = s.Active;
        foreach (var area in Progression.RequiredAreas.Where(a => a != Area.Witch))
        {
            string route = Campaign.EnvironmentId(area);
            s.Transition(route, 0);
            s.BeginExit(route, 0);
            Assert.Equal(ClearResult.Credited, s.FinishExit(route, 1));
            Assert.Equal(1, store.Open(1).Progress.Tier);
        }
        s.Transition(Witch, 0);
        Assert.Equal(ClearResult.Advanced, s.Clear(token, Witch, true));
        Assert.Equal(ClearResult.StaleAttempt, s.Clear(token, Witch, true));
        var persisted = store.Open(1).Progress;
        Assert.Equal(2, persisted.Tier);
        Assert.Equal(5, persisted.Selection.Sin);
        Assert.Empty(persisted.Cleared);
    }

    [Fact]
    public void MismatchedStageAndRouteCannotCreditAnotherArea()
    {
        var s = Seed(1, 5);
        s.Start(Caves, 0, true);
        s.BeginExit(Town, 0);
        Assert.Equal(ClearResult.StaleAttempt, s.FinishExit(Caves, 1));
        s.BeginExit(Caves, 0);
        Assert.Equal(ClearResult.StaleAttempt, s.FinishExit(Caves, 2));
        s.BeginExit(Caves, 0);
        Assert.Equal(ClearResult.UnmappedArea, s.FinishExit(Town, 1));
        Assert.Empty(store.Open(1).Progress.Cleared);
    }

    [Fact]
    public void FailedCreditDoesNotPublishOrOverwriteAnotherRevision()
    {
        var s = Seed(1, 5, Area.Caves);
        var previous = s.Current;
        s.Start(Caves, 0, true);
        s.BeginExit(Caves, 0);
        store.Commit(previous, previous.Progress, true);
        Assert.Throws<InvalidOperationException>(() => s.FinishExit(Caves, 1));
        Assert.Same(previous, s.Current);
        Assert.Equal(1, store.Open(1).Progress.Tier);
        Assert.DoesNotContain(events, e => e.Contains("event=tier_change"));
    }
}
