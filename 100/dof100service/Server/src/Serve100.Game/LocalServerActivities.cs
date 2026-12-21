using System.Collections.Immutable;

namespace Serve100.Game;

// The local server advertises Destiny2 and the requested BattlePass UI preview.
// BattlePass visibility does not enable purchases, mission rewards or entitlements.
// This same immutable
// configuration drives N108 and the native cash-shop event266 eligibility.
// Adding266 requires its complete mileage owner; it is not enabled by a price.
public static class LocalServerActivities
{
    public static ImmutableArray<ushort> Current { get; } = [4171,2520,2554];
    public const ushort MileageEvent = 266;

    public static uint InactivePurchaseMileage(uint configuredAward,ImmutableArray<ushort> activities)
    {
        if(activities.IsDefault||activities.Any(id=>id==0)||activities.Distinct().Count()!=activities.Length)
            throw new InvalidDataException("Purchase activity configuration is invalid");
        if(activities.Contains(MileageEvent))
            throw new InvalidDataException("Active mileage purchases require the complete mileage wallet owner");
        // Matched04CF2250 calls02BDB360 first and returns0 while266 is absent.
        // Preserve the configured award at the resource boundary; do not treat
        // the inactive result as proof that the source has no mileage policy.
        _=configuredAward;
        return 0;
    }
}
