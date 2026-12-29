using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSymbolFameCatalog
{
    private sealed record Rule(uint Start, IReadOnlyDictionary<byte, uint> Levels);
    private readonly IReadOnlyDictionary<(byte Type, byte Grade), Rule> rules;

    public PvfSymbolFameCatalog(PvfContentSource source)
    {
        PvfCompiledTable table = source.ReadCompiledTable("live/else/chn/common/emblemremodel/symbolemblemsystem/symbolemblemsystem.ctp");
        ILookup<long, PvfCompiledRecord> children = table.Records.ToLookup(record => record.Parent);
        var result = new Dictionary<(byte, byte), Rule>();
        foreach (PvfCompiledRecord root in table.Records.Where(record => record.Parent == -1 && record.Name == "[symbol option]"))
        {
            byte type = Byte(One(children[root.Index], "[type]").Cells.Single());
            byte grade = Byte(One(children[root.Index], "[grade]").Cells.Single());
            uint start = UInt(One(children[root.Index], "[start fame]").Cells.Single());
            PvfCompiledCell[] levelCells = One(children[root.Index], "[level stat]").Cells;
            if (levelCells.Length % 3 != 0) throw new InvalidDataException("Symbol fame level table is incomplete");
            var levels = new Dictionary<byte, uint>();
            foreach (PvfCompiledCell[] row in levelCells.Chunk(3))
                if (!levels.TryAdd(Byte(row[0]), UInt(row[2]))) throw new InvalidDataException("Duplicate symbol fame level");
            if (!result.TryAdd((type, grade), new Rule(start, levels))) throw new InvalidDataException("Duplicate symbol fame rule");
        }
        if (result.Count == 0) throw new InvalidDataException("Symbol fame table is empty");
        rules = result;
    }

    public uint Fame(ReadOnlySpan<byte> symbols)
    {
        if (symbols.Length % 3 != 0) return 0;
        ulong total = 0;
        var types = new HashSet<byte>();
        for (int i = 0; i < symbols.Length; i += 3)
        {
            byte type = symbols[i], grade = symbols[i + 1], level = symbols[i + 2];
            if (type == 0 && grade == 0 && level == 0) continue;
            if (!types.Add(type) || !rules.TryGetValue((type, grade), out Rule? rule)) return 0;
            total += rule.Start;
            foreach ((byte required, uint fame) in rule.Levels)
                if (required <= level) total += fame;
        }
        return checked((uint)Math.Min(total, uint.MaxValue));
    }

    private static PvfCompiledRecord One(IEnumerable<PvfCompiledRecord> records, string name) =>
        records.Single(record => record.Name == name);
    private static byte Byte(PvfCompiledCell cell) => checked((byte)UInt(cell));
    private static uint UInt(PvfCompiledCell cell) => cell.Number is double number && number >= 0 &&
        number <= uint.MaxValue && number == Math.Truncate(number) ? (uint)number :
        throw new InvalidDataException("Invalid symbol fame integer");
}

public sealed class PvfSeasonFameCatalog
{
    private readonly (long Experience, uint Fame)[] rows;

    public PvfSeasonFameCatalog(PvfContentSource source)
    {
        PvfToken[] tokens = source.Read("contents/system/seasonlevel/main.cos").ToArray();
        var result = new List<(long, uint)>();
        bool chart = false;
        for (int i = 0; i < tokens.Length; i++)
        {
            string? label = tokens[i].Label;
            if (label == "exp level chart") { chart = true; continue; }
            if (label == "/exp level chart") break;
            if (!chart || label != "level") continue;
            long experience = -1;
            uint fame = 0;
            while (++i < tokens.Length && tokens[i].Label != "/level")
            {
                if (tokens[i].Label == "acc exp") experience = Integer(tokens[++i]);
                else if (tokens[i].Label == "add fame value") fame = checked((uint)Integer(tokens[++i]));
            }
            if (experience < 0 || fame == 0 || result.Count != 0 && experience <= result[^1].Item1)
                throw new InvalidDataException("Invalid season fame row");
            result.Add((experience, fame));
        }
        if (result.Count == 0) throw new InvalidDataException("Season fame table is empty");
        rows = result.ToArray();
    }

    public uint Fame(long? experience, byte characterLevel)
    {
        if (!experience.HasValue || experience.Value < 0 || characterLevel < 115) return 0;
        foreach ((long maximum, uint fame) in rows)
            if (experience.Value <= maximum) return fame;
        return rows[^1].Fame;
    }

    private static long Integer(PvfToken token) => token.IsInteger ? token.Bits :
        throw new InvalidDataException("Invalid season fame integer");
}

public sealed class PvfWeiyangFameCatalog
{
    private readonly PvfWeiyangOddCatalog odds;
    private readonly IReadOnlyDictionary<uint, uint> maximumByTier;

    public PvfWeiyangFameCatalog(JsonElement tokens, PvfWeiyangOddCatalog odds)
    {
        this.odds = odds;
        JsonElement[] all = tokens.EnumerateArray().ToArray();
        int first = Array.FindIndex(all, token => token[0].GetInt32() == 3 && token[1].GetString() == "[max fame by tier]");
        int last = Array.FindIndex(all, token => token[0].GetInt32() == 3 && token[1].GetString() == "[/max fame by tier]");
        if (first < 0 || last <= first || (last - first - 1) % 2 != 0) throw new InvalidDataException("Invalid odd fame tier table");
        var values = new Dictionary<uint, uint>();
        for (int i = first + 1; i < last; i += 2)
            if (!values.TryAdd(all[i][1].GetUInt32(), all[i + 1][1].GetUInt32())) throw new InvalidDataException("Duplicate odd fame tier");
        maximumByTier = values;
    }

    public uint OptionFame(PvfContentRecord source, ReadOnlySpan<byte> state)
    {
        uint tier = PvfNpcShopCatalog.Scalar(source, "[grade]");
        ulong total = 0;
        foreach (WeiyangOddCn115.Option option in WeiyangOddCn115.Read(state, real: true))
        {
            if (option.Id == 0) continue;
            if (!odds.Real.TryGetValue(option.Id, out PvfWeiyangOddCatalog.Rule? rule) ||
                option.Value < rule.Minimum || option.Value > rule.Maximum) return 0;
            if (option.Value <= 0) continue;
            uint key = tier;
            if (rule.UnverifiedFields.Length >= 3 && rule.UnverifiedFields[2].ValueKind == JsonValueKind.Number &&
                rule.UnverifiedFields[2].TryGetUInt32(out uint optionTier) && maximumByTier.ContainsKey(optionTier))
                key = optionTier;
            if (maximumByTier.TryGetValue(key, out uint maximumFame) && rule.Maximum > 0)
                total += checked((uint)((long)option.Value * maximumFame / rule.Maximum));
        }
        return checked((uint)Math.Min(total, uint.MaxValue));
    }
}
