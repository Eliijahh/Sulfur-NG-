using System;

namespace SulfurNGPlus.Rules;

// Numeric order is persisted in weapon bindings: 0=Standard, 1..4=+1..+4.
public enum EnhancementTier { Standard = 0, Plus1 = 1, Plus2 = 2, Plus3 = 3, Plus4 = 4 }

public static class EnhancementLabels
{
    public static string Label(EnhancementTier tier) => tier == EnhancementTier.Standard ? "Standard" : "+" + (int)tier;
    public static string Label(int tier) => tier > 0 ? "+" + tier : "Standard";
    public static string Suffix(EnhancementTier tier) => tier == EnhancementTier.Standard ? "" : " +" + (int)tier;
    public static string WeaponName(string baseName, EnhancementTier tier) =>
        tier == EnhancementTier.Standard ? baseName : baseName + " +" + (int)tier;
    public static string BonusSummary(EnhancementTier tier)
    {
        var r = new EnhancementRules(tier);
        return $"Enhancement {Label(tier)}: +{Math.Round((r.DamageFactor - 1) * 100)}% damage, " +
            $"+{Math.Round((r.DurabilityFactor - 1) * 100)}% durability, starts at rank {r.StartingRank}, " +
            $"max rank {r.MaxRank}" + (r.ExtraSlots > 0 ? $", +{r.ExtraSlots} slot" + (r.ExtraSlots == 1 ? "" : "s") : "");
    }
}

public sealed class EnhancementRules
{
    // Vanilla through rank five; continue the same x2.5 curve for six and seven.
    private static readonly double[] Thresholds = { 0, 50, 125, 312.5, 781.25, 1953.125, 4882.8125, 12207.03125 };
    private static readonly int[] StartingRanks = { 0, 1, 1, 2, 3 };

    public EnhancementTier Tier { get; }
    public string Label => EnhancementLabels.Label(Tier);
    public double DamageFactor => 1 + (int)Tier * 0.05;
    public double DurabilityFactor => 1 + (int)Tier * 0.25;
    public int StartingRank => StartingRanks[(int)Tier];
    public int ExtraSlots => Math.Max(0, (int)Tier - 2);
    public int MaxRank => 5 + ExtraSlots;
    public double StartingXp => XpForRank(StartingRank);

    public EnhancementRules(EnhancementTier tier)
    {
        if ((uint)tier >= StartingRanks.Length) throw new ArgumentOutOfRangeException(nameof(tier));
        Tier = tier;
    }

    public static double XpThreshold(int rank) => rank >= 0 && rank < Thresholds.Length
        ? Thresholds[rank] : throw new ArgumentOutOfRangeException(nameof(rank));

    public double XpForRank(int rank) => rank >= 0 && rank <= MaxRank
        ? Thresholds[rank] : throw new ArgumentOutOfRangeException(nameof(rank));

    public (int Rank, double Progress) AtXp(double xp)
    {
        if (double.IsNaN(xp) || double.IsInfinity(xp) || xp < 0)
            throw new ArgumentOutOfRangeException(nameof(xp));
        for (int rank = 0; rank < MaxRank; rank++)
        {
            double start = Thresholds[rank], end = Thresholds[rank + 1];
            if (xp < end) return (rank, (xp - start) / (end - start));
        }
        return (MaxRank, 1);
    }

    public bool CanSetRank(int rank, int enchantments) =>
        enchantments >= 0 && rank >= enchantments && rank <= MaxRank;
}
