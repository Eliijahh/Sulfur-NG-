using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace SulfurNGPlus.Rules.Tests;

public class BalanceTests
{
    private static readonly int[] Maxima = { 5, 5, 3, 3, 5, 3, 5, 4, 4 };

    // Independent reference allocation: spend two-point ranks first.
    internal static int[] Allocate(int total)
    {
        var ranks = new int[9];
        ranks[3] = Math.Min(total / 2, 3);
        total -= ranks[3] * 2;
        for (int i = 0; i < ranks.Length; i++)
        {
            if (i == 3) continue;
            ranks[i] = Math.Min(total, Maxima[i]);
            total -= ranks[i];
        }
        Assert.Equal(0, total);
        return ranks;
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 15)]
    [InlineData(4, 20)]
    [InlineData(5, 25)]
    [InlineData(6, 30)]
    [InlineData(7, 35)]
    [InlineData(8, 40)]
    public void AllTotalsAgainstTier(int tier, int cap)
    {
        Assert.Equal(cap, SinSelection.CapFor(tier));
        for (int s = 0; s <= 40; s++)
        {
            int[] ranks = Allocate(s);
            if (s > cap)
            {
                Assert.Throws<ArgumentException>(() => new SinSelection(tier, ranks));
                continue;
            }
            var selection = new SinSelection(tier, ranks);
            Assert.Equal(s, selection.Sin);
            for (int i = 0; i < 9; i++)
            {
                bool allowed = ranks[i] < Maxima[i] && s + (i == 3 ? 2 : 1) <= cap;
                Assert.Equal(allowed, selection.CanIncrease((Modifier)i));
            }
        }
    }

    [Fact]
    public void InvalidRanksTiersAndUnavailableHooksAreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SinSelection.Empty(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SinSelection.Empty(9));
        Assert.Throws<ArgumentException>(() => new SinSelection(1, new int[8]));
        Assert.Throws<ArgumentException>(() => new SinSelection(1, new int[10]));
        for (int i = 0; i < 9; i++)
        {
            var ranks = new int[9];
            ranks[i] = -1;
            Assert.Throws<ArgumentOutOfRangeException>(() => new SinSelection(8, ranks));
            ranks[i] = Maxima[i] + 1;
            Assert.Throws<ArgumentOutOfRangeException>(() => new SinSelection(8, ranks));
            ranks[i] = 1;
            Assert.Throws<ArgumentException>(() => new SinSelection(8, ranks, m => (int)m != i));
        }
    }

    [Fact]
    public void AttackSpeedCostsTwoEvenWhenOnePointRemains()
    {
        var ranks = new[] { 5, 5, 3, 0, 5, 1, 0, 0, 0 };
        var selection = new SinSelection(4, ranks);
        Assert.Equal(19, selection.Sin);
        Assert.False(selection.CanIncrease(Modifier.AttackSpeed));
        Assert.True(selection.CanIncrease(Modifier.BossDamage));
        ranks[3]++;
        Assert.Throws<ArgumentException>(() => new SinSelection(4, ranks));
        Assert.Equal(0, selection.Ranks[3]);
    }

    [Fact]
    public void EffectsAreIndependentAndAdditive()
    {
        var full = new SinSelection(8, Maxima);
        Assert.Equal(40, full.Sin);
        Assert.Equal(2, full.DamageFactor(false));
        Assert.Equal(2, full.HealthFactor(false));
        Assert.Equal(2, full.HealthFactor(true));
        Assert.Equal(2, full.DamageFactor(true));
        Assert.Equal(1.3, full.MovementFactor);
        Assert.Equal(1 / 1.3, full.AttackDelayFactor);
        Assert.Equal(2, full.DensityFactor);
        Assert.Equal(0.5, full.HealingFactor);
        var mixed = new SinSelection(4, new[] { 3, 2, 1, 2, 2, 1, 1, 1, 1 });
        Assert.Equal(1.6, mixed.DamageFactor(false));
        Assert.Equal(1.4, mixed.HealthFactor(false));
        Assert.Equal(1.25, mixed.DamageFactor(true));
        Assert.Equal(1.25, mixed.HealthFactor(true));
        Assert.Equal(16, mixed.Sin);
        Assert.Equal(new[] { 22.2m, 32.2m, 29m, 13m, 3.6m }, mixed.Rewards.EnhancementPercent);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(1, 7)]
    [InlineData(2, 9)]
    [InlineData(3, 11)]
    public void EliteQuotaUsesPercentagePoints(int rank, int target)
    {
        var selection = new SinSelection(1, new[] { 0, 0, 0, 0, 0, rank, 0, 0, 0 });
        Assert.Equal(target, (int)(20 * selection.EliteChance(0.25f)));
        Assert.Equal(rank == 0 ? 0.95f : 1f, selection.EliteChance(0.95f));
    }

    private static readonly int[][] QualityRows =
    {
        new[] {100,0,0,0,0}, new[] {50,35,15,0,0}, new[] {35,36,22,7,0},
        new[] {24,33,28,12,3}, new[] {15,29,33,17,6}, new[] {10,24,36,21,9},
        new[] {7,19,37,24,13}, new[] {5,14,37,28,16}, new[] {3,10,37,30,20}
    };

    public static IEnumerable<object[]> Totals => Enumerable.Range(0, 41).Select(s => new object[] { s });

    [Theory]
    [MemberData(nameof(Totals))]
    public void ExactBonusesAndEveryQualityTicket(int sin)
    {
        var rewards = new SinSelection(8, Allocate(sin)).Rewards;
        Assert.Equal(sin * 150m / 40, rewards.ItemDropPercent);
        Assert.Equal(sin * 200m / 40, rewards.SulfPercent);
        Assert.Equal(sin * 100m / 40, rewards.RareLootPercent);
        Assert.Equal(sin * 100m / 40, rewards.WeaponXpPercent);
        Assert.Equal(100m, rewards.EnhancementPercent.Sum());
        var counts = new int[5];
        int calls = 0;
        for (int ticket = 0; ticket < 1000; ticket++)
        {
            var EnhancementTier = rewards.RollEnhancement(limit =>
            {
                Assert.Equal(1000, limit);
                calls++;
                return ticket;
            });
            counts[(int)EnhancementTier]++;
        }
        Assert.Equal(sin == 0 ? 0 : 1000, calls);
        for (int i = 0; i < 5; i++)
        {
            var a = QualityRows[sin / 5][i];
            var b = QualityRows[(sin + 4) / 5][i];
            var expected = a * 10 + (b - a) * (sin % 5) * 2;
            Assert.Equal(expected, counts[i]);
            Assert.Equal(expected / 10m, rewards.EnhancementPercent[i]);
        }
    }

    [Theory]
    [InlineData(EnhancementTier.Standard, 1, 1, 0, 5)]
    [InlineData(EnhancementTier.Plus1, 1.05, 1.25, 1, 5)]
    [InlineData(EnhancementTier.Plus2, 1.10, 1.50, 1, 5)]
    [InlineData(EnhancementTier.Plus3, 1.15, 1.75, 2, 6)]
    [InlineData(EnhancementTier.Plus4, 1.20, 2, 3, 7)]
    public void WeaponThresholds(EnhancementTier EnhancementTier, double damage, double durability, int start, int cap)
    {
        var weapon = new EnhancementRules(EnhancementTier);
        Assert.Equal(damage, weapon.DamageFactor, 8);
        Assert.Equal(durability, weapon.DurabilityFactor);
        Assert.Equal(start, weapon.StartingRank);
        Assert.Equal(start, weapon.AtXp(weapon.StartingXp).Rank);
        Assert.Equal(cap, weapon.MaxRank);
        Assert.Equal(cap - 5, weapon.ExtraSlots);
        for (int rank = 1; rank <= cap; rank++)
        {
            double threshold = 50 * Math.Pow(2.5, rank - 1);
            Assert.Equal(rank - 1, weapon.AtXp(threshold - 0.01).Rank);
            Assert.Equal((rank, rank == cap ? 1.0 : 0.0), weapon.AtXp(threshold));
            Assert.Equal(rank, weapon.AtXp(threshold + 0.01).Rank);
            Assert.False(weapon.CanSetRank(rank - 1, rank));
            Assert.True(weapon.CanSetRank(rank, rank));
        }
        Assert.False(weapon.CanSetRank(cap + 1, 0));
    }
}
