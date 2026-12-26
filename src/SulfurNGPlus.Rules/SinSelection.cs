using System;
using System.Collections.Generic;

namespace SulfurNGPlus.Rules;

// Stable order for the editor. Persist by name rather than enum ordinal.
public enum Modifier
{
    EnemyDamage, EnemyHealth, MovementSpeed, AttackSpeed, Density,
    EliteChance, ReducedHealing, BossDamage, BossHealth
}

public sealed class SinSelection
{
    public const int MaxTier = 8;
    public const int SinPerTier = 5;
    public const int MaxSin = MaxTier * SinPerTier;

    public static IReadOnlyList<(Modifier Id, int MaxRank, int Cost, int Percent)> Definitions { get; }
        = Array.AsReadOnly(new[]
        {
            (Modifier.EnemyDamage,    5, 1, 20),
            (Modifier.EnemyHealth,    5, 1, 20),
            (Modifier.MovementSpeed,  3, 1, 10),
            (Modifier.AttackSpeed,    3, 2, 10),
            (Modifier.Density,        5, 1, 20),
            (Modifier.EliteChance,    3, 1, 10),
            (Modifier.ReducedHealing, 5, 1, -10),
            (Modifier.BossDamage,     4, 1, 25),
            (Modifier.BossHealth,     4, 1, 25)
        });

    public static int CapFor(int tier) => tier >= 0 && tier <= MaxTier
        ? tier * SinPerTier : throw new ArgumentOutOfRangeException(nameof(tier));

    public int Tier { get; }
    public int Cap => CapFor(Tier);
    public int Sin { get; }
    public IReadOnlyList<int> Ranks { get; }
    public Rewards Rewards { get; }

    public SinSelection(int tier, IReadOnlyList<int> ranks, Func<Modifier, bool>? available = null)
    {
        int cap = CapFor(tier);
        if (ranks == null || ranks.Count != Definitions.Count)
            throw new ArgumentException("Expected one rank per modifier.", nameof(ranks));

        var copy = new int[ranks.Count];
        foreach (var def in Definitions)
        {
            int rank = ranks[(int)def.Id];
            if (rank < 0 || rank > def.MaxRank)
                throw new ArgumentOutOfRangeException(nameof(ranks), $"Invalid rank for {def.Id}.");
            if (rank > 0 && available != null && !available(def.Id))
                throw new ArgumentException($"{def.Id} is unavailable.", nameof(ranks));
            copy[(int)def.Id] = rank;
            Sin += rank * def.Cost;
        }
        if (Sin > cap) throw new ArgumentException($"Sin {Sin} exceeds cap {cap}.", nameof(ranks));
        Tier = tier;
        Ranks = Array.AsReadOnly(copy);
        Rewards = new Rewards(Sin);
    }

    public static SinSelection Empty(int tier) => new(tier, new int[Definitions.Count]);

    public bool CanIncrease(Modifier id)
    {
        var def = Definitions[(int)id];
        return Ranks[(int)id] < def.MaxRank && Sin + def.Cost <= Cap;
    }

    public int EffectPercent(Modifier id) => Ranks[(int)id] * Definitions[(int)id].Percent;
    private double Factor(Modifier id) => 1 + EffectPercent(id) / 100.0;
    public double DamageFactor(bool boss) => Factor(boss ? Modifier.BossDamage : Modifier.EnemyDamage);
    public double HealthFactor(bool boss) => Factor(boss ? Modifier.BossHealth : Modifier.EnemyHealth);
    public double MovementFactor => Factor(Modifier.MovementSpeed);
    public double AttackSpeedFactor => Factor(Modifier.AttackSpeed);
    public double AttackDelayFactor => 1 / AttackSpeedFactor;
    public double DensityFactor => Factor(Modifier.Density);
    public double HealingFactor => Factor(Modifier.ReducedHealing);

    // Match the native single-precision quota calculation.
    public float EliteChance(float original) => Math.Min(1f, original + EffectPercent(Modifier.EliteChance) / 100f);
}
