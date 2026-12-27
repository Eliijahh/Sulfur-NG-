using System;
using System.Linq;
using Xunit;

namespace SulfurNGPlus.Rules.Tests;

public sealed class RewardMathTests
{
    [Theory]
    [InlineData(0, 20, 5, 360, 120, 0, 1)]
    [InlineData(5, 23, 6, 345, 112.5, .03125, 1.0625)]
    [InlineData(20, 30, 10, 300, 90, .125, 1.25)]
    [InlineData(40, 40, 15, 240, 60, .25, 1.5)]
    public void BonusLootScalesWithActiveSin(int sin, int weapons, int scrolls,
        double seconds, double initial, double advanced, double rare)
    {
        var rewards = new Rewards(sin);
        Assert.Equal(weapons, 20 + rewards.ExtraWeaponWeight);
        Assert.Equal(scrolls, 5 + rewards.ExtraScrollWeight);
        Assert.Equal(seconds, 360 * rewards.DropCooldownFactor, 3);
        Assert.Equal(initial, 120 * rewards.DepartureCooldownFactor, 3);
        Assert.Equal(advanced, rewards.AdvancedScrollChance);
        Assert.Equal(rare, rewards.RareWeaponFactor);
    }

    [Theory]
    [InlineData(0, 1.0, 1.0, 1.0, 1.0)]
    [InlineData(1, 1.0375, 1.05, 1.025, 1.025)]
    [InlineData(5, 1.1875, 1.25, 1.125, 1.125)]
    [InlineData(20, 1.75, 2.0, 1.5, 1.5)]
    [InlineData(40, 2.5, 3.0, 2.0, 2.0)]
    public void FactorsFollowAgreedCurves(int sin, double item, double sulf, double rare, double xp)
    {
        var rewards = new Rewards(sin);
        Assert.Equal(item, rewards.ItemDropFactor, 10);
        Assert.Equal(sulf, rewards.SulfFactor, 10);
        Assert.Equal(rare, rewards.RareLootFactor, 10);
        Assert.Equal(xp, rewards.WeaponXpFactor, 10);
    }

    [Fact]
    public void AllFortyOneTotalsMatchPercentProperties()
    {
        for (int sin = 0; sin <= 40; sin++)
        {
            var r = new Rewards(sin);
            Assert.Equal((double)r.ItemDropPercent, (r.ItemDropFactor - 1) * 100, 10);
            Assert.Equal((double)r.SulfPercent, (r.SulfFactor - 1) * 100, 10);
            Assert.Equal((double)r.RareLootPercent, (r.RareLootFactor - 1) * 100, 10);
            Assert.Equal((double)r.WeaponXpPercent, (r.WeaponXpFactor - 1) * 100, 10);
        }
    }

    [Fact]
    public void DropChanceScalesAndCapsWhileZeroLeavesInputUntouched()
    {
        Assert.Equal(0.6, RewardMath.TargetDropChance(0.4f, 1.5), 6);
        Assert.Equal(1f, RewardMath.CappedChance((float)RewardMath.TargetDropChance(0.4f, 2.5)));
        Assert.Equal(0.4f, RewardMath.TargetDropChance(0.4f, 1.0));
        Assert.Equal(1.5, RewardMath.TargetDropChance(1.5f, 1.0), 6);
        Assert.Equal(2.5, RewardMath.TargetDropChance(1.5f, 2.5), 6);
        Assert.Equal(2.5, RewardMath.TargetDropChance(1f, 2.5), 6);
        Assert.Equal(2.5, RewardMath.TargetDropChance(2f, 2.5), 6);
        Assert.Equal(0f, RewardMath.TargetDropChance(0f, 2.5));
        Assert.Equal(-1f, RewardMath.TargetDropChance(-1f, 2.5));
        Assert.True(double.IsNaN(RewardMath.TargetDropChance(float.NaN, 2.5)));
    }

