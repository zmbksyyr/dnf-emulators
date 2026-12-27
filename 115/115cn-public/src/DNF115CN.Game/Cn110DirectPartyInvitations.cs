#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn110DirectPartyInvitations
{
    // Native 1.1.0 RVA 0x14ffdde..0x14ffe5f constructs an ordinary
    // four-seat party from the configured info template for a direct invite.
    // Party invitation admission helper; the reference branch
    // reached by the synthetic fixture only accepts server-owned companions.
    public static PartyCn115.CreateRequest Recruitment(string infoHex)
    {
        byte[] info = Convert.FromHexString(infoHex);
        if (info.Length != 54) throw new InvalidDataException("Invalid direct party info template");
        return new(0, 0, [], 4, BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(4)),
            info[8], BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(9)), info[11], 0,
            BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(13)), info.AsSpan(29, 8).ToArray(),
            0, BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(45)), info[49], 0, 0);
    }
}
