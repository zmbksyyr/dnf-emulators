using System;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;

namespace DNF115CN.Game.Protocol;

public static class SkipjackSessionCipher
{
	public static byte[] Transform(ReadOnlySpan<byte> material, ReadOnlySpan<byte> input, bool encrypt)
	{
		if (material.Length != 334 || input.Length % 8 != 0)
		{
			throw new ArgumentException("Invalid Skipjack session material or block length");
		}
		SkipjackEngine skipjackEngine = new SkipjackEngine();
		skipjackEngine.Init(encrypt, new KeyParameter(material.Slice(140, 10).ToArray()));
		byte[] array = new byte[input.Length];
		for (int i = 0; i < input.Length; i += 8)
		{
			skipjackEngine.ProcessBlock(input.Slice(i, 8), array.AsSpan(i, 8));
		}
		return array;
	}
}
