using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>56.2.17.0 C1825 and N1948 layouts from the shared baseline IDB.</summary>
/// <remarks>Unknown fields remain opaque. Only request mode1 has a verified caller.</remarks>
public static class WeeklyMissionCn115
{
    public const ushort RequestOpCode = 1825;
    public const ushort StateOpCode = 1948;
    public const int RequestLength = 22;
    public const int StateLength = 135;
    public const byte VerifiedStartMode = 1;
    public readonly record struct Request(byte Reserved, byte Mode, uint Category,
        uint First, uint Second, uint Third, uint Fourth);
    public readonly record struct Row(uint OpaqueValue, byte Flag);

    public static Request ParseRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length != RequestLength)
            throw new InvalidDataException("C1825 requires the verified22-byte body");
        // Byte0 comes from an uninitialized sender stack byte. It is not an admission flag.
        return new Request(body[0], body[1], Read(body,2), Read(body,6),
            Read(body,10), Read(body,14), Read(body,18));
    }

    public static byte[] BuildRequest(Request request)
    {
        var body = new byte[RequestLength];
        body[0] = request.Reserved; body[1] = request.Mode;
        Write(body,2,request.Category); Write(body,6,request.First);
        Write(body,10,request.Second); Write(body,14,request.Third); Write(body,18,request.Fourth);
        return body;
    }

    public sealed class State
    {
        private readonly byte[] body;
        public byte Enabled => body[0];
        public byte Status => body[1];
        public uint Category => Read(body,2);
        public State(ReadOnlySpan<byte> raw)
        {
            if (raw.Length != StateLength)
                throw new InvalidDataException("N1948 requires the verified135-byte body");
            body = raw.ToArray();
        }
        public uint OpaqueWord(int index)
        {
            if ((uint)index >= 4) throw new ArgumentOutOfRangeException(nameof(index));
            return Read(body,6+4*index);
        }
        public Row GetRow(int index)
        {
            if ((uint)index >= 4) throw new ArgumentOutOfRangeException(nameof(index));
            return new Row(Read(body,22+5*index),body[26+5*index]);
        }
        public byte[] ReservedBytes() => body.AsSpan(42,3).ToArray();
        public byte[] RawName(int index)
        {
            if ((uint)index >= 3) throw new ArgumentOutOfRangeException(nameof(index));
            return body.AsSpan(45+30*index,30).ToArray();
        }
        public byte[] ToArray() => (byte[])body.Clone();
    }
    private static uint Read(ReadOnlySpan<byte> body,int offset)
        => BinaryPrimitives.ReadUInt32LittleEndian(body[offset..]);
    private static void Write(Span<byte> body,int offset,uint value)
        => BinaryPrimitives.WriteUInt32LittleEndian(body[offset..],value);
}
