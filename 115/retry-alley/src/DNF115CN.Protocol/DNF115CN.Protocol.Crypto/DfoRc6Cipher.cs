using System;
using System.Buffers.Binary;
using System.Numerics;

namespace DNF115CN.Protocol.Crypto;

public sealed class DfoRc6Cipher
{
	private const int EffectiveKeyBytes = 32;

	private const int SBoxLength = 44;

	private const int Rounds = 20;

	private readonly byte[] _s = new byte[44];

	public int AlgoId => 2;

	public string Name => "RC6-480-DFO";

	public int BlockSize => 16;

	public int KeySize => 60;

	public DfoRc6Cipher(ReadOnlySpan<byte> masterKey)
	{
		if (masterKey.Length != 60)
		{
			throw new ArgumentException($"DFO RC6 needs a 60B key, got {masterKey.Length}B", "masterKey");
		}
		KeySchedule(masterKey.Slice(0, 32));
	}

	public void EncryptBlocks(ReadOnlySpan<byte> input, Span<byte> output)
	{
		if (input.Length % 16 != 0 || output.Length != input.Length)
		{
			throw new ArgumentException("Expected equal spans containing complete 16-byte blocks");
		}
		for (int i = 0; i < input.Length; i += 16)
		{
			EncryptBlock(input.Slice(i, 16), output.Slice(i, 16));
		}
	}

	public void DecryptBlocks(ReadOnlySpan<byte> input, Span<byte> output)
	{
		if (input.Length % 16 != 0 || output.Length != input.Length)
		{
			throw new ArgumentException("Expected equal spans containing complete 16-byte blocks");
		}
		for (int i = 0; i < input.Length; i += 16)
		{
			DecryptBlock(input.Slice(i, 16), output.Slice(i, 16));
		}
	}

	private void KeySchedule(ReadOnlySpan<byte> effectiveKey)
	{
		uint[] array = new uint[9];
		for (int num = 31; num >= 0; num--)
		{
			int num2 = (num >> 2) + 1;
			array[num2] = (array[num2] << 8) + effectiveKey[num];
		}
		_s[0] = 99;
		for (int i = 1; i < 44; i++)
		{
			_s[i] = (byte)(_s[i - 1] - 71);
		}
		int num3 = 3 * Math.Max(44, 8);
		int num4 = 0;
		int num5 = 0;
		uint num6 = 0u;
		uint num7 = 0u;
		for (int j = 0; j < num3; j++)
		{
			byte b = (byte)BitOperations.RotateLeft(num7 + num6 + _s[num5], 3);
			_s[num5] = b;
			num7 = b;
			uint value = b + array[num4 + 1] + num6;
			int offset = (int)((num6 + b) & 0x1F);
			num6 = (array[num4 + 1] = BitOperations.RotateLeft(value, offset));
			num5 = (num5 + 1) % 44;
			num4 = (num4 + 1) % 8;
		}
	}

	private void EncryptBlock(ReadOnlySpan<byte> plaintext, Span<byte> ciphertext)
	{
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(plaintext);
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(plaintext.Slice(4));
		uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(plaintext.Slice(8));
		uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(plaintext.Slice(12));
		int num5 = 2;
		uint num6 = num2 + _s[0];
		uint num7 = num4 + _s[1];
		uint num8 = 0u;
		for (int i = 0; i < 20; i++)
		{
			byte num9 = _s[num5];
			num5 += 2;
			uint num10 = BitOperations.RotateLeft(num6 * (2 * num6 + 1), 5);
			uint num11 = BitOperations.RotateLeft(num7 * (2 * num7 + 1), 5);
			uint value = num ^ num10;
			num = num6;
			num8 = num9 + BitOperations.RotateLeft(value, (int)(num11 & 0x1F));
			uint num12 = BitOperations.RotateLeft(num3 ^ num11, (int)(num10 & 0x1F));
			num3 = num7;
			num7 = num8;
			num6 = _s[num5 - 1] + num12;
		}
		BinaryPrimitives.WriteUInt32LittleEndian(ciphertext, num + _s[42]);
		BinaryPrimitives.WriteUInt32LittleEndian(ciphertext.Slice(4), num6);
		BinaryPrimitives.WriteUInt32LittleEndian(ciphertext.Slice(8), num3 + _s[43]);
		BinaryPrimitives.WriteUInt32LittleEndian(ciphertext.Slice(12), num8);
	}

	private void DecryptBlock(ReadOnlySpan<byte> ciphertext, Span<byte> plaintext)
	{
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(ciphertext);
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(ciphertext.Slice(4));
		uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(ciphertext.Slice(8));
		uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(ciphertext.Slice(12));
		int num5 = 40;
		uint num6 = num3 - _s[43];
		uint num7 = num2;
		uint num8 = num - _s[42];
		uint num9 = num4;
		uint value = 0u;
		for (int i = 0; i < 20; i++)
		{
			byte b = _s[num5];
			num5 -= 2;
			uint num10 = num9;
			num9 = num6;
			uint num11 = num7;
			num7 = num8;
			uint num12 = BitOperations.RotateLeft(num8 * (2 * num8 + 1), 5);
			uint num13 = BitOperations.RotateLeft(num9 * (2 * num9 + 1), 5);
			byte b2 = _s[num5 + 3];
			num6 = num13 ^ BitOperations.RotateRight(num11 - b2, (int)(num12 & 0x1F));
			num8 = num12 ^ BitOperations.RotateRight(num10 - b, (int)(num13 & 0x1F));
			value = num6;
		}
		BinaryPrimitives.WriteUInt32LittleEndian(plaintext, num8);
		BinaryPrimitives.WriteUInt32LittleEndian(plaintext.Slice(4), num7 - _s[0]);
		BinaryPrimitives.WriteUInt32LittleEndian(plaintext.Slice(8), value);
		BinaryPrimitives.WriteUInt32LittleEndian(plaintext.Slice(12), num9 - _s[1]);
	}
}
