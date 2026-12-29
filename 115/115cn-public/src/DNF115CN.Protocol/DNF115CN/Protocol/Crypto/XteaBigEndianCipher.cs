using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Crypto;

public sealed class XteaBigEndianCipher
{
	private readonly uint[] _key = new uint[4];

	public XteaBigEndianCipher(ReadOnlySpan<byte> key)
	{
		if (key.Length != 16)
		{
			throw new ArgumentException("Expected 16-byte key", "key");
		}
		for (int i = 0; i < 4; i++)
		{
			_key[i] = BinaryPrimitives.ReadUInt32BigEndian(key.Slice(i * 4));
		}
	}

	public byte[] Transform(ReadOnlySpan<byte> input, bool decrypt)
	{
		if (input.Length % 8 != 0)
		{
			throw new ArgumentException("Expected complete XTEA blocks", "input");
		}
		byte[] array = new byte[input.Length];
		for (int i = 0; i < input.Length; i += 8)
		{
			uint num = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i));
			uint num2 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i + 4));
			uint num3 = (decrypt ? 3337565984u : 0u);
			for (int j = 0; j < 32; j++)
			{
				if (decrypt)
				{
					num2 -= (((num << 4) ^ (num >> 5)) + num) ^ (num3 + _key[(num3 >> 11) & 3]);
					num3 -= 2654435769u;
					num -= (((num2 << 4) ^ (num2 >> 5)) + num2) ^ (num3 + _key[num3 & 3]);
				}
				else
				{
					num += (((num2 << 4) ^ (num2 >> 5)) + num2) ^ (num3 + _key[num3 & 3]);
					num3 += 2654435769u;
					num2 += (((num << 4) ^ (num >> 5)) + num) ^ (num3 + _key[(num3 >> 11) & 3]);
				}
			}
			BinaryPrimitives.WriteUInt32BigEndian(array.AsSpan(i), num);
			BinaryPrimitives.WriteUInt32BigEndian(array.AsSpan(i + 4), num2);
		}
		return array;
	}
}
