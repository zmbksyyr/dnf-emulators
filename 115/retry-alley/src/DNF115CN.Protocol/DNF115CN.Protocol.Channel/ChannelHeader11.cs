using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Channel;

public readonly record struct ChannelHeader11(byte Category, byte MsgNo, int Length, byte Ack, byte[] Reserved)
{
	public int BodyLength => Length - 11;

	public const int Size = 11;

	public const byte ServerCategory = 124;

	public const byte ClientCategory = 0;

	public static bool TryReadLength(ReadOnlySpan<byte> head, out int length)
	{
		length = 0;
		if (head.Length < 6)
		{
			return false;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(head.Slice(2, 4));
		if (num > int.MaxValue)
		{
			return false;
		}
		length = (int)num;
		return true;
	}

	public static ChannelHeader11 Parse(ReadOnlySpan<byte> frame)
	{
		if (frame.Length < 11)
		{
			throw new ArgumentException($"需要 {11} 字节头，实际 {frame.Length}");
		}
		int length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(2, 4)), 2147483647u);
		return new ChannelHeader11(frame[0], frame[1], length, frame[10], frame.Slice(6, 4).ToArray());
	}

	public static byte[] Build(byte msgNo, ReadOnlySpan<byte> body, byte category = 124, byte ack = 1)
	{
		byte[] array = new byte[11 + body.Length];
		array[0] = category;
		array[1] = msgNo;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), (uint)array.Length);
		array[10] = ack;
		body.CopyTo(array.AsSpan(11));
		return array;
	}

	public override string ToString()
	{
		return $"h11(cat=0x{Category:X2} msg={MsgNo} len={Length} ack={Ack})";
	}
}
