using System;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;

namespace DNF115CN.Game.Protocol;

public static class Twofish256Cipher
{
	public static byte[] Transform(ReadOnlySpan<byte> key, ReadOnlySpan<byte> input, bool encrypt)
	{
		if (key.Length != 32 || input.Length % 16 != 0)
		{
			throw new ArgumentException("Expected a 32-byte Twofish key and complete blocks");
		}
		TwofishEngine twofishEngine = new TwofishEngine();
		twofishEngine.Init(encrypt, new KeyParameter(key.ToArray()));
		byte[] array = input.ToArray();
		byte[] array2 = new byte[array.Length];
		for (int i = 0; i < array.Length; i += 16)
		{
			twofishEngine.ProcessBlock(array, i, array2, i);
		}
		return array2;
	}
}
