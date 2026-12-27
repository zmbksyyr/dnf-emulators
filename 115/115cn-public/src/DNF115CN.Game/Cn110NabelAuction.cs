using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

internal static class Cn110NabelAuction
{
    internal static int HardProbability(IReadOnlyList<PvfToken> tokens)
    {
        var block = PvfSpecialFields.Blocks(tokens, "bidding system prob").SingleOrDefault();
        if (block == null) return 0;
        var rows = PvfTokens.Sections(block, quotedLabels: false).Where(s => s.Name == "difficulty").ToArray();
        if (rows.Any(s => s.Values.Count != 2 || s.Values.Any(t => !t.IsInteger)))
            throw new InvalidDataException("Invalid Nabel bidding probability table");
        var hard = rows.SingleOrDefault(s => s.Values[0].Bits == 1);
        int chance = hard?.Values[1].Bits ?? 0;
        return chance is >= 0 and <= 10000 ? chance : throw new InvalidDataException("Invalid Nabel hard bidding chance");
    }
}
