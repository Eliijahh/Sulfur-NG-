using System;
using System.Collections.Generic;
using System.Linq;
using SulfurNGPlus.Rules;

namespace SulfurNGPlus.Profiles;

// Optional section in the same revision as the checklist. The native tick is
// an additional mismatch check; it is not a unique character identifier.
internal sealed class SavedAttempt
{
    public Guid Generation { get; set; }
    public Guid Id { get; set; }
    public int Tier { get; set; } = -1;
    public Dictionary<string, int>? Ranks { get; set; }
    public string Environment { get; set; } = "";
    public int Stage { get; set; } = -1;
    public int? Tick { get; set; }

    public static SavedAttempt Capture(Expedition run, string environment, int stage, int tick) => new()
    {
        Generation = run.SlotGeneration, Id = run.AttemptId, Tier = run.Selection.Tier,
        Ranks = SinSelection.Definitions.ToDictionary(d => d.Id.ToString(), d => run.Selection.Ranks[(int)d.Id]),
        Environment = environment, Stage = stage, Tick = tick
    };

    public ResumePoint Point(int tick)
    {
        if (Tick != tick || Ranks == null || Ranks.Count != SinSelection.Definitions.Count)
            throw new ArgumentException("Mismatched resume data.");
        var ranks = SinSelection.Definitions.Select(d => Ranks.TryGetValue(d.Id.ToString(), out var value)
            ? value : throw new ArgumentException("Missing rank.")).ToArray();
        return new ResumePoint(Generation, Id, new SinSelection(Tier, ranks), Environment, Stage);
    }
}

// A session owns exactly one bound slot. Persist detached candidates so a
// failed write cannot publish a new checklist, tier or attempt to the panel.
internal sealed class CampaignSession
{
    private readonly ProfileStore store;
    private readonly Action<string> log;
    private readonly Func<Modifier, bool> available;
    public Profile Current { get; private set; }
    public Expedition? Active { get; private set; }
    public string Route { get; private set; } = "";
    public int Stage { get; private set; } = -1;
    private Expedition? pendingExit;

    public CampaignSession(ProfileStore store, Profile current, Func<Modifier, bool> available, Action<string> log)
    {
        this.store = store;
        Current = current;
        this.available = available;
        this.log = log;
    }

    private Progression Copy() => new(Current.Progress.SlotGeneration, Current.Progress.Selection, Current.Progress.Cleared);

    private void Commit(Progression next, SavedAttempt? resume = null)
    {
        int old = Current.Progress.Tier;
        Current = store.Commit(Current, next, false, resume);
        log($"event=commit source=native result=OK revision={Current.Revision} tier={next.Tier} sin={next.Selection.Sin} cap={next.Selection.Cap} clears={next.Cleared.Count}");
        if (old != next.Tier)
            log($"event=tier_change source=native oldTier={old} newTier={next.Tier} newCap={next.Selection.Cap}");
    }

    public void Recognize(float progress, bool reachedEndless)
    {
        if (Active != null || Current.Progress.Tier != 0 || !(progress >= 1f) || !reachedEndless) return;
        var next = Copy();
        next.RecognizeCompletedSave();
        Commit(next);
    }

    public bool Start(string route, int stage, bool fromChurch, int? resumeTick = null)
    {
        if (Active != null || stage < 0 || !Campaign.Resolve(route).HasValue) return false;
        // Never pay for a penalty this hook group cannot apply.
        foreach (var definition in SinSelection.Definitions)
        {
            if (Current.Progress.Selection.Ranks[(int)definition.Id] > 0 && !available(definition.Id))
            {
                log($"event=reject source=native reason=inactive_modifier modifier={definition.Id}");
                return false;
            }
        }
        var p = Current.Progress;
        if (resumeTick.HasValue)
        {
            try
            {
                var point = Current.Resume?.Point(resumeTick.Value) ?? throw new ArgumentException("No snapshot.");
                Active = Progression.Resume(p.SlotGeneration, p.Selection, p.Cleared, point, route, stage).Active;
            }
            catch (ArgumentException)
            {
                log("event=reject source=native reason=resume_mismatch");
                return false;
            }
        }
        else
        {
            if (!fromChurch || stage != 0) return false;
            Active = Copy().Depart(true);
        }
        Route = route;
        Stage = stage;
        log($"event={(resumeTick.HasValue ? "resume" : "departure")} source=native attempt={Active!.AttemptId:N} raw={route} stage={stage} snapshotSin={Active.Selection.Sin}/{Active.Selection.Cap}");
        return true;
    }

