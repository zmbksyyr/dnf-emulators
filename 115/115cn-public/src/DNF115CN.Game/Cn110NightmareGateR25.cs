using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public static class Cn110NightmareGateR25
{
    // 108 and 109 share the character entry bit. Neither requires The Borderline's quest.
    public static void Project(IReadOnlyDictionary<int, PvfSpecialChannelCatalog.Entry> entries, byte level, Span<byte> word)
    {
        if (!entries.TryGetValue(108, out var normal) || !entries.TryGetValue(109, out var challenge) ||
            normal.UnlockQuest.HasValue || challenge.UnlockQuest.HasValue || normal.MinimumLevel is not int minimum ||
            normal.MinimumGrowth is > 0 || challenge.MinimumGrowth is > 0 || challenge.MinimumLevel != minimum ||
            normal.EnterQuestBitPosition is not int position || position != challenge.EnterQuestBitPosition || position is < 0 or > 31)
            return;
        uint bit = 1u << position;
        uint mask = BinaryPrimitives.ReadUInt32LittleEndian(word);
        BinaryPrimitives.WriteUInt32LittleEndian(word, level >= minimum ? mask | bit : mask & ~bit);
    }
}
