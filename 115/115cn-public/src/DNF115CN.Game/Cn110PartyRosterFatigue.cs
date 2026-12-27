using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110PartyRosterFatigue
{
    internal static byte[] FromMembers(byte[] roster, int extensionLength, Cn115Fatigue? fatigue,
        IEnumerable<(long Account,long Character)> orderedMembers)
    {
        if (fatigue == null) return roster;
        var now = fatigue.Clock.GetUtcNow();
        var balances = orderedMembers.Select(p => fatigue.Balance(p.Account,p.Character,now)).ToArray();
        return Encode(roster,extensionLength,balances);
    }

    // CN 1.1.0 RVA 0x1750d2a..0x1750ede. N9's 32-bit count is immediately
    // before the route. The client reads two 16-bit fields per human seat.
    public static byte[] Encode(byte[] roster, int extensionLength, IReadOnlyList<CharacterFatigueState> balances)
    {
        if (extensionLength < 0 || extensionLength > roster.Length - 5 || balances.Count is < 1 or > 8)
            throw new InvalidDataException("Invalid party fatigue roster");
        int routeOffset = roster.Length - extensionLength - 1;
        if (BinaryPrimitives.ReadInt32LittleEndian(roster.AsSpan(routeOffset-4)) != 0)
            throw new InvalidDataException("Party fatigue vector is already populated");
        byte[] result = new byte[checked(roster.Length + balances.Count * 4)];
        roster.AsSpan(0,routeOffset).CopyTo(result);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(routeOffset-4),balances.Count);
        int at = routeOffset;
        foreach (var balance in balances)
        {
            if (balance.Used > balance.Limit) throw new InvalidDataException("Invalid member fatigue balance");
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(at),balance.Used);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(at+2),balance.Limit);
            at += 4;
        }
        roster.AsSpan(routeOffset).CopyTo(result.AsSpan(at));
        return result;
    }
}
