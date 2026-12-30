using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Current CN115 S2C notification payloads, not a C2S handler or gameplay implementation.
/// Evidence: current image SHA256 36ba391eb239b31bb6c1083a9d06d162727d82a751b0fd503fa7cf08a10fa3c8,
/// table 0x1507c90b0, category routing 0x1401d8fb0, callbacks 0x144ad3400/3510/3660
/// and 0x144ac8960/8a70/8bc0. Raw field names intentionally make no business-semantic claim.
/// Callers must remove cipher padding before passing the exact logical payload.
/// No registration, sending, persistence, request opcode, timing or rewards are inferred here.
/// </summary>
public static class EndkeeperNotificationsCn115
{
    public const byte Category = 0;
    public const ushort OmenPartyInfo = 2830;
    public const ushort Info = 2831;
    public const ushort Reward = 2832;
    public const ushort EventOmenPartyInfo = 3011;
    public const ushort EventInfo = 3012;
    public const ushort EventReward = 3013;

    public readonly record struct RawQuad(uint Value0, uint Value1, uint Value2, uint Value3);
    public readonly record struct PartyRow(RawQuad Values, byte State);
    public abstract record Payload;
    public sealed record InfoPayload(RawQuad Values, uint Value4) : Payload;
    public sealed record RewardPayload(uint Value0, uint Value1) : Payload;
    public sealed record PartyPayload(PartyRow Row0, PartyRow Row1, PartyRow Row2, PartyRow Row3, byte UpdateFlag) : Payload;

    public static int LogicalLength(ushort opcode) => opcode switch
    {
        OmenPartyInfo or EventOmenPartyInfo => 69,
        Info or EventInfo => 20,
        Reward or EventReward => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(opcode), opcode, "Not a current Endkeeper notification")
    };

    public static Payload Parse(byte category, ushort opcode, ReadOnlySpan<byte> body)
    {
        if (category != Category) throw new InvalidDataException("Endkeeper notification category must be 0");
        int length = LogicalLength(opcode);
        if (body.Length != length) throw new InvalidDataException($"Expected logical payload {length}, got {body.Length}");
        if (length == 8) return new RewardPayload(U32(body), U32(body.Slice(4)));
        if (length == 20) return new InfoPayload(Quad(body), U32(body.Slice(16)));
        return new PartyPayload(Row(body), Row(body.Slice(17)), Row(body.Slice(34)), Row(body.Slice(51)), body[68]);
    }

    public static byte[] Build(ushort opcode, Payload payload)
    {
        int length = LogicalLength(opcode);
        byte[] bytes = new byte[length];
        Span<byte> body = bytes;
        switch (payload)
        {
            case RewardPayload reward when length == 8:
                Put(body, reward.Value0); Put(body.Slice(4), reward.Value1);
                break;
            case InfoPayload info when length == 20:
                PutQuad(body, info.Values); Put(body.Slice(16), info.Value4);
                break;
            case PartyPayload party when length == 69:
                PutRow(body, party.Row0); PutRow(body.Slice(17), party.Row1);
                PutRow(body.Slice(34), party.Row2); PutRow(body.Slice(51), party.Row3);
                body[68] = party.UpdateFlag;
                break;
            default:
                throw new ArgumentException("Payload shape does not match notification opcode", nameof(payload));
        }
        return bytes;
    }

    private static uint U32(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt32LittleEndian(value);
    private static RawQuad Quad(ReadOnlySpan<byte> body) => new(U32(body), U32(body.Slice(4)), U32(body.Slice(8)), U32(body.Slice(12)));
    private static PartyRow Row(ReadOnlySpan<byte> body) => new(Quad(body), body[16]);
    private static void Put(Span<byte> destination, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(destination, value);
    private static void PutQuad(Span<byte> body, RawQuad values)
    {
        Put(body, values.Value0); Put(body.Slice(4), values.Value1);
        Put(body.Slice(8), values.Value2); Put(body.Slice(12), values.Value3);
    }
    private static void PutRow(Span<byte> body, PartyRow row) { PutQuad(body, row.Values); body[16] = row.State; }
}
