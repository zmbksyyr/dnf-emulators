using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

public sealed partial record PvfWeiyangPopulation
{
    // Native 1473bd0 also recovers population from the persisted magic total.
    public int CommonCountFor(ReadOnlySpan<byte> compass, PvfWeiyangCatalog.Floor? floor = null)
    {
        if (CommonCount == 0) return 0;
        if (compass.Length != 212) throw Bad("Incomplete compass");
        int count = Math.Max(CommonCount, compass[137]);
        if (floor is null) return count;
        int maximum = floor.UnverifiedUpgradeHeader[0].GetInt32();
        int perMonster = floor.UnverifiedUpgradeHeader[1].GetInt32();
        if (maximum <= 0 || perMonster <= 0 || (long)maximum * perMonster > ushort.MaxValue)
            throw Bad("Invalid current PVF fusion limit");
        int additional = Math.Min(maximum, BinaryPrimitives.ReadUInt16LittleEndian(compass[138..]) / perMonster);
        return Math.Min(255, Math.Max(count, CommonCount + additional));
    }

    // Native 14738c0: ordinary followers occupy altar positions left by villains.
    // This returns a follower count; it is not the number of villain monsters.
    public int FollowerCountFor(ReadOnlySpan<byte> options, PvfWeiyangCompassCatalog effects)
    {
        if (options.Length != 8) throw Bad("Expected eight compass options");
        int villains = 0;
        foreach (byte option in options)
        {
            if (!effects.Rules.TryGetValue(option, out var rule)) continue;
            foreach (var effect in rule.Effects)
            {
                if (PvfWeiyangCompassCatalog.VillainPath(effect.Kind) is null) continue;
                if (effect.Value < 0) throw Bad("Negative compass extra-monster count");
                villains = checked(villains + effect.Value);
            }
        }
        return Math.Min(FollowerCount, Math.Max(0, Altars.Length - villains));
    }
}

public sealed partial class Cn115WeiyangRuntime
{
    private PvfWeiyangCompassCatalog? populationEffects;

    private WeiyangRunInfo PopulationInfo(DNF115CN.Persistence.InventoryItemRecord selected,
        PvfWeiyangCatalog.Floor floor, PvfWeiyangPopulation population)
    {
        populationEffects ??= new PvfWeiyangCompassCatalog(catalog.Rule("miangdevilpalaceinstancebuff.etc").GetProperty("tokens"));
        int followers = population.FollowerCount == 0 ? 0 : population.FollowerCountFor(selected.State.AsSpan(128, 8), populationEffects);
        return new WeiyangRunInfo(selected, floor.Number, checked((byte)population.CommonCountFor(selected.State, floor)),
            checked((byte)followers), wire.UnverifiedRunTail);
    }
}
