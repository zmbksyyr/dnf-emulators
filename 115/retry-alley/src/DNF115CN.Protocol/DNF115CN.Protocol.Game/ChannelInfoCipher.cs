using System;

namespace DNF115CN.Protocol.Game;

public static class ChannelInfoCipher
{
	private const byte XorMask = 181;

	public static byte[] Encrypt(ReadOnlySpan<byte> plaintext)
	{
		byte[] array = new byte[plaintext.Length];
		for (int i = 0; i < plaintext.Length; i++)
		{
			array[i] = RotateLeft((byte)(plaintext[i] ^ 0xB5), 2);
		}
		return array;
	}

	public static byte[] Decrypt(ReadOnlySpan<byte> ciphertext)
	{
		byte[] array = new byte[ciphertext.Length];
		for (int i = 0; i < ciphertext.Length; i++)
		{
			array[i] = (byte)(RotateLeft(ciphertext[i], 6) ^ 0xB5);
		}
		return array;
	}

	private static byte RotateLeft(byte value, int count)
	{
		count &= 7;
		if (count != 0)
		{
			return (byte)((value << count) | (value >> 8 - count));
		}
		return value;
	}
}
