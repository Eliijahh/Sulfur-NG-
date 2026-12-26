using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace SulfurNGPlus.Rules.Tests;

public class ProgressionTests
{
    private static readonly string[] Exits =
    {
        "Act_01_Caves", "Act_01_Shanty", "Act_01_Sewers", "Act_01_Hedgemaze",
        "Act_01_Dungeon", "Act_01_Castle", "Act_02_Forest", "Act_02_Fortress",
        "Act_03_Desert", "Act_03_EndChurch"
    };

    private static SinSelection Full(int tier) => new(tier, BalanceTests.Allocate(5 * tier));
    private static ClearResult Finish(Progression profile, Expedition run, string exit) =>
        profile.Clear(run, exit, witchDefeated: exit == "Act_03_EndChurch");

    [Fact]
    public void FirstWitchUnlockIsNotANewGamePlusClear()
    {
        var profile = new Progression(Guid.NewGuid(), SinSelection.Empty(0));
        Assert.False(profile.TryApply(Full(1)));
        var run = profile.Depart(true);
        Assert.Equal(ClearResult.Locked, Finish(profile, run, Exits[0]));
        Assert.Equal(ClearResult.UnmappedArea, profile.Clear(run, Exits[9]));
        Assert.Equal(ClearResult.Unlocked, Finish(profile, run, Exits[9]));
        Assert.Equal(ClearResult.StaleAttempt, Finish(profile, run, Exits[9]));
        Assert.Equal(1, profile.Tier);
        Assert.Equal(5, profile.Selection.Cap);
        Assert.Equal(0, profile.Selection.Sin);
        Assert.Empty(profile.Cleared);
        Assert.True(profile.End(run));
        Assert.False(profile.RecognizeCompletedSave());
    }

    [Fact]
    public void ExistingSaveUnlockIsIdempotent()
    {
        var profile = new Progression(Guid.NewGuid(), SinSelection.Empty(0));
        Assert.True(profile.RecognizeCompletedSave());
        Assert.True(profile.TryApply(Full(1)));
        Assert.False(profile.RecognizeCompletedSave());
        Assert.Equal(1, profile.Tier);
        Assert.Equal(5, profile.Selection.Sin);
    }

    public static IEnumerable<object[]> LastAreas =>
        from tier in Enumerable.Range(1, 8)
        from last in Exits
        select new object[] { tier, last };

    [Theory]
    [MemberData(nameof(LastAreas))]
    public void EveryAreaCanBeLastAtEveryTier(int tier, string last)
    {
        var profile = new Progression(Guid.NewGuid(), Full(tier));
        var initial = profile.Selection;
        var run = profile.Depart(true);
        foreach (var exit in Exits.Where(x => x != last).Reverse())
        {
            Assert.Equal(ClearResult.Credited, Finish(profile, run, exit));
            Assert.Equal(ClearResult.Duplicate, Finish(profile, run, exit));
            Assert.Equal(tier, profile.Tier);
        }
        Assert.Equal(9, profile.Cleared.Count);
        Assert.True(profile.End(run));

        // Same final clear, but one Sin short: all nine previous credits survive.
        Assert.True(profile.TryApply(new SinSelection(tier, BalanceTests.Allocate(5 * tier - 1))));
        var low = profile.Depart(true);
        Assert.Equal(ClearResult.BelowCap, Finish(profile, low, last));
        Assert.Equal(9, profile.Cleared.Count);
        Assert.True(profile.End(low));

        Assert.True(profile.TryApply(initial));
        var final = profile.Depart(true);
        Assert.Equal(tier == 8 ? ClearResult.Completed : ClearResult.Advanced, Finish(profile, final, last));
        Assert.Equal(tier == 8 ? ClearResult.Duplicate : ClearResult.StaleAttempt, Finish(profile, final, last));
        Assert.Equal(Math.Min(8, tier + 1), profile.Tier);
        Assert.Equal(tier == 8 ? 10 : 0, profile.Cleared.Count);
        Assert.Equal(initial.Ranks.ToArray(), profile.Selection.Ranks.ToArray());
        Assert.Same(initial, final.Selection);
        Assert.Equal(5 * tier, profile.Selection.Sin);
    }

    [Fact]
    public void OneProfileCanPlayAllEightTiersWithoutSkipping()
    {
        var profile = new Progression(Guid.NewGuid(), SinSelection.Empty(0));
        profile.RecognizeCompletedSave();
        for (int tier = 1; tier <= 8; tier++)
        {
            Assert.Equal(tier, profile.Tier);
            Assert.False(profile.TryApply(Full(tier == 8 ? 7 : tier + 1)));
            Assert.True(profile.TryApply(Full(tier)));
            foreach (var exit in Exits)
            {
                var run = profile.Depart(true);
                Finish(profile, run, exit);
                profile.End(run);
            }
        }
        Assert.Equal(8, profile.Tier);
        Assert.Equal(10, profile.Cleared.Count);
    }

