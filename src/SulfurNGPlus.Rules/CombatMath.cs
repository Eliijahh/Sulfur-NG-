using System;

namespace SulfurNGPlus.Rules;

// Pure scalar adaptations used at the native hook boundaries. Inputs that are
// not finite or are outside the intended sign (damage/healing/debuff updates)
// are returned unchanged. Rank-zero factors return the original bit-for-bit.
public static class CombatMath
{
    public static float ScaleDamage(float damage, SinSelection selection, bool boss)
    {
        if (!(damage > 0f) || float.IsInfinity(damage)) return damage;
        double factor = selection.DamageFactor(boss);
        return factor == 1 ? damage : (float)(damage * factor);
    }

    public static float ScaleHealing(float recovery, SinSelection selection)
    {
        if (!(recovery > 0f) || float.IsInfinity(recovery)) return recovery;
        double factor = selection.HealingFactor;
        return factor == 1 ? recovery : (float)(recovery * factor);
    }

    public static float ScaleMovementSpeed(float maxSpeed, SinSelection selection)
    {
        if (!(maxSpeed > 0f) || float.IsInfinity(maxSpeed)) return maxSpeed;
        double factor = selection.MovementFactor;
        return factor == 1 ? maxSpeed : (float)(maxSpeed * factor);
    }

    public static float ScaleAttackCooldown(float cooldown, SinSelection selection)
    {
        if (!(cooldown > 0f) || float.IsInfinity(cooldown)) return cooldown;
        double factor = selection.AttackSpeedFactor;
        return factor == 1 ? cooldown : (float)(cooldown / factor);
    }

    public static float ScaleDensity(float target, SinSelection selection)
    {
        if (!(target > 0f) || float.IsInfinity(target)) return target;
        double factor = selection.DensityFactor;
        return factor == 1 ? target : (float)(target * factor);
    }

    public static float AdjustEliteChance(float original, SinSelection selection)
    {
        if (float.IsNaN(original)) return original;
        int rank = selection.Ranks[(int)Modifier.EliteChance];
        if (rank == 0) return original;
        return Math.Min(1f, original + 0.10f * rank);
    }

    // Mirrors the native (int)(candidateCount * chance) truncation applied
    // after the prefix has adjusted the float chance.
    public static int EliteQuota(int candidateCount, float originalChance, SinSelection selection)
    {
        if (candidateCount <= 0 || float.IsNaN(originalChance)) return 0;
        return (int)(candidateCount * AdjustEliteChance(originalChance, selection));
    }
}
