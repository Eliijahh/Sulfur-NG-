using System;
using System.Collections.Generic;
using System.Linq;

namespace SulfurNGPlus.Rules;

public enum Area { Caves, Town, Sewers, HedgeMaze, Dungeon, Castle, Forest, Fortress, Desert, Witch }
public enum ClearResult
{
    StaleAttempt, NotCampaign, UnmappedArea, Locked, BelowCap, Duplicate,
    Unlocked, Credited, Advanced, Completed
}

// Provisional until the route probe has seen each native exit.
public static class Campaign
{
    public static string EnvironmentId(Area area) => area switch
    {
        Area.Caves => "Act_01_Caves",
        Area.Town => "Act_01_Shanty",
        Area.Sewers => "Act_01_Sewers",
        Area.HedgeMaze => "Act_01_Hedgemaze",
        Area.Dungeon => "Act_01_Dungeon",
        Area.Castle => "Act_01_Castle",
        Area.Forest => "Act_02_Forest",
        Area.Fortress => "Act_02_Fortress",
        Area.Desert => "Act_03_Desert",
        Area.Witch => "Act_03_EndChurch",
        _ => throw new ArgumentOutOfRangeException(nameof(area))
    };

    public static Area? Resolve(string environment)
    {
        if (environment == "Act_01_HedgemazeFromChurch") return Area.HedgeMaze;
        foreach (var area in Progression.RequiredAreas)
            if (EnvironmentId(area) == environment) return area;
        return null;
    }
}

public sealed class Expedition
{
    internal Expedition(Guid slotGeneration, SinSelection selection, bool campaign, Guid attemptId)
    {
        SlotGeneration = slotGeneration;
        Selection = selection;
        IsCampaign = campaign;
        AttemptId = attemptId;
    }

    public Guid SlotGeneration { get; }
    public Guid AttemptId { get; }
    public SinSelection Selection { get; }
    public bool IsCampaign { get; }
}

// The save adapter supplies this only from the matching native save generation.
public sealed class ResumePoint
{
    public Guid SlotGeneration { get; }
    public Guid AttemptId { get; }
    public SinSelection Snapshot { get; }
    public string Environment { get; }
    public int Stage { get; }

    public ResumePoint(Guid slotGeneration, Guid attemptId, SinSelection snapshot, string environment, int stage)
    {
        SlotGeneration = slotGeneration;
        AttemptId = attemptId;
        Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        Environment = environment;
        Stage = stage;
    }
}

// One in-memory session per slot generation. Native events and persistence
// belong to the adapters; the same rules can run headlessly or in the game.
public sealed class Progression
{
    private readonly HashSet<Area> cleared;
    public static IReadOnlyList<Area> RequiredAreas { get; } =
        Array.AsReadOnly((Area[])Enum.GetValues(typeof(Area)));

    public Guid SlotGeneration { get; }
    public SinSelection Selection { get; private set; }
    public int Tier => Selection.Tier;
    public Expedition? Active { get; private set; }
    public IReadOnlyList<Area> Cleared => RequiredAreas.Where(cleared.Contains).ToArray();

    public Progression(Guid slotGeneration, SinSelection selection, IEnumerable<Area>? credited = null)
    {
        if (slotGeneration == Guid.Empty) throw new ArgumentException("Missing slot generation.", nameof(slotGeneration));
        SlotGeneration = slotGeneration;
        Selection = selection ?? throw new ArgumentNullException(nameof(selection));
        cleared = new HashSet<Area>(credited ?? Array.Empty<Area>());
        if (!cleared.IsSubsetOf(RequiredAreas) || (Tier == 0 && cleared.Count != 0) ||
            (Tier < SinSelection.MaxTier && cleared.Count == RequiredAreas.Count))
            throw new ArgumentException("Invalid area checklist for this tier.", nameof(credited));
    }

    // Use only when binding an existing save with verified completion evidence.
    public bool RecognizeCompletedSave()
    {
        if (Active != null || Tier != 0) return false;
        Selection = SinSelection.Empty(1);
        return true;
    }

    public bool TryApply(SinSelection draft)
    {
        if (Active != null || Tier == 0 || draft.Tier != Tier) return false;
        Selection = draft;
        return true;
    }

    public Expedition Depart(bool campaign)
    {
        if (Active != null) throw new InvalidOperationException("Expedition already active.");
        Active = new Expedition(SlotGeneration, campaign ? Selection : SinSelection.Empty(0), campaign, Guid.NewGuid());
        return Active;
    }

    // Reconstruct a session exactly once on load, without issuing a new attempt.
    // A failed resume must never fall through to a fresh, creditable departure.
    public static Progression Resume(Guid generation, SinSelection selected, IEnumerable<Area> credited,
        ResumePoint point, string nativeEnvironment, int nativeStage)
    {
        var profile = new Progression(generation, selected, credited);
        bool advancedDuringRun = selected.Tier == point.Snapshot.Tier + 1 &&
                                 profile.cleared.Count == 0 &&
                                 point.Snapshot.Sin == point.Snapshot.Cap;
        if (generation != point.SlotGeneration || point.AttemptId == Guid.Empty ||
            nativeStage < 0 || nativeStage != point.Stage || nativeEnvironment != point.Environment ||
            !Campaign.Resolve(nativeEnvironment).HasValue ||
            (point.Snapshot.Tier != selected.Tier && !advancedDuringRun) ||
            !point.Snapshot.Ranks.SequenceEqual(selected.Ranks))
            throw new ArgumentException("Resume point does not match the active campaign.", nameof(point));

        profile.Active = new Expedition(generation, point.Snapshot, true, point.AttemptId);
        return profile;
    }

    // Death, extraction, abandonment and normal return all invalidate the token.
    public bool End(Expedition attempt)
    {
        if (Active == null || Active != attempt) return false;
        Active = null;
        return true;
    }

    // Call only on confirmed exits. The final area requires Witch death evidence.
    public ClearResult Clear(Expedition attempt, string environment, bool witchDefeated = false)
    {
        if (Active == null || Active != attempt || attempt.SlotGeneration != SlotGeneration)
            return ClearResult.StaleAttempt;
        if (!attempt.IsCampaign) return ClearResult.NotCampaign;
        if (attempt.Selection.Tier != Tier) return ClearResult.StaleAttempt;
        var area = Campaign.Resolve(environment);
        if (!area.HasValue || (area == Area.Witch) != witchDefeated) return ClearResult.UnmappedArea;
        if (Tier == 0)
        {
            if (area != Area.Witch) return ClearResult.Locked;
            Selection = SinSelection.Empty(1);
            return ClearResult.Unlocked;
        }
        if (attempt.Selection.Sin != attempt.Selection.Cap) return ClearResult.BelowCap;
        if (!cleared.Add(area.Value)) return ClearResult.Duplicate;
        if (cleared.Count != RequiredAreas.Count) return ClearResult.Credited;
        if (Tier == SinSelection.MaxTier) return ClearResult.Completed;

        // Existing expedition keeps its original snapshot until the player returns.
        Selection = new SinSelection(Tier + 1, Selection.Ranks);
        cleared.Clear();
        return ClearResult.Advanced;
    }
}
