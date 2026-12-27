using System;
using System.Collections.Generic;

namespace SulfurNGPlus.Rules;

public sealed class Rewards
{
    // Columns follow EnhancementTier order. Each step is five Sin.
    private static readonly int[,] Milestones =
    {
        { 100,  0,  0,  0,  0 },
        {  50, 35, 15,  0,  0 },
        {  35, 36, 22,  7,  0 },
        {  24, 33, 28, 12,  3 },
        {  15, 29, 33, 17,  6 },
        {  10, 24, 36, 21,  9 },
        {   7, 19, 37, 24, 13 },
        {   5, 14, 37, 28, 16 },
        {   3, 10, 37, 30, 20 }
    };

    public int Sin { get; }
    public decimal ItemDropPercent => 3.75m * Sin;
    public decimal SulfPercent => 5m * Sin;
    public decimal RareLootPercent => 2.5m * Sin;
    public decimal WeaponXpPercent => 2.5m * Sin;
    public double ItemDropFactor => 1 + 0.0375 * Sin;
    public double SulfFactor => 1 + 0.05 * Sin;
    public double RareLootFactor => 1 + 0.025 * Sin;
    public double WeaponXpFactor => 1 + 0.025 * Sin;
    public int ExtraWeaponWeight => (Sin + 1) / 2;
    public int ExtraScrollWeight => (Sin + 2) / 4;
    public double AdvancedScrollChance => Sin / 160.0;
    public double RareWeaponFactor => 1 + Sin / 80.0;
    public float DropCooldownFactor => 1f - Sin / 120f;
    public float DepartureCooldownFactor => 1f - Sin / 80f;
    public IReadOnlyList<decimal> EnhancementPercent { get; }

    public Rewards(int sin)
    {
        if (sin < 0 || sin > SinSelection.MaxSin) throw new ArgumentOutOfRangeException(nameof(sin));
        Sin = sin;
        int lower = sin / SinSelection.SinPerTier;
        int upper = Math.Min(lower + 1, SinSelection.MaxTier);
        decimal t = (sin % SinSelection.SinPerTier) / (decimal)SinSelection.SinPerTier;
        var chances = new decimal[Milestones.GetLength(1)];
        for (int i = 0; i < chances.Length; i++)
            chances[i] = (1 - t) * Milestones[lower, i] + t * Milestones[upper, i];
        EnhancementPercent = Array.AsReadOnly(chances);
    }

    // Interpolation has 0.2 percentage point resolution. Integer tickets avoid
    // floating-point boundary errors and let tests exhaust the full distribution.
    public const int Tickets = 1000;
    public EnhancementTier RollEnhancement(Func<int, int> nextExclusive)
    {
        if (Sin == 0) return EnhancementTier.Standard;
        int ticket = nextExclusive(Tickets);
        if (ticket < 0 || ticket >= Tickets) throw new ArgumentOutOfRangeException(nameof(nextExclusive));
        for (int i = 0; i < EnhancementPercent.Count; i++)
        {
            ticket -= (int)(EnhancementPercent[i] * Tickets / 100);
            if (ticket < 0) return (EnhancementTier)i;
        }
        throw new InvalidOperationException("Incomplete EnhancementTier distribution.");
    }
}
