using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Fixed 56.2.17 native repair callbacks: alt/C236 RVA 04fa5c10 reads
/// gold:u32 then endurance:u32 after success; alt/C603 RVA 04fa69c0
/// reads no success body and restores endurance from its current level table.
/// Both receive the common success:u8 / failure-code:u16 command envelope.
/// These must never be sent as cat0/236 (an unrelated notification consumer).
/// </summary>
public static class Cn115ExpertRepairWire
{
    public const ushort Extraction = 236;
    public const ushort Enchant = 603;
    public const ushort InsufficientGold = 22;
    public const ushort Rejected = 1;

    public static ExpertJobCn115 Job(ushort opcode) => opcode switch
    {
        Extraction => ExpertJobCn115.Extraction,
        Enchant => ExpertJobCn115.Enchant,
        _ => throw new ArgumentOutOfRangeException(nameof(opcode))
    };

    public static byte[] Success(ushort opcode, uint gold, int durability)
    {
        _ = Job(opcode);
        if (durability < 0) throw new InvalidDataException("Negative expert endurance");
        if (opcode == Enchant) return new byte[] { 1 };
        byte[] body = new byte[9];
        body[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), gold);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5), checked((uint)durability));
        return body;
    }

    public static byte[] Failure(ushort code) => new byte[] { 0, (byte)code, (byte)(code >> 8) };
}
