using System;

namespace Serve100.Protocol.Native;

/// <summary>原生 codec：32 位异或变换。</summary>
public static class Xor32Cipher
{
	public static byte[] Transform(ReadOnlySpan<byte> key, ReadOnlySpan<byte> input)
	{
		if (key.Length != 8 || input.Length % 4 != 0)
		{
			throw new ArgumentException("Invalid XOR32 key/block size");
		}
		byte[] array = input.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			array[i] ^= key[4 + i % 4];
		}
		return array;
	}
}
