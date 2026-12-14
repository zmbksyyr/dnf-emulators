using System;

namespace Serve100.Protocol.Native;

/// <summary>原生 codec：XTEA（小端字序）。</summary>
public sealed class XteaLittleEndianCipher
{
	private readonly XteaBigEndianCipher _cipher;

	public XteaLittleEndianCipher(ReadOnlySpan<byte> key)
	{
		if (key.Length != 16)
		{
			throw new ArgumentException("Expected a 16-byte key");
		}
		_cipher = new XteaBigEndianCipher(SwapWords(key));
	}

	public byte[] Transform(ReadOnlySpan<byte> input, bool decrypt)
	{
		if (input.Length % 8 != 0)
		{
			throw new ArgumentException("Expected complete XTEA blocks");
		}
		return SwapWords(_cipher.Transform(SwapWords(input), decrypt));
	}

	private static byte[] SwapWords(ReadOnlySpan<byte> input)
	{
		byte[] array = input.ToArray();
		for (int i = 0; i < array.Length; i += 4)
		{
			array.AsSpan(i, 4).Reverse();
		}
		return array;
	}
}