    public void Transition(string route, int stage)
    {
        pendingExit = null;
        if (Active == null) return;
        // Preserve the snapshot across suspected campaign connectors. They
        // cannot award credit or originate a new attempt.
        bool connector = route is "Act_02_Bridge" or "Act_03_Canyon";
        if (stage < 0 || (!connector && !Campaign.Resolve(route).HasValue))
        {
            End("not_campaign");
            return;
        }
        Route = route;
        Stage = stage;
        log($"event=transition source=native attempt={Active.AttemptId:N} raw={route} stage={stage}");
    }

    public void Checkpoint(string route, int stage, int tick)
    {
        if (Active == null || stage != Stage || !Campaign.Resolve(route).HasValue ||
            Campaign.Resolve(route) != Campaign.Resolve(Route)) return;
        Commit(Copy(), SavedAttempt.Capture(Active, route, stage, tick));
        log($"event=checkpoint source=native attempt={Active.AttemptId:N} raw={route} stage={stage}");
    }

    public void ForgetCheckpoint()
    {
        if (Current.Resume != null) Commit(Copy());
    }

    public void End(string reason)
    {
        if (Active != null) log($"event=end source=native attempt={Active.AttemptId:N} reason={reason}");
        Active = null;
        pendingExit = null;
        Route = "";
        Stage = -1;
        ForgetCheckpoint();
    }

    // CompleteLevel starts a coroutine for every stage. Only the last stage
    // calls OnCompleteEnvironment, after incrementing the outgoing index.
    public void BeginExit(string outgoing, int stage)
    {
        pendingExit = stage == Stage && Campaign.Resolve(outgoing).HasValue &&
            Campaign.Resolve(outgoing) == Campaign.Resolve(Route) ? Active : null;
        log($"event=stage_exit source=native raw={outgoing} stage={stage} attempt={pendingExit?.AttemptId:N}");
    }

    public ClearResult FinishExit(string outgoing, int incrementedIndex)
    {
        var token = pendingExit;
        pendingExit = null;
        if (incrementedIndex != Stage + 1) return Reject(ClearResult.StaleAttempt, "stage_mismatch");
        return Clear(token, outgoing, false);
    }

    public ClearResult Clear(Expedition? token, string outgoing, bool witch)
    {
        if (token == null || token != Active || token.Selection.Tier != Current.Progress.Tier)
            return Reject(ClearResult.StaleAttempt, "stale_attempt");
        if (Campaign.Resolve(outgoing) != Campaign.Resolve(Route) || !Campaign.Resolve(outgoing).HasValue)
            return Reject(ClearResult.UnmappedArea, "unmapped_area");
        var p = Current.Progress;
        var point = new ResumePoint(token.SlotGeneration, token.AttemptId, token.Selection, Route, Stage);
        var next = Progression.Resume(p.SlotGeneration, p.Selection, p.Cleared, point, Route, Stage);
        var result = next.Clear(next.Active!, outgoing, witch);
        next.End(next.Active!);
        string code = result == ClearResult.BelowCap ? "below_cap" : result.ToString().ToLowerInvariant();
        log($"event=clear source=native attempt={token.AttemptId:N} raw={outgoing} area={Campaign.Resolve(outgoing)} result={code} count={next.Cleared.Count}/{Progression.RequiredAreas.Count}");
        if (result is ClearResult.Unlocked or ClearResult.Advanced or ClearResult.Completed or ClearResult.Credited)
            Commit(next);
        return result;
    }

    private ClearResult Reject(ClearResult result, string reason)
    {
        log($"event=reject source=native reason={reason}");
        return result;
    }
}
