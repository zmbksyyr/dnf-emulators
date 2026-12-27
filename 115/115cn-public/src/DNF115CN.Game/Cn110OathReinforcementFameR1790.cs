using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfOathReinforcementFameCatalog
{
    private readonly IReadOnlyDictionary<byte, uint> fameByLevel;

    public PvfOathReinforcementFameCatalog(PvfContentSource source)
        : this(source.Read("etc/famevalueinfo.etc"))
    {
    }

    public PvfOathReinforcementFameCatalog(IEnumerable<PvfToken> source)
    {
        PvfToken[] tokens = source.ToArray();
        int first = Array.FindIndex(tokens, token => token.Label == "oath reinforcement point");
        int last = Array.FindIndex(tokens, token => token.Label == "/oath reinforcement point");
        if (first < 0 || last <= first || (last - first - 1) % 2 != 0)
            throw new InvalidDataException("Invalid oath reinforcement fame table");

        var values = new Dictionary<byte, uint>();
        for (int i = first + 1; i < last; i += 2)
        {
            byte level = checked((byte)Integer(tokens[i]));
            uint fame = checked((uint)Integer(tokens[i + 1]));
            if (level > 9 || !values.TryAdd(level, fame))
                throw new InvalidDataException("Invalid oath reinforcement fame row");
        }
        if (values.Count != 10 || !values.Keys.Order().SequenceEqual(Enumerable.Range(0, 10).Select(i => (byte)i)))
            throw new InvalidDataException("Incomplete oath reinforcement fame table");
        fameByLevel = values;
    }

    public uint Fame(byte characterLevel, byte reinforcementLevel) =>
        characterLevel < 115 ? 0u : fameByLevel.TryGetValue(reinforcementLevel, out uint fame) ? fame : 0u;

    private static long Integer(PvfToken token) => token.IsInteger ? token.Bits :
        throw new InvalidDataException("Invalid oath reinforcement fame integer");
}

public sealed partial class Cn115Inventory
{
    public PvfOathReinforcementFameCatalog? OathReinforcementFameR1790 { get; set; }

    private uint OathReinforcementContributionR1790(CharacterRecord character)
    {
        byte? level = store.OathReinforcementLevelR1790(character.AccountId, character.Id);
        return level.HasValue && OathReinforcementFameR1790 != null
            ? OathReinforcementFameR1790.Fame(character.Level, level.Value)
            : 0u;
    }
}
