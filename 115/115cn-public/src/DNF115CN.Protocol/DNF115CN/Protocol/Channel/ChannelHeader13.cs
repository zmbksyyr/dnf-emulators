using System;
using System.Buffers.Binary;
using DNF115CN.Protocol.Integrity;

namespace DNF115CN.Protocol.Channel;

public readonly record struct ChannelHeader13(byte Classification, ushort MsgId, int Length, uint Checksum, ushort Seq)
{
	public int BodyLength => Length - 13;

	public const int Size = 13;

	public const byte DefaultClassification = 1;

	public static bool TryReadLength(ReadOnlySpan<byte> head, out int length)
	{
		length = 0;
		if (head.Length < 7)
		{
			return false;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(head.Slice(3, 4));
		if (num > int.MaxValue)
		{
			return false;
		}
		length = (int)num;
		return true;
	}

	public static ChannelHeader13 Parse(ReadOnlySpan<byte> frame)
	{
		if (frame.Length < 13)
		{
			throw new ArgumentException($"需要 {13} 字节头，实际 {frame.Length}");
		}
		return new ChannelHeader13(frame[0], BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)), (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)), 2147483647u), BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(7, 4)), BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(11, 2)));
	}

	public static bool VerifyChecksum(ReadOnlySpan<byte> frame)
	{
		if (frame.Length < 13)
		{
			return false;
		}
		return BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(7, 4)) == DfoChecksums.Crc32Dfo(0u, frame.Slice(11));
	}

	public static byte[] Build(ushort msgId, ReadOnlySpan<byte> body, ushort seq, byte classification = 1)
	{
		byte[] array = new byte[13 + body.Length];
		array[0] = classification;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), msgId);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), (uint)array.Length);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(11), seq);
		body.CopyTo(array.AsSpan(13));
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(7), DfoChecksums.Crc32Dfo(0u, array.AsSpan(11)));
		return array;
	}

	public override string ToString()
	{
		return $"h13(class={Classification} msg={MsgId} len={Length} seq={Seq} crc=0x{Checksum:X8})";
	}
}
