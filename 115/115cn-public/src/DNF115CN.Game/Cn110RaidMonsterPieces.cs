using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class Cn110RaidMonsterPieces
{
    public static IReadOnlyDictionary<int, uint> Parse(IReadOnlyList<PvfToken> tokens)
    {
        var sections = PvfTokens.Sections(tokens, false).Where(s => s.Name == "monster piece reward").ToArray();
        var result = new Dictionary<int, uint>();
        if (sections.Length == 0) return result;
        if (sections.Length != 1) throw new InvalidDataException("Repeated [monster piece reward]");
        var cells = sections[0].Values;
        if ((cells.Count % 2) != 0) throw new InvalidDataException("Invalid [monster piece reward]");
        for (int i = 0; i < cells.Count; i += 2)
        {
            var mode = cells[i];
            var item = cells[i + 1];
            if (!mode.IsInteger || !item.IsInteger || mode.Bits < 0 || item.Bits <= 0 ||
                !result.TryAdd(mode.Bits, (uint)item.Bits))
                throw new InvalidDataException("Invalid [monster piece reward] row");
        }
        return result;
    }

    public static uint? Select(IReadOnlyDictionary<int, uint> rewards, bool nabel, bool inae, string difficulty)
    {
        int mode = nabel ? PvfNabelCatalog.ModeValue(difficulty) : !inae && difficulty == "hard" ? 1 : 0;
        return rewards.TryGetValue(mode, out uint item) ? item : null;
    }

    public static Cn115ContentRewards.Draw[] ForDelivery(Cn115RaidAwards.MemberDraw member, uint? piece)
    {
        if (!piece.HasValue || member.Cards.Length == 0) return member.Items;
        byte[] state = new byte[212];
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), piece.Value);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), 1);
        return [.. member.Items, new("monster_piece", new MailAttachment(piece.Value, 1, state, [], []))];
    }
}
