using System;

namespace SulfurNGPlus.Rules;

public sealed class WeaponRules
{
    // Vanilla through rank five; continue the same x2.5 curve for six and seven.
    private static readonly double[] Thresholds = { 0, 50, 125, 312.5, 781.25, 1953.125, 4882.8125, 12207.03125 };
    private static readonly int[] StartingRanks = { 0, 1, 1, 2, 3 };
    public Quality Quality { get; }
    public double DamageFactor => 1 + (int)Quality * 0.05;
    public double DurabilityFactor => 1 + (int)Quality * 0.25;
    public int StartingRank => StartingRanks[(int)Quality];
    public int ExtraSlots => Math.Max(0, (int)Quality - 2);
    public int MaxRank => 5 + ExtraSlots;
    public double StartingXp => XpForRank(StartingRank);

    public WeaponRules(Quality quality)
    {
        if ((uint)quality >= StartingRanks.Length) throw new ArgumentOutOfRangeException(nameof(quality));
        Quality = quality;
    }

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
