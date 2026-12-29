using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Framing;

public readonly record struct GameHeaderC2S(byte Category, ushort OpCode, int Length, uint Checksum, ushort Sequence)
{
	public int BodyLength => Length - 13;

	public const int Size = 13;

	public static GameHeaderC2S Parse(ReadOnlySpan<byte> frame)
	{
		if (frame.Length < 13)
		{
			throw new ArgumentException($"需要 {13} 字节头，实际 {frame.Length}");
		}
		return new GameHeaderC2S(frame[0], BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)), (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)), 2147483647u), BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(7, 4)), BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(11, 2)));
	}

	public override string ToString()
	{
		return $"({Category},{OpCode}) len={Length} body={BodyLength} seq={Sequence} crc=0x{Checksum:X8}";
	}
}
