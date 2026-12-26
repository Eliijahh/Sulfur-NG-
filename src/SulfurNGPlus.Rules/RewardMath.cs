using System;

namespace SulfurNGPlus.Rules;

// Pure reward arithmetic for the four passive bonuses. Functions return the
// input unchanged for zero bonus, non-positive invalid values, or an empty
// eligible set. Randomness is passed in by the hooks only when the bonus is
// active, so zero Sin never consumes extra draws.
public static class RewardMath
{
    public static double TargetDropChance(float originalChance, double factor)
    {
        if (!(originalChance > 0f) || float.IsInfinity(originalChance) || !(factor > 1)) return originalChance;
        // A vanilla chance already at or above 1 only guarantees one drop.
        return Math.Min(1.0, originalChance) * factor;
    }

    public static float CappedChance(double targetChance) =>
        double.IsNaN(targetChance) || targetChance <= 0 ? 0f : (float)Math.Min(1.0, targetChance);

    // The native roll already yielded one successful drop whenever target > 1.
    // Extra expected drops are whole extra draws plus a Bernoulli remainder.
    public static int ExtraItemDraws(double targetChance, Func<double>? nextRandom)
    {
        if (!(targetChance > 1.0) || double.IsInfinity(targetChance)) return 0;
        double excess = targetChance - 1.0;
        int draws = (int)Math.Floor(excess + 1e-9);
        double fraction = excess - draws;
        if (fraction > 1e-9 && nextRandom != null && nextRandom() < fraction) draws++;
        return draws;
    }

    public static int StochasticRound(int baseAmount, double factor, Func<double>? nextRandom)
    {
        if (baseAmount <= 0 || !(factor > 1.0) || double.IsInfinity(factor)) return baseAmount;
        double target = baseAmount * factor;
        if (double.IsInfinity(target)) return baseAmount;
        int whole = (int)Math.Floor(target);
        double fraction = target - whole;
        if (fraction > 1e-9 && nextRandom != null && nextRandom() < fraction) whole++;
        return whole;
    }

    public static float ScaleWeaponXp(float baseXp, double factor)
    {
        if (!(baseXp > 0f) || float.IsInfinity(baseXp) || !(factor > 1.0)) return baseXp;
        double target = baseXp * factor;
        return double.IsInfinity(target) ? baseXp : (float)target;
    }

    // Number of the total original tickets that should map to the rare group.
    // Returning rareCount means "leave the native ticket untouched".
    public static int AdjustedRareTicketThreshold(int totalWeight, int rareWeight, double factor)
    {
        if (totalWeight <= 0 || rareWeight <= 0 || rareWeight > totalWeight || !(factor > 1.0)) return Math.Max(0, rareWeight);
        double probability = (double)rareWeight / totalWeight;
        double target = Math.Min(1.0, probability * factor);
        if (!(target > probability)) return rareWeight;
        int threshold = (int)Math.Round(target * totalWeight + 1e-9, MidpointRounding.AwayFromZero);
        return Math.Max(rareWeight, Math.Min(totalWeight, threshold));
    }
}
