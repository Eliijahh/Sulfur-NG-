using System;
using System.Collections.Generic;
using System.Linq;
using SulfurNGPlus.Rules;

namespace SulfurNGPlus.Profiles;

internal enum Edit { Tier, Ranks, ResetAreas, AllExcept, FirstClear, ClearArea, ClearAll }

// A visit is single-use: losing the Church context invalidates all outstanding commands.
internal sealed class DeveloperSession
{
    private readonly ProfileStore store;
    private readonly Action<string> log;
    private bool closed;
    public Profile Current { get; private set; }
    public bool Armed { get; private set; }
    public bool Closed => closed;
    public string LastDecision { get; private set; } = "Ready";
    public string LastSave { get; private set; } = "Loaded";

    public DeveloperSession(ProfileStore store, Profile current, Action<string> log)
    {
        this.store = store;
        Current = current;
        this.log = log;
    }

    public void Arm(int slot, Guid generation)
    {
        if (closed || slot != Current.Slot || generation != Current.Progress.SlotGeneration)
            throw new InvalidOperationException("Wrong slot or inactive visit.");
        Armed = true;
        log("event=arm source=fixture");
    }

    public void Disarm() => Armed = false;

    public void Refresh(Profile profile)
    {
        if (profile.Slot != Current.Slot || profile.Progress.SlotGeneration != Current.Progress.SlotGeneration)
            throw new InvalidOperationException("Different slot.");
        Current = profile;
    }

    public void Close()
    {
        closed = true;
        Armed = false;
    }

    public static int[] Allocate(int tier)
    {
        int remaining = SinSelection.CapFor(tier);
        var ranks = new int[SinSelection.Definitions.Count];
        foreach (var d in SinSelection.Definitions)
        {
            int value = Math.Min(d.MaxRank, remaining / d.Cost);
            ranks[(int)d.Id] = value;
            remaining -= value * d.Cost;
        }
        if (remaining != 0) throw new InvalidOperationException("Could not fill Sin cap.");
        return ranks;
    }

    public void Execute(Profile expected, Edit action, int tier = 0, int[]? ranks = null, Area area = Area.Caves)
    {
        if (!Armed || closed) { Reject("not_armed"); return; }
        if (Current != expected || Current.Progress.Active != null) { Reject("stale_attempt"); return; }
        var original = expected.Progress;
        var generation = original.SlotGeneration;
        var copy = new Progression(generation, original.Selection, original.Cleared);
        var source = "fixture";
        LastDecision = action.ToString();
        LastSave = "Unchanged";
        switch (action)
        {
            case Edit.Tier:
                copy = new Progression(generation, SinSelection.Empty(tier));
                break;
            case Edit.Ranks:
                if (!copy.TryApply(new SinSelection(copy.Tier, ranks ?? Array.Empty<int>())))
                { Reject("locked"); return; }
                break;
            case Edit.ResetAreas:
                copy = new Progression(generation, original.Selection);
                break;
            case Edit.AllExcept:
                if (copy.Tier == 0 || !Progression.RequiredAreas.Contains(area)) { Reject("invalid_fixture"); return; }
                copy = new Progression(generation, original.Selection, Progression.RequiredAreas.Where(a => a != area));
                break;
            case Edit.FirstClear:
            case Edit.ClearArea:
            case Edit.ClearAll:
                source = "simulation";
                if ((action == Edit.FirstClear) != (copy.Tier == 0)) { Reject("wrong_tier"); return; }
                IReadOnlyList<Area> targets = action == Edit.ClearAll ? Progression.RequiredAreas :
                    new[] { action == Edit.FirstClear ? Area.Witch : area };
                var run = copy.Depart(true);
                bool changed = false;
                foreach (var target in targets)
                {
                    var result = copy.Clear(run, Campaign.EnvironmentId(target), target == Area.Witch);
                    LastDecision = $"{target}: {result}";
                    var code = result == ClearResult.BelowCap ? "below_cap" : result.ToString().ToLowerInvariant();
                    log($"event=clear source=simulation attempt={run.AttemptId:N} area={target} result={code} " +
                        $"count={copy.Cleared.Count}/{Progression.RequiredAreas.Count}");
                    if (result is ClearResult.Advanced or ClearResult.Completed or ClearResult.Unlocked or ClearResult.Credited)
                        changed = true;
                    if (copy.Tier != original.Tier || result == ClearResult.BelowCap) break;
                }
                copy.End(run);
                if (!changed) return;
                break;
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }
        if (original.Tier != copy.Tier)
            log($"event=tier_change source={source} oldTier={original.Tier} newTier={copy.Tier} newCap={copy.Selection.Cap}");
        LastSave = "FAILED";
        Current = store.Commit(expected, copy, true);
        LastSave = "OK";
        log($"event=commit source={source} action={action} result=OK revision={Current.Revision} " +
            $"tier={copy.Tier} sin={copy.Selection.Sin} cap={copy.Selection.Cap} clears={copy.Cleared.Count}");
    }

    private void Reject(string reason)
    {
        LastDecision = reason;
        LastSave = "Unchanged";
        log($"event=reject source=developer reason={reason}");
    }
}

internal sealed class EnhancementSample
{
    private readonly Random random;
    private readonly Func<int, int> next;
    public int Seed { get; }
    public int Total { get; }
    public int Done { get; private set; }
    public Rewards Rewards { get; }
    public int[] Counts { get; } = new int[5];

    public EnhancementSample(int sin, int seed, int total)
    {
        if (total < 1 || total > 1000000) throw new ArgumentOutOfRangeException(nameof(total));
        Seed = seed;
        Total = total;
        Rewards = new Rewards(sin);
        random = new Random(seed);
        next = random.Next;
    }

    public void Step()
    {
        int end = Math.Min(Total, Done + 1000);
        for (; Done < end; Done++) Counts[(int)Rewards.RollEnhancement(next)]++;
    }
}
