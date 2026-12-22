#nullable enable
using System;

namespace FreshRoot;

internal static class QuestGrowth
{
    internal static uint BoostExperience(uint basis) =>
        (uint)Math.Min(uint.MaxValue, (ulong)basis * 120 / 100);

    // Basis points preserve fractional percentages for low-rate drops.
    internal static int Chance(int percent, bool active, bool helper = false) =>
        percent <= 0 ? 0 : Math.Min(10000, Math.Min(percent,100) * (active ? 120 : 100)
            + (helper ? 3000 : 0));

    internal static bool Roll(int percent, bool active, Func<int>? draw, bool helper = false)
    {
        int chance = Chance(percent, active, helper);
        if (chance == 0 || chance == 10000) return chance != 0;
        // Existing tests inject a whole-percent roll in [0, 99].
        if (draw == null) return Random.Shared.Next(10000) < chance;
        int value = draw();
        return value is >= 0 and < 100 && value * 100 < chance;
    }
}
