using System;

namespace Serve100.Protocol.Native;

/// <summary>频道信息（0/1 material）引导加密：逐字节异或 0xB5 后循环左移 2 位。</summary>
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
