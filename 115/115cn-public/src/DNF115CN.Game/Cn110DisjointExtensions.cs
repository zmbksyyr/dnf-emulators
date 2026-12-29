using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// Reconstructed from CN110 native RVAs 12ce4e0, c1e840, 1711b40 and 14b3d80.
public static class Cn110DisjointExtensions
{
    public static IReadOnlyDictionary<uint, PvfDisjointCatalog.FixedReward[]> ReadFusion(JsonElement tokens)
    {
        var result = new Dictionary<uint, PvfDisjointCatalog.FixedReward[]>();
        foreach (var independent in PvfDisjointCatalog.Blocks(tokens.EnumerateArray().ToArray(), "[independent result]"))
        foreach (var item in PvfDisjointCatalog.Blocks(independent, "[particular item]"))
        {
            int[] inputs = PvfDisjointCatalog.Blocks(item, "[input index]").SelectMany(PvfDisjointCatalog.Numbers).ToArray();
            foreach (var block in PvfDisjointCatalog.Blocks(item, "[fixed output item by amalgam reinforce]"))
            {
                int[] values = PvfDisjointCatalog.Numbers(block);
                if (inputs.Length == 0 || values.Length == 0 || values.Length % 3 != 0)
                    throw new InvalidDataException("Incomplete fusion-stone disjoint rewards");
                var tiers = new PvfDisjointCatalog.FixedReward[4];
                for (int i = 0; i < values.Length; i += 3)
                {
                    int tier = values[i];
                    if (tier < 0 || tier > 3 || tiers[tier] != null || values[i + 1] <= 0 || values[i + 2] <= 0)
                        throw new InvalidDataException("Invalid fusion-stone disjoint tier");
                    tiers[tier] = new((uint)values[i + 1], (uint)values[i + 2]);
                }
                if (tiers.Any(t => t == null)) throw new InvalidDataException("Missing fusion-stone disjoint tier");
                foreach (int input in inputs)
                {
                    if (input <= 0 || result.TryGetValue((uint)input, out var prior) && !prior.SequenceEqual(tiers))
                        throw new InvalidDataException("Conflicting fusion-stone disjoint rewards");
                    result[(uint)input] = tiers;
                }
            }
        }
        return result;
    }

    public static int EngravingTier(uint item, ReadOnlySpan<byte> instance)
    {
        if (instance.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(instance[2..]) != item)
            throw new InvalidDataException("Fusion-stone disjoint instance does not match its source");
        int sum = 0, maximum = 0;
        foreach (byte value in instance.Slice(192, 4)) { sum += value; maximum = Math.Max(maximum, value); }
        if (sum > 3) throw new InvalidDataException("Invalid fusion-stone engraving points");
        return maximum;
    }

    // This broadens journal insertion only. NPC-specific registration reward and training permissions stay separate.
    public static bool RegistersArmory(byte space, bool registration, PvfContentRecord source) =>
        space == 0 && (registration || PvfEquipmentRules.Read(source)?.MinimumLevel == 115);
}
