using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Exact logical result bodies for the current generic CN115 command 72.
/// Current-image evidence: processor 0x1401d8fb0 reads one outer flag and,
/// when zero, a little-endian error word, before invoking callback 0x144f59ad0.
/// That callback reads two bytes on the nonzero branch, or one on the zero branch.
/// Input SHA256: 36ba391eb239b31bb6c1083a9d06d162727d82a751b0fd503fa7cf08a10fa3c8.
/// This is not an Endkeeper business handler or a complete transport-frame parser.
/// Callers must decrypt and remove padding before supplying an exact logical body.
/// </summary>
public static class Cn115EplpResultCodec
{
    public const byte Category = Cn115EplpCommandCodec.Category;
    public const ushort OpCode = Cn115EplpCommandCodec.OpCode;
    public const int NonzeroLogicalLength = 3;
    public const int ZeroLogicalLength = 4;

    public abstract record Body;
    public sealed record NonzeroBody(byte RawOuterFlag, Cn115EplpCommandCodec.SuccessfulCallbackPayload RawCallback) : Body;
    public sealed record ZeroBody(ushort RawErrorCode, byte RawCallbackByte) : Body;

    public static Body Parse(byte category, ushort opCode, ReadOnlySpan<byte> body)
    {
        if (category != Category || opCode != OpCode)
            throw new InvalidDataException("Not a current CN115 EPLP command result");
        if (body.IsEmpty)
            throw new InvalidDataException("Missing outer result flag");
        if (body[0] != 0)
        {
            if (body.Length != NonzeroLogicalLength)
                throw new InvalidDataException($"Expected {NonzeroLogicalLength} nonzero-result bytes, got {body.Length}");
            return new NonzeroBody(body[0], Cn115EplpCommandCodec.ParseSuccessfulCallbackPayload(body.Slice(1)));
        }
        if (body.Length != ZeroLogicalLength)
            throw new InvalidDataException($"Expected {ZeroLogicalLength} zero-result bytes, got {body.Length}");
        return new ZeroBody(BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1)), body[3]);
    }

    public static byte[] Build(Body body)
    {
        switch (body)
        {
            case NonzeroBody nonzero when nonzero.RawOuterFlag != 0:
                byte[] success = new byte[NonzeroLogicalLength];
                success[0] = nonzero.RawOuterFlag;
                Cn115EplpCommandCodec.BuildSuccessfulCallbackPayload(nonzero.RawCallback).CopyTo(success, 1);
                return success;
            case ZeroBody zero:
                byte[] failure = new byte[ZeroLogicalLength];
                BinaryPrimitives.WriteUInt16LittleEndian(failure.AsSpan(1), zero.RawErrorCode);
                failure[3] = zero.RawCallbackByte;
                return failure;
            default:
                throw new ArgumentException("Nonzero branch requires a nonzero outer flag and a known result shape", nameof(body));
        }
    }
}