    [Theory]
    [InlineData(1.0, 0.0, 0)]
    [InlineData(1.2, 0.19, 1)]
    [InlineData(1.2, 0.2, 0)]
    [InlineData(1.75, 0.74, 1)]
    [InlineData(1.75, 0.75, 0)]
    [InlineData(2.0, 0.99, 1)]
    [InlineData(2.5, 0.49, 2)]
    [InlineData(2.5, 0.5, 1)]
    [InlineData(3.25, 0.24, 3)]
    [InlineData(3.25, 0.25, 2)]
    public void SaturatedExtraDrawsMatchExpectedValue(double target, double roll, int expected)
    {
        Assert.Equal(expected, RewardMath.ExtraItemDraws(target, () => roll));
        Assert.Equal(0, RewardMath.ExtraItemDraws(0.75, () => throw new InvalidOperationException("no RNG when under one")));
    }

    [Fact]
    public void ExtraDrawsNeverRollWhenExcessIsWhole()
    {
        Assert.Equal(1, RewardMath.ExtraItemDraws(2.0, () => throw new InvalidOperationException("no remainder")));
        Assert.Equal(2, RewardMath.ExtraItemDraws(3.0, () => throw new InvalidOperationException("no remainder")));
    }

    [Fact]
    public void CoinAmountUsesStochasticRoundingAndNeverRollsBelowOneFactor()
    {
        Assert.Equal(10, RewardMath.StochasticRound(10, 1.0, () => throw new InvalidOperationException()));
        Assert.Equal(4, RewardMath.StochasticRound(3, 1.05, () => 0.14));
        Assert.Equal(3, RewardMath.StochasticRound(3, 1.05, () => 0.2));
        Assert.Equal(8, RewardMath.StochasticRound(3, 2.5, () => 0.4));
        Assert.Equal(7, RewardMath.StochasticRound(3, 2.5, () => 0.5));
        int randomCalls = 0;
        Assert.Equal(9, RewardMath.StochasticRound(3, 3.0, () => { randomCalls++; return 0; }));
        Assert.Equal(0, randomCalls);
        Assert.Equal(0, RewardMath.StochasticRound(0, 3.0, () => 0));
        Assert.Equal(-2, RewardMath.StochasticRound(-2, 3.0, () => 0));
    }

    [Theory]
    [InlineData(1, 102.5f)]
    [InlineData(5, 112.5f)]
    [InlineData(20, 150f)]
    [InlineData(40, 200f)]
    public void WeaponXpScalesPositiveFiniteValues(int sin, float expected)
    {
        Assert.Equal(expected, RewardMath.ScaleWeaponXp(100f, new Rewards(sin).WeaponXpFactor), 4);
        Assert.Equal(10000f, RewardMath.ScaleWeaponXp(10000f, 1.0));
        Assert.Equal(-5f, RewardMath.ScaleWeaponXp(-5f, 2.0));
        Assert.Equal(0f, RewardMath.ScaleWeaponXp(0f, 2.0));
        Assert.True(float.IsNaN(RewardMath.ScaleWeaponXp(float.NaN, 2.0)));
        Assert.Equal(float.PositiveInfinity, RewardMath.ScaleWeaponXp(float.PositiveInfinity, 2.0));
    }

    [Fact]
    public void WeaponXpAtFortyIsExactDouble()
    {
        Assert.Equal(250f, RewardMath.ScaleWeaponXp(125f, new Rewards(40).WeaponXpFactor));
        Assert.Equal(102.5f, RewardMath.ScaleWeaponXp(100f, new Rewards(1).WeaponXpFactor));
    }

    [Theory]
    [InlineData(10, 2, 1.0, 2)]
    [InlineData(10, 2, 2.0, 4)]
    [InlineData(10, 2, 2.5, 5)]
    [InlineData(10, 8, 2.0, 10)]
    [InlineData(10, 3, 2.0, 6)]
    [InlineData(100, 15, 1.5, 23)]
    [InlineData(0, 0, 2.5, 0)]
    [InlineData(10, 0, 2.5, 0)]
    [InlineData(10, 10, 2.5, 10)]
    public void RareTicketThresholdIsRoundedTargetAndBounded(int total, int rare, double factor, int expected)
    {
        Assert.Equal(expected, RewardMath.AdjustedRareTicketThreshold(total, rare, factor));
    }
}
