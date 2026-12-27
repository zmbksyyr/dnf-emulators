using System;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115WeiyangCraftOptions
{
    public int CompassAdditionalRateDenominator { get; set; } = 1_000_000;
}

public sealed partial class Cn115WeiyangApproximateCraft
{
    // 1.1.0 RVA 11578e0. Select the ordinary replacement before rolling the additional effect.
    private byte[] RollFragmentOptions(InventoryItemRecord source, InventoryItemRecord material,
        PvfWeiyangRewardCatalog.Floor floor, PvfWeiyangFusionCatalog fusion)
    {
        if (material.Address.Space != 0 || !fusion.MaterialItems.Contains(material.Item))
            throw new InvalidDataException("Fragment fusion requires a current PVF fragment");

        var values = source.State.AsSpan(128, 8).ToArray();
        var extras = fusion.SingleAdditionalOptions.Concat(fusion.PartyAdditionalOptions).ToHashSet();
        var occupied = Enumerable.Range(0, values.Length).Where(i => values[i] != 0).ToArray();
        if (occupied.Length == 0) throw new InvalidDataException("Compass has no property to reroll");
        var ordinary = occupied.Where(i => !extras.Contains(values[i])).ToArray();
        var slots = ordinary.Length > 0 ? ordinary : occupied;
        int slot = slots[random.Next(slots.Length)];
        var otherOrdinary = ordinary.Where(i => i != slot).Select(i => values[i]).ToHashSet();
        var pool = floor.Compasses.Where(g => g.RawWeight > 0 &&
            !g.Choices.Any(c => otherOrdinary.Contains(c.Option))).ToArray();
        var group = Pick(pool, g => g.RawWeight);
        values[slot] = Pick(group.Choices, c => c.RawWeight).Option;

        var route = catalog.Routes[checked((int)source.Item)].Route;
        var additional = catalog.Dungeons[route.Dungeon].PartyLimit == 1
            ? fusion.SingleAdditionalOptions : fusion.PartyAdditionalOptions;
        if (additional.Length == 0) return values;
        var fragment = inventory.Stackable(material.Item) ?? throw new InvalidDataException("Missing fragment PVF");
        string rarity = PvfNpcShopCatalog.Scalar(fragment, "[rarity]") switch
        {
            2 => "rare", 3 => "unique", 4 => "epic", 6 => "legendary",
            _ => throw new InvalidDataException("Unsupported fragment rarity")
        };
        if (options.CompassAdditionalRateDenominator <= 0)
            throw new InvalidDataException("Invalid compass additional rate denominator");
        if (random.NextInt64(options.CompassAdditionalRateDenominator) < fusion.RarityRawWeights[rarity])
            values[slot] = additional[random.Next(additional.Length)];
        return values;
    }
}

public sealed partial class PvfWeiyangFusionCatalog
{
    // Used by both the request resolver and the transaction planner. The roll replaces one occupied slot.
    private static void ValidateFragmentSlots(ReadOnlySpan<byte> before, ReadOnlySpan<byte> after)
    {
        if (before.Length != 8 || after.Length != 8) throw Bad("Expected eight compass option slots");
        int changes = 0;
        for (int i = 0; i < before.Length; i++)
        {
            if (before[i] == after[i]) continue;
            if (before[i] == 0 || after[i] == 0 || ++changes > 1)
                throw Bad("Fragment fusion can replace only one occupied option");
        }
    }
}

public sealed partial class Cn115GmWeiyang
{
    // GM sends its base selections split by kind. Additional properties can occupy base slots as well.
    private bool AcceptCompassCounts(int item, int required, int ordinary, byte[] additional)
    {
        int total = ordinary + additional.Length;
        var allowed = Additional(item);
        return ordinary <= required && total >= required && total <= 8 &&
            additional.All(id => allowed.Contains(id));
    }
}
