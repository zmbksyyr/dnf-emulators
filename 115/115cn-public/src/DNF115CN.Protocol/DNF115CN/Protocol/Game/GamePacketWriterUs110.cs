using System;
using System.Buffers.Binary;
using DNF115CN.Protocol.Integrity;

namespace DNF115CN.Protocol.Game;

public sealed class GamePacketWriterUs110
{
	public const int HeaderSize = 16;

	public const byte ChannelInfoCategory = 0;

	public const ushort ChannelInfoOpCode = 1;

	private readonly PacketIntegritySender _integrity = new PacketIntegritySender();

	public byte[] BuildChannelInfoPacket(ReadOnlySpan<byte> plaintextBody, bool withHashChain = true)
	{
		byte[] array = ChannelInfoCipher.Encrypt(plaintextBody);
		return Seal(0, 1, array, compressed: false, isFirstPacket: true, withHashChain);
	}

	public byte[] SealRaw(byte category, ushort opCode, ReadOnlySpan<byte> wireBody, bool compressed = false, bool isFirstPacket = false)
	{
		return Seal(category, opCode, wireBody, compressed, isFirstPacket, withHashChain: true);
	}

	private byte[] Seal(byte category, ushort opCode, ReadOnlySpan<byte> wireBody, bool compressed, bool isFirstPacket, bool withHashChain)
	{
		int num = 16 + wireBody.Length;
		byte[] array = new byte[num];
		Span<byte> span = array.AsSpan(0, 16);
		span[0] = category;
		BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(1), opCode);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(3), (uint)num);
		uint value = DfoChecksums.Crc32N(wireBody);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(7), value);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(11), value);
		if (withHashChain)
		{
			uint num2 = _integrity.MakeHashForSending(wireBody, isFirstPacket);
			span[12] = (byte)num2;
			span[13] = (byte)(num2 >> 8);
			span[14] = (byte)(num2 >> 16);
		}
		span[15] = (compressed ? ((byte)1) : ((byte)0));
		wireBody.CopyTo(array.AsSpan(16));
		return array;
	}
}
