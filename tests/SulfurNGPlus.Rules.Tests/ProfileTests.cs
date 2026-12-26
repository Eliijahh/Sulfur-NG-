using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SulfurNGPlus.Profiles;
using Xunit;

namespace SulfurNGPlus.Rules.Tests;

public sealed class ProfileTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "opencode", "ngplus-" + Guid.NewGuid().ToString("N"));
    private readonly ProfileStore store;
    private readonly List<string> log = new();

    public ProfileTests() => store = new ProfileStore(directory);
    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }

    private DeveloperSession Visit(int slot = 1)
    {
        var profile = store.Open(slot);
        var session = new DeveloperSession(store, profile, log.Add);
        session.Arm(slot, profile.Progress.SlotGeneration);
        return session;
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
    public void PersistEveryTransitionAndRetainPreviousGeneration(int tier)
    {
        var visit = Visit();
        visit.Execute(visit.Current, Edit.Tier, tier);
        visit.Execute(visit.Current, Edit.Ranks, ranks: DeveloperSession.Allocate(tier));
        Assert.Equal(5 * tier, visit.Current.Progress.Selection.Sin);
        visit.Execute(visit.Current, Edit.AllExcept, area: Area.Town);
        var before = File.ReadAllBytes(store.PathFor(1));
        Assert.Equal(9, store.Open(1).Progress.Cleared.Count);
        visit.Execute(visit.Current, Edit.ClearArea, area: Area.Town);
        var saved = new ProfileStore(directory).Open(1);
        Assert.True(saved.TestModified);
        Assert.Equal(Math.Min(tier + 1, 8), saved.Progress.Tier);
        Assert.Equal(5 * tier, saved.Progress.Selection.Sin);
        Assert.Equal(tier == 8 ? 10 : 0, saved.Progress.Cleared.Count);
        Assert.Equal(before, File.ReadAllBytes(store.PathFor(1) + ".bak"));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        Assert.Contains(log, s => s.Contains("source=simulation") && s.Contains("area=Town"));
    }

    [Fact]
    public void StaleUnarmedAndClosedVisitsCannotCommit()
    {
        var p = store.Open(1);
        var visit = new DeveloperSession(store, p, log.Add);
        visit.Execute(p, Edit.Tier, 4);
        Assert.Equal("not_armed", visit.LastDecision);
        Assert.Throws<InvalidOperationException>(() => visit.Arm(2, p.Progress.SlotGeneration));
        Assert.Throws<InvalidOperationException>(() => visit.Arm(1, Guid.NewGuid()));
        visit.Arm(1, p.Progress.SlotGeneration);
        visit.Execute(p, Edit.FirstClear);
        visit.Execute(p, Edit.Tier, 6);
        Assert.Equal("stale_attempt", visit.LastDecision);
        visit.Close();
        visit.Execute(visit.Current, Edit.Tier, 8);
        Assert.Throws<InvalidOperationException>(() => visit.Arm(1, p.Progress.SlotGeneration));
        Assert.Equal(1, store.Open(1).Progress.Tier);
        Assert.Equal(2, store.Open(1).Revision);
    }

    [Fact]
    public void StaleDiskRevisionAndForeignSlotCannotOverwrite()
    {
        var a = Visit();
        var stale = Visit();
        var b = Visit(2);
        a.Execute(a.Current, Edit.Tier, 5);
        Assert.Throws<InvalidOperationException>(() => stale.Execute(stale.Current, Edit.Tier, 2));
        Assert.Equal(0, stale.Current.Progress.Tier);
        Assert.Equal("FAILED", stale.LastSave);
        Assert.Throws<InvalidOperationException>(() => store.Commit(a.Current, b.Current.Progress, true));
        Assert.Equal(5, store.Open(1).Progress.Tier);
        Assert.Equal(0, store.Open(2).Progress.Tier);
    }

    [Fact]
    public void ArchiveReusedSlotRejectsOldVisitEvenAtSameRevision()
    {
        var old = Visit();
        var other = Visit(5);
        other.Execute(other.Current, Edit.Tier, 7);
        store.Archive(1);
        var fresh = store.Open(1);
        Assert.NotEqual(old.Current.Progress.SlotGeneration, fresh.Progress.SlotGeneration);
        Assert.Equal(old.Current.Revision, fresh.Revision);
        Assert.Throws<InvalidOperationException>(() => old.Execute(old.Current, Edit.Tier, 2));
        Assert.Equal(0, store.Open(1).Progress.Tier);
        Assert.Equal(7, store.Open(5).Progress.Tier);
        Assert.Single(Directory.GetFiles(Path.Combine(directory, "archive"), "*.json", SearchOption.AllDirectories));
    }

    [Fact]
    public void CompleteAllStopsAtFirstPromotionAndDoesNotCheatCap()
    {
        var v = Visit();
        v.Execute(v.Current, Edit.FirstClear);
        v.Execute(v.Current, Edit.FirstClear);
        v.Execute(v.Current, Edit.ClearAll);
        Assert.Equal("Unchanged", v.LastSave);
        Assert.Contains(log, line => line.Contains("below_cap"));
        v.Execute(v.Current, Edit.Ranks, ranks: DeveloperSession.Allocate(1));
        v.Execute(v.Current, Edit.ClearArea, area: Area.Caves);
        var first = v.Current;
        v.Execute(v.Current, Edit.ClearArea, area: Area.Caves);
        Assert.Same(first, v.Current);
        v.Execute(v.Current, Edit.ClearAll);
        Assert.Equal(2, v.Current.Progress.Tier);
        Assert.Empty(v.Current.Progress.Cleared);
        Assert.Equal(5, v.Current.Progress.Selection.Sin);
        v.Execute(v.Current, Edit.Tier, 0);
        Assert.Equal(0, store.Open(1).Progress.Selection.Sin);
    }

    [Fact]
    public void OverCapAndCorruptionPreserveLastGoodCopy()
    {
        var v = Visit();
        v.Execute(v.Current, Edit.FirstClear);
        var path = store.PathFor(1);
        var original = File.ReadAllText(path);
        Assert.Throws<ArgumentException>(() => v.Execute(v.Current, Edit.Ranks, ranks: DeveloperSession.Allocate(2)));
        Assert.Equal(original, File.ReadAllText(path));
        var backup = File.ReadAllText(path + ".bak");
        File.WriteAllText(path, "{");
        Assert.ThrowsAny<JsonException>(() => store.Open(1));
        Assert.ThrowsAny<JsonException>(() => v.Execute(v.Current, Edit.Tier, 2));
        Assert.Equal(1, v.Current.Progress.Tier);
        Assert.Equal(backup, File.ReadAllText(path + ".bak"));
        File.Delete(path);
        Assert.Throws<InvalidDataException>(() => store.Open(1));
    }

    [Fact]
    public void BadSchemaSlotAndRanksAreRejected()
    {
        store.Open(1);
        var path = store.PathFor(1);
        var doc = JObject.Parse(File.ReadAllText(path));
        doc["Schema"] = 99;
        File.WriteAllText(path, doc.ToString());
        Assert.Throws<InvalidDataException>(() => store.Open(1));
        doc["Schema"] = 1;
        doc["Slot"] = 2;
        File.WriteAllText(path, doc.ToString());
        Assert.Throws<InvalidDataException>(() => store.Open(1));
        doc["Slot"] = 1;
        doc["Ranks"]!["BossHealth"] = 1;
        File.WriteAllText(path, doc.ToString());
        Assert.Throws<ArgumentException>(() => store.Open(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Open(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Open(6));
    }

    [Fact]
    public void InterruptedReplacementKeepsDiskAndSessionUnchanged()
    {
        var v = Visit();
        v.Execute(v.Current, Edit.FirstClear);
        var path = store.PathFor(1);
        var primary = File.ReadAllBytes(path);
        var previous = File.ReadAllBytes(path + ".bak");
        var expected = v.Current;
        // Windows sharing mode permits validation reads but prevents replacement.
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => v.Execute(expected, Edit.Tier, 8));
        Assert.Equal("FAILED", v.LastSave);
        Assert.Same(expected, v.Current);
        Assert.Equal(primary, File.ReadAllBytes(path));
        Assert.Equal(previous, File.ReadAllBytes(path + ".bak"));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public void SceneChangeDisarmsWithoutChangingTheProfile()
    {
        var v = Visit();
        var expected = v.Current;
        v.Disarm();
        v.Execute(expected, Edit.FirstClear);
        Assert.Same(expected, v.Current);
        Assert.Equal("not_armed", v.LastDecision);
        v.Arm(1, expected.Progress.SlotGeneration);
        v.Execute(expected, Edit.FirstClear);
        Assert.Equal(1, store.Open(1).Progress.Tier);
    }

    [Fact]
    public void SamplingIsBatchedRepeatableAndIsolated()
    {
        var v = Visit();
        var initial = v.Current;
        var a = new EnhancementSample(16, 42, 10001);
        var b = new EnhancementSample(16, 42, 10001);
        a.Step();
        Assert.Equal(1000, a.Done);
        while (a.Done < a.Total) a.Step();
        while (b.Done < b.Total) b.Step();
        Assert.Equal(10001, a.Counts.Sum());
        Assert.Equal(a.Counts, b.Counts);
        Assert.Same(initial, v.Current);
        Assert.Equal(initial.Revision, store.Open(1).Revision);
    }
}
