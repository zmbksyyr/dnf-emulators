using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// Native 12feb80/12fee50/12ff6f0. Personal card enchanting only; robot/customer payments are separate.
public sealed class Cn110ExpertEnchant
{
    public sealed record Recipe(uint Id, byte Rarity, int Level, HashSet<uint> Cards);
    public sealed record Outcome(bool Success, Cn110ExpertJobChange Change, int Level, byte Rarity);
    private readonly Cn110ExpertJobCatalog jobs;
    private readonly Dictionary<uint, Recipe> recipes = new();
    private readonly Dictionary<int, int[]> rates = new();

    public Cn110ExpertEnchant(PvfDocuments documents, Cn110ExpertJobCatalog jobs)
    {
        this.jobs = jobs;
        if (!jobs.Jobs.TryGetValue(1, out var job)) throw new InvalidDataException("Missing enchanter profession");
        var tokens = documents.Tokens(job.Path).EnumerateArray().ToArray();
        foreach (var block in PvfDisjointCatalog.Blocks(tokens, "[rarity]"))
        {
            if (block.Length == 0 || block[0][0].GetInt32() != 0) throw new InvalidDataException("Missing enchant rarity");
            int rarity = block[0][1].GetInt32();
            var fields = PvfDocuments.Sections(JsonSerializer.SerializeToElement(block));
            int level = Integer(fields, "[expert job level]"), recipe = Integer(fields, "[recipe]");
            var inputs = PvfEnchantmentRules.Values(fields, "[base result]").Select(v => v.GetInt32()).ToArray();
            if (RateIndex(rarity) < 0 || level <= 0 || recipe <= 0 || inputs.Length == 0 || inputs.Length % 2 != 0 || inputs.Any(n => n <= 0) ||
                !recipes.TryAdd((uint)recipe, new((uint)recipe, (byte)rarity, level, inputs.Chunk(2).Select(r => (uint)r[0]).ToHashSet())))
                throw new InvalidDataException("Invalid personal enchant recipe");
        }
        int[] table = PvfTokens.Sections(documents.Source.Read(job.Path)).Where(s => s.Name == "monstercard exp")
            .SelectMany(s => s.Integers).ToArray();
        if (table.Length == 0 || table.Length % 11 != 0) throw new InvalidDataException("Invalid enchant rate table width");
        foreach (int[] row in table.Chunk(11))
            if (row[0] <= 0 || row.Skip(1).Take(8).Any(n => n is < 0 or > 100) || row[9] < 0 || row[10] < row[9] || row[10] == int.MaxValue || !rates.TryAdd(row[0], row))
                throw new InvalidDataException("Invalid enchant rate or experience range");
    }

    private static int Integer(JsonElement fields, string tag)
    {
        var values = PvfEnchantmentRules.Values(fields, tag);
        return values.Length == 1 && values[0].TryGetInt32(out int n) ? n : throw new InvalidDataException("Invalid enchant field " + tag);
    }
    private static int RateIndex(int rarity) => rarity is >= 0 and < 5 ? rarity + 1 : rarity is >= 6 and < 9 ? rarity : -1;

    public Outcome Roll(Cn110ExpertJobState before, byte characterLevel, uint recipe, uint card, int rarity, Func<int, int>? draw = null)
    {
        int level = jobs.Level(before, characterLevel);
        if (before.Job != 1 || !recipes.TryGetValue(recipe, out var rule) || rarity != rule.Rarity ||
            level < rule.Level || !rates.TryGetValue(level, out var row))
            throw new InvalidDataException("The enchanter has not qualified for this card recipe");
        draw ??= RandomNumberGenerator.GetInt32;
        int Draw(int max) { int value = draw(max); return value >= 0 && value < max ? value : throw new InvalidDataException("Invalid enchant random draw"); }
        bool success = Draw(100) < row[RateIndex(rarity)];
        uint exp = success ? checked((uint)(row[9] + (row[9] == row[10] ? 0 : Draw(checked(row[10] - row[9] + 1))))) : 0;
        uint cap = Math.Max(before.Experience, checked((uint)jobs.Jobs[1].Thresholds[^1]));
        var after = before with { Experience = checked((uint)Math.Min(cap, (ulong)before.Experience + exp)) };
        int afterLevel = jobs.Level(after, characterLevel);
        var rarities = jobs.Project(after, characterLevel).Rarities;
        return new(success, new(before, after, characterLevel), afterLevel, rarities.Length == 0 ? (byte)0 : rarities[^1]);
    }

    public static Dictionary<uint, long> Costs(PvfContentRecord recipe)
    {
        var values = PvfEnchantmentRules.Values(recipe.Sections, "[input item]");
        if (values.Length == 0 || values.Length % 2 != 0) throw new InvalidDataException("Missing enchant recipe costs");
        var result = new Dictionary<uint, long>();
        for (int i = 0; i < values.Length; i += 2)
        {
            if (!values[i].TryGetUInt32(out uint item) || !values[i + 1].TryGetUInt32(out uint count) || count == 0)
                throw new InvalidDataException("Invalid enchant recipe cost");
            result[item] = checked(result.GetValueOrDefault(item) + count);
        }
        return result;
    }

    public sealed record Request(ushort Owner, uint Recipe, byte Mode, byte TargetSpace, short TargetSlot, byte CardSpace, short CardSlot);
    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 16 || body[13..].IndexOfAnyExcept((byte)0) >= 0) throw new InvalidDataException("Invalid C593 request");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body[2..]),
            body[6], body[7], BinaryPrimitives.ReadInt16LittleEndian(body[8..]), body[10], BinaryPrimitives.ReadInt16LittleEndian(body[11..]));
    }
    public static byte[] Response(Outcome outcome)
    {
        // Native raw body is 19 bytes; byte6 is reserved, not part of experience.
        byte[] result = new byte[24]; result[0] = 1; result[1] = outcome.Success ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2), outcome.Change.After.Experience);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(7), outcome.Change.After.Endurance);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(11), checked((uint)outcome.Level));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(15), outcome.Rarity);
        return result;
    }
}
