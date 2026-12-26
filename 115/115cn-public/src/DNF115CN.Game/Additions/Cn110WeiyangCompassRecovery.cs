using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115WeiyangApproximateLoot
{
    // Native 115b2f0; keep identity, slot and non-compass state from the caller.
    public byte[] InitializeCompassCore(uint item, byte[] core)
    {
        if (core.Length != 212 || !catalog.Routes.ContainsKey(checked((int)item)))
            throw new InvalidDataException("Unresolved compass route or incomplete instance");
        byte[] initialized = core.ToArray();
        NewCompass(checked((int)item)).CopyTo(initialized, 128);
        return initialized;
    }

    // Native 1473a60 via 115b3a0: existing affixes and magic total are never rerolled.
    public byte[] NormalizeCompassCore(uint item, byte[] core)
    {
        if (core.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2)) != item)
            throw new InvalidDataException("Incomplete compass identity");
        if (!catalog.Routes.TryGetValue(checked((int)item), out var route)) return core;
        var population = PvfWeiyangPopulation.Read(catalog.Scripts.GetProperty(catalog.Dungeons[route.Route.Dungeon].Path).GetProperty("tokens"));
        byte followers = checked((byte)population.FollowerCountFor(core.AsSpan(128, 8), compass));
        if (core[136] == followers) return core;
        byte[] normalized = core.ToArray();
        normalized[136] = followers;
        return normalized;
    }
}

public sealed partial class Cn115Inventory
{
    public Func<uint, byte[], byte[]>? CompassInitializer { get; set; }
    public Func<uint, byte[], byte[]>? CompassNormalizer { get; set; }

    // Used while constructing a delivery plan; persistence remains in its caller's transaction.
    public byte[] PrepareCompassCore(uint item, byte[] core, bool initialize)
    {
        byte[] prepared = initialize && CompassInitializer is { } create ? create(item, core) : core;
        return CompassNormalizer?.Invoke(item, prepared) ?? prepared;
    }

    // Native e57280: refresh only after relocation, committing all cores with expected values.
    private bool EnsureCompassStates(CharacterRecord character)
    {
        if (CompassInitializer is null && CompassNormalizer is null) return true;
        var updates = new List<InventoryStateUpdate>();
        foreach (var item in Items(character).Where(i => i.Address.Space == 48))
        {
            var definition = Stackable(item.Item);
            if (definition is null || PvfStackableInventoryRules.Read(definition).Type != "[compass]") continue;
            if (item.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item)
                continue;
            bool blank = item.State.AsSpan(128, 16).ToArray().All(b => b == 0);
            byte[] prepared = PrepareCompassCore(item.Item, item.State, blank);
            if (!item.State.AsSpan().SequenceEqual(prepared))
                updates.Add(new InventoryStateUpdate(item.Instance, item.State, prepared));
        }
        return updates.Count == 0 || store.UpdateStates(character.AccountId, character.Id, updates);
    }
}
