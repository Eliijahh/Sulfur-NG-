using System;
using System.Linq;
using Xunit;

namespace SulfurNGPlus.Rules.Tests;

public sealed class CombatMathTests
{
    private static readonly int[] Full = { 5, 5, 3, 3, 5, 3, 5, 4, 4 };
    private static SinSelection AtMax() => new(SinSelection.MaxTier, Full);

    [Theory]
    [InlineData(5, 0, false)]
    [InlineData(5, 1, false)]
    [InlineData(5, 0, true)]
    [InlineData(4, 0, true)]
    [InlineData(0, 0, false)]
    public void ScalesPositiveDamageByIndependentBossRank(int rank, int bossRank, bool boss)
    {
        var ranks = new int[9];
        ranks[(int)Modifier.EnemyDamage] = rank;
        ranks[(int)Modifier.BossDamage] = bossRank;
        var s = new SinSelection(8, ranks);
        float expected = 17f * (1 + (boss ? 0.25f * bossRank : 0.20f * rank));
        Assert.Equal(expected, CombatMath.ScaleDamage(17f, s, boss));
        Assert.Equal(0f, CombatMath.ScaleDamage(0f, AtMax(), boss));
        Assert.Equal(-3f, CombatMath.ScaleDamage(-3f, AtMax(), boss));
        Assert.Equal(float.PositiveInfinity, CombatMath.ScaleDamage(float.PositiveInfinity, AtMax(), boss));
        Assert.True(float.IsNaN(CombatMath.ScaleDamage(float.NaN, AtMax(), boss)));
    }

    [Fact]
    public void MaximumDamageFactorsAreExactlyTwo()
    {
        Assert.Equal(200f, CombatMath.ScaleDamage(100f, AtMax(), false));
        Assert.Equal(200f, CombatMath.ScaleDamage(100f, AtMax(), true));
    }

    [Fact]
    public void HealingOnlyScalesPositiveFiniteAmountsAtHalfAtMaximum()
    {
        Assert.Equal(50f, CombatMath.ScaleHealing(100f, AtMax()));
        Assert.Equal(25f, CombatMath.ScaleHealing(50f, AtMax()));
        Assert.Equal(-10f, CombatMath.ScaleHealing(-10f, AtMax()));
        Assert.Equal(0f, CombatMath.ScaleHealing(0f, AtMax()));
        Assert.Equal(float.PositiveInfinity, CombatMath.ScaleHealing(float.PositiveInfinity, AtMax()));
        Assert.True(float.IsNaN(CombatMath.ScaleHealing(float.NaN, AtMax())));
        Assert.Equal(100f, CombatMath.ScaleHealing(100f, SinSelection.Empty(8)));
    }

    [Fact]
    public void MovementZeroStaysRootedAndMaxGetsThirtyPercent()
    {
        Assert.Equal(0f, CombatMath.ScaleMovementSpeed(0f, AtMax()));
        Assert.Equal(6.5f, CombatMath.ScaleMovementSpeed(5f, AtMax()), 5);
        Assert.Equal(5f, CombatMath.ScaleMovementSpeed(5f, SinSelection.Empty(8)));
        Assert.Equal(-2f, CombatMath.ScaleMovementSpeed(-2f, AtMax()));
    }

    [Fact]
    public void AttackCooldownDividesByFactorAndInvalidValuesAreUntouched()
    {
        Assert.Equal(2f / 1.3f, CombatMath.ScaleAttackCooldown(2f, AtMax()), 5);
        Assert.Equal(0f, CombatMath.ScaleAttackCooldown(0f, AtMax()));
        Assert.Equal(-1f, CombatMath.ScaleAttackCooldown(-1f, AtMax()));
        Assert.Equal(2f, CombatMath.ScaleAttackCooldown(2f, SinSelection.Empty(8)));
    }

    [Fact]
    public void DensityDoublesFromFortyFiveRoomsAndFifteenDensity()
    {
        Assert.Equal(1350f, CombatMath.ScaleDensity(45f * 15f, AtMax()));
        Assert.Equal(0f, CombatMath.ScaleDensity(0f, AtMax()));
        Assert.Equal(45f * 15f, CombatMath.ScaleDensity(45f * 15f, SinSelection.Empty(8)));
    }

    [Theory]
    [InlineData(0, 25)]
    [InlineData(1, 35)]
    [InlineData(2, 45)]
    [InlineData(3, 55)]
    public void EliteChanceAddsPercentagePointsAndCapsAtOne(int rank, int expected)
    {
        var ranks = new int[9];
        ranks[(int)Modifier.EliteChance] = rank;
        var s = new SinSelection(8, ranks);
        Assert.Equal(expected, (int)(100 * CombatMath.AdjustEliteChance(0.25f, s)));
        Assert.Equal(rank == 0 ? 0.95f : 1f, CombatMath.AdjustEliteChance(0.95f, s));
        Assert.Equal(1f, CombatMath.AdjustEliteChance(1f, s));
        Assert.True(float.IsNaN(CombatMath.AdjustEliteChance(float.NaN, s)));
    }

    [Fact]
    public void A09QuotaFixturesMatchNativeFloatTruncation()
    {
        for (int rank = 0; rank <= 3; rank++)
        {
            var ranks = new int[9];
            ranks[(int)Modifier.EliteChance] = rank;
            var s = new SinSelection(8, ranks);
            Assert.Equal(new[] { 5, 7, 9, 11 }[rank], CombatMath.EliteQuota(20, 0.25f, s));
            Assert.Equal(0, CombatMath.EliteQuota(1, 0.25f, s));
        }
        Assert.Equal(0, CombatMath.EliteQuota(0, 0.25f, SinSelection.Empty(8)));
        Assert.Equal(1, CombatMath.EliteQuota(1, 0.95f, new SinSelection(8, new[] { 0, 0, 0, 0, 0, 3, 0, 0, 0 })));
        Assert.Equal(20, CombatMath.EliteQuota(20, 0.95f, new SinSelection(8, new[] { 0, 0, 0, 0, 0, 3, 0, 0, 0 })));
        Assert.Equal(1, CombatMath.EliteQuota(3, 0.5f, SinSelection.Empty(8))); // truncates 1.5, does not round
        foreach (var route in new[] { "EndlessMode", "ChallengeEnvironments", "DebugChapter", "ChurchHub", "Onboarding", "Unknown", "Act_02_Bridge" })
            Assert.Null(Campaign.Resolve(route));
    }

    [Fact]
    public void ZeroRankReturnsSameValues()
    {
        var s = SinSelection.Empty(8);
        Assert.Equal(0.33333334f, CombatMath.ScaleAttackCooldown(0.33333334f, s));
        Assert.Equal(0.73f, CombatMath.AdjustEliteChance(0.73f, s));
        Assert.Equal(12.3456f, CombatMath.ScaleDensity(12.3456f, s));
        Assert.Equal(12.3456f, CombatMath.ScaleDamage(12.3456f, s, true));
    }
}
