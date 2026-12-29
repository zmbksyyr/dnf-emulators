using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>Proven C409/S409/N345 bodies. Event parameters never authorize progress.</summary>
public static class TitleProgressCn115
{
    public const ushort ProgressOpCode = 409;
    public const ushort InitializationOpCode = 345;
    public const int RequestLength = 10;
    public const int StateRowLength = 10;
    public const int InitializationTailLength = 16;

    public readonly record struct Request(uint Key, ushort EventA, ushort EventB, ushort EventC);

    /// <summary>Authoritative scalar projection; completion is represented by all three wire values zero.</summary>
    public sealed record State
    {
        public uint Key { get; }
        public ushort Remaining { get; }
        public bool Completed { get; }

        public State(uint key, uint remaining, bool completed)
        {
            if (remaining > ushort.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(remaining), "Title remaining must fit u16");
            if (completed != (remaining == 0))
                throw new ArgumentException("Title completion must agree with zero remaining", nameof(completed));
            Key = key;
            Remaining = (ushort)remaining;
            Completed = completed;
        }
    }

    public static Request ParseRequest(ReadOnlySpan<byte> body)
    {
        // Cn115CipherDispatch selects409%14=3 (Twofish, block16). Encryption
        // zero-pads10 bytes to16; decryption retains that tail as plaintext.
        if (body.Length != RequestLength
            && (body.Length != 16 || body[RequestLength..].IndexOfAnyExcept((byte)0) >= 0))
            throw new InvalidDataException("C409 requires10 bytes or standard zero padding to16");
        return new Request(BinaryPrimitives.ReadUInt32LittleEndian(body),
            BinaryPrimitives.ReadUInt16LittleEndian(body[4..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[6..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[8..]));
    }

    public static byte[] BuildSuccess(State state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var body = new byte[11];
        body[0] = 1;
        WriteState(body.AsSpan(1), state);
        return body;
    }

    /// <summary>Error mapping belongs to the caller; no error code is inferred or defaulted.</summary>
    public static byte[] BuildFailure(uint key, ushort error)
    {
        var body = new byte[7];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), error);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3), key);
        return body;
    }

    /// <summary>Includes completed rows to remove registered candidates. Tail semantics belong to the caller.</summary>
    public static byte[] BuildInitialization(IReadOnlyList<State> states, ReadOnlySpan<byte> tail)
    {
        ArgumentNullException.ThrowIfNull(states);
        if (tail.Length != InitializationTailLength)
            throw new ArgumentException("N345 requires an explicit16-byte tail", nameof(tail));
        var body = new byte[checked(4 + checked(states.Count * StateRowLength) + InitializationTailLength)];
        BinaryPrimitives.WriteUInt32LittleEndian(body, checked((uint)states.Count));
        var keys = new HashSet<uint>();
        int offset = 4;
        foreach (State state in states)
        {
            if (state is null)
                throw new ArgumentException("N345 contains a null state", nameof(states));
            if (!keys.Add(state.Key))
                throw new ArgumentException("N345 contains a duplicate title key", nameof(states));
            WriteState(body.AsSpan(offset, StateRowLength), state);
            offset += StateRowLength;
        }
        tail.CopyTo(body.AsSpan(offset));
        return body;
    }

    private static void WriteState(Span<byte> row, State state)
    {
        row.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(row, state.Key);
        BinaryPrimitives.WriteUInt16LittleEndian(row[4..], state.Remaining);
    }
}