    [Fact]
    public void DeathExtractionAndSwitchingSlotsRejectLateCallbacks()
    {
        var a = new Progression(Guid.NewGuid(), Full(1));
        var b = new Progression(Guid.NewGuid(), Full(1));
        var first = a.Depart(true);
        Assert.False(a.TryApply(SinSelection.Empty(1)));
        Assert.Throws<InvalidOperationException>(() => a.Depart(true));
        Assert.Equal(ClearResult.Credited, Finish(a, first, Exits[0]));
        Assert.True(a.End(first));
        Assert.Equal(ClearResult.StaleAttempt, Finish(a, first, Exits[1]));
        var second = a.Depart(true);
        var other = b.Depart(true);
        Assert.False(a.End(first));
        Assert.False(a.End(other));
        Assert.Equal(ClearResult.StaleAttempt, Finish(a, first, Exits[1]));
        Assert.Equal(ClearResult.StaleAttempt, Finish(b, second, Exits[1]));
        Assert.True(a.End(second));
        Assert.Equal(new[] { Area.Caves }, a.Cleared);
        Assert.Empty(b.Cleared);
        Assert.True(a.TryApply(new SinSelection(1, new[] { 0, 5, 0, 0, 0, 0, 0, 0, 0 })));
        Assert.Equal(ClearResult.Credited, Finish(a, a.Depart(true), Exits[1]));
        Assert.Equal(2, a.Cleared.Count);
    }

    [Fact]
    public void IgnoreNonCampaignAndDeduplicateAliases()
    {
        var profile = new Progression(Guid.NewGuid(), Full(3));
        var endless = profile.Depart(false);
        Assert.Equal(0, endless.Selection.Sin);
        Assert.Equal(ClearResult.NotCampaign, Finish(profile, endless, Exits[9]));
        profile.End(endless);
        var run = profile.Depart(true);
        Assert.Equal(15, run.Selection.Sin);
        foreach (string env in new[] { "ChurchHub", "EndlessMode", "Onboarding", "Act_02_Bridge", "unknown" })
            Assert.Equal(ClearResult.UnmappedArea, Finish(profile, run, env));
        Assert.Equal(ClearResult.Credited, Finish(profile, run, "Act_01_HedgemazeFromChurch"));
        Assert.Equal(ClearResult.Duplicate, Finish(profile, run, "Act_01_Hedgemaze"));
        Assert.Equal(new[] { Area.HedgeMaze }, profile.Cleared);
    }

    [Fact]
    public void ResumePreservesIdentityAndBlocksStaleCallbacks()
    {
        var original = new Progression(Guid.NewGuid(), Full(3));
        var old = original.Depart(true);
        Finish(original, old, Exits[0]);
        var point = new ResumePoint(old.SlotGeneration, old.AttemptId, old.Selection, Exits[1], 2);
        var restored = Progression.Resume(old.SlotGeneration, Full(3), original.Cleared, point, Exits[1], 2);
        var active = Assert.IsType<Expedition>(restored.Active);
        Assert.Equal(old.AttemptId, active.AttemptId);
        Assert.Equal(ClearResult.StaleAttempt, Finish(restored, old, Exits[1]));
        Assert.Equal(ClearResult.Duplicate, Finish(restored, active, Exits[0]));
        Assert.Equal(ClearResult.Credited, Finish(restored, active, Exits[1]));
    }

    [Fact]
    public void ResumeAfterPromotionCannotEarnAnotherTierInSameRun()
    {
        var slot = Guid.NewGuid();
        var point = new ResumePoint(slot, Guid.NewGuid(), Full(3), Exits[1], 0);
        var selected = new SinSelection(4, point.Snapshot.Ranks);
        var restored = Progression.Resume(slot, selected, Array.Empty<Area>(), point, Exits[1], 0);
        var active = Assert.IsType<Expedition>(restored.Active);
        Assert.Equal(3, active.Selection.Tier);
        Assert.Equal(4, restored.Tier);
        Assert.Equal(ClearResult.StaleAttempt, Finish(restored, active, Exits[1]));
    }

    [Fact]
    public void ResumeRejectsWrongSlotStageRouteOrSettings()
    {
        var slot = Guid.NewGuid();
        var point = new ResumePoint(slot, Guid.NewGuid(), Full(1), Exits[1], 2);
        var areas = new[] { Area.Caves };
        Assert.Throws<ArgumentException>(() => Progression.Resume(Guid.NewGuid(), Full(1), areas, point, Exits[1], 2));
        Assert.Throws<ArgumentException>(() => Progression.Resume(slot, Full(1), areas, point, Exits[1], 3));
        Assert.Throws<ArgumentException>(() => Progression.Resume(slot, Full(1), areas, point, Exits[2], 2));
        var sameSin = new SinSelection(1, new[] { 0, 5, 0, 0, 0, 0, 0, 0, 0 });
        Assert.Throws<ArgumentException>(() => Progression.Resume(slot, sameSin, areas, point, Exits[1], 2));
        var endless = new ResumePoint(slot, Guid.NewGuid(), Full(1), "EndlessMode", 2);
        Assert.Throws<ArgumentException>(() => Progression.Resume(slot, Full(1), areas, endless, "EndlessMode", 2));
    }

    [Fact]
    public void RestoredChecklistsAreValidatedAndCopied()
    {
        var generation = Guid.NewGuid();
        var credits = new[] { Area.Caves, Area.Caves };
        var profile = new Progression(generation, Full(2), credits);
        credits[0] = Area.Witch;
        Assert.Equal(new[] { Area.Caves }, profile.Cleared);
        Assert.Throws<ArgumentException>(() => new Progression(generation, Full(0), credits));
        Assert.Throws<ArgumentException>(() => new Progression(generation, Full(2), new[] { (Area)100 }));
        Assert.Throws<ArgumentException>(() => new Progression(generation, Full(2), Progression.RequiredAreas));
        var final = new Progression(generation, Full(8), Progression.RequiredAreas);
        Assert.Equal(10, final.Cleared.Count);
    }
}
