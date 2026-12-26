using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SulfurNGPlus.Profiles;
using Xunit;

namespace SulfurNGPlus.Rules.Tests;

public sealed class ChurchPanelTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), "opencode", Guid.NewGuid().ToString("N"));
    private readonly ProfileStore store;
    private Profile? current;
    private bool armed = true;
    private int released, published;
    private readonly List<Exception> failures = new();

    public ChurchPanelTests()
    {
        store = new ProfileStore(path);
        var initial = store.Open(1);
        current = store.Commit(initial, new Progression(initial.Progress.SlotGeneration,
            SinSelection.Empty(4), new[] { Area.Caves }), false);
    }

    private ChurchPanelModel Open() => new(store, current!, () => current, _ => armed,
        saved => { current = saved; published++; }, failures.Add, () => released++);

    private static void Act(ChurchPanelModel model, BookAction action, Modifier id = default)
    {
        model.Queue(action, id);
        model.Tick();
    }

    public void Dispose() => Directory.Delete(path, true);

    [Fact]
    public void LockedProfilesCannotOpen()
    {
        current = store.Open(2);
        Assert.Throws<InvalidOperationException>(() => Open());
    }

    [Fact]
    public void PreviewMatchesBookAndBackPreservesDraft()
    {
        using var model = Open();
        int[] ranks = { 3,2,1,2,2,1,1,1,1 };
        for (int i=0; i<9; i++)
            for (int n=0; n<ranks[i]; n++) Act(model, BookAction.Add, (Modifier)i);
        var d = model.Draft;
        Assert.Equal(16, d.Sin);
        Assert.Equal(20, d.Cap);
        Assert.Equal(60m, d.Rewards.ItemDropPercent);
        Assert.Equal(80m, d.Rewards.SulfPercent);
        Assert.Equal(40m, d.Rewards.RareLootPercent);
        Assert.Equal(40m, d.Rewards.WeaponXpPercent);
        Assert.Equal(new[] {22.2m,32.2m,29m,13m,3.6m}, d.Rewards.EnhancementPercent);
        Act(model, BookAction.Progression);
        Assert.True(model.Checklist);
        Act(model, BookAction.Reset);
        Act(model, BookAction.Apply);
        Act(model, BookAction.Back);
        Assert.False(model.Checklist);
        Assert.Same(d, model.Draft);
        Assert.Equal(0, store.Open(1).Progress.Selection.Sin);
        Assert.Equal(0, published);
    }

    [Fact]
    public void LimitsAndTwoPointAttackSpeed()
    {
        using var model = Open();
        foreach (var id in new[]{Modifier.EnemyDamage, Modifier.EnemyHealth, Modifier.Density, Modifier.BossDamage})
            for (int i=0;i<6;i++) Act(model,BookAction.Add,id);
        Assert.Equal(19,model.Draft.Sin);
        Assert.False(model.CanAdd(Modifier.AttackSpeed));
        Act(model,BookAction.Add,Modifier.AttackSpeed);
        Act(model,BookAction.Add,Modifier.EliteChance);
        Assert.Equal(20,model.Draft.Sin);
        Assert.All(SinSelection.Definitions, d => Assert.False(model.CanAdd(d.Id)));
    }

    [Fact]
    public void RepeatedActionsCommitOnceAndKeepChecklist()
    {
        using var model = Open();
        Assert.True(model.HooksReady);
        model.Queue(BookAction.Add);
        model.Queue(BookAction.Add);
        model.Tick();
        Assert.Equal(1,model.Draft.Sin);
        Act(model,BookAction.Apply);
        Act(model,BookAction.Apply);
        model.Dispose();
        Assert.Equal(1,released);
        Assert.Equal(1,published);
        var saved = store.Open(1);
        Assert.Equal(model.Original.Revision+1,saved.Revision);
        Assert.Equal(1,saved.Progress.Selection.Sin);
        Assert.False(saved.TestModified);
        Assert.Equal(new[]{Area.Caves},saved.Progress.Cleared);
    }

    [Fact]
    public void ResetAndCancelLeavePriorRanksUntouched()
    {
        using var first = Open();
        Act(first,BookAction.Add);
        Act(first,BookAction.Apply);
        using var second = Open();
        Act(second,BookAction.Reset);
        Assert.Equal(0,second.Draft.Sin);
        Act(second,BookAction.Cancel);
        Assert.Equal(1,store.Open(1).Progress.Selection.Sin);
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("dispose")]
    [InlineData("leave")]
    [InlineData("revision")]
    public void InvalidatedVisitDropsPendingCommit(string reason)
    {
        using var model = Open();
        Act(model,BookAction.Add);
        model.Queue(BookAction.Apply);
        if (reason=="switch") current=store.Open(2);
        if (reason=="dispose") model.Dispose();
        if (reason=="leave") current=null;
        if (reason=="revision") current=store.Commit(current!,current!.Progress,false);
        model.Tick();
        Assert.True(model.Closed);
        Assert.Equal(1,released);
        Assert.Equal(0,published);
        Assert.Equal(0,store.Open(1).Progress.Selection.Sin);
    }

    [Fact]
    public void LostAvailabilityBlocksApplyButAllowsRemoval()
    {
        using var model = Open();
        Act(model,BookAction.Add);
        model.Queue(BookAction.Apply);
        armed=false;
        model.Tick();
        Assert.False(model.CanApply);
        Assert.False(model.CanAdd(Modifier.EnemyHealth));
        Assert.Equal(0,published);
        Act(model,BookAction.Remove);
        Assert.False(model.HooksReady);
        Assert.True(model.CanApply);
        Act(model,BookAction.Apply);
        Assert.False(store.Open(1).TestModified);
    }

    [Fact]
    public void FailedWritePreservesDraftAndAllowsRetry()
    {
        using var model = Open();
        Act(model,BookAction.Add);
        using (File.Open(store.PathFor(1),FileMode.Open,FileAccess.Read,FileShare.Read))
            Act(model,BookAction.Apply);
        Assert.Single(failures);
        Assert.NotEmpty(model.Error);
        Assert.Equal(1,model.Draft.Sin);
        Assert.Same(model.Original,current);
        Assert.False(model.Closed);
        Act(model,BookAction.Apply);
        Assert.Equal(1,published);
    }
}
