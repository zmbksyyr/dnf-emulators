using System;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;

namespace DNF115CN.Game.Protocol;

public static class Cast128SessionCipher
{
	public static byte[] Transform(ReadOnlySpan<byte> material, ReadOnlySpan<byte> input, bool encrypt)
	{
		if (material.Length != 334 || input.Length % 8 != 0)
		{
			throw new ArgumentException("Invalid CAST128 session key material or block length");
		}
		Cast5Engine cast5Engine = new Cast5Engine();
		cast5Engine.Init(encrypt, new KeyParameter(material.Slice(16, 16).ToArray()));
		byte[] array = new byte[input.Length];
		for (int i = 0; i < input.Length; i += 8)
		{
			cast5Engine.ProcessBlock(input.Slice(i, 8), array.AsSpan(i, 8));
		}
		return array;
	}
}
