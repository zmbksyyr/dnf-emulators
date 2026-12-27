using System;
using System.Buffers.Binary;
using System.Numerics;

namespace DNF115CN.Protocol.Crypto;

public sealed class DfoCustom8Cipher
{
	private const int StageCount = 128;

	private readonly uint[] _roundKeys;

	public DfoCustom8Cipher(ReadOnlySpan<byte> masterKey)
	{
		if (masterKey.Length != 40)
		{
			throw new ArgumentException($"DFO custom 8B cipher needs a 40B key, got {masterKey.Length}B", "masterKey");
		}
		_roundKeys = KeySchedule(masterKey);
	}

	public byte[] Transform(ReadOnlySpan<byte> input, bool decrypt)
	{
		byte[] array = new byte[input.Length];
		if (decrypt)
		{
			DecryptBlocks(input, array);
		}
		else
		{
			EncryptBlocks(input, array);
		}
		return array;
	}

	public void EncryptBlocks(ReadOnlySpan<byte> input, Span<byte> output)
	{
		if (input.Length % 8 != 0 || output.Length != input.Length)
		{
			throw new ArgumentException("Expected equal whole-block spans");
		}
		for (int i = 0; i < input.Length; i += 8)
		{
			ReadOnlySpan<byte> source = input.Slice(i, 8);
			uint num = BinaryPrimitives.ReadUInt32BigEndian(source);
			uint num2 = num ^ BinaryPrimitives.ReadUInt32BigEndian(source.Slice(4));
			int num3 = 0;
			int num4;
			for (num4 = 1; num4 != 128; num4++)
			{
				num ^= F1(num2, _roundKeys[num3]);
				if (++num4 == 128)
				{
					break;
				}
				num2 ^= F2(num, _roundKeys[num3 + 1], _roundKeys[num3 + 2]);
				if (++num4 == 128)
				{
					break;
				}
				num ^= F3(num2, _roundKeys[num3 + 3]);
				if (++num4 == 128)
				{
					break;
				}
				num3 ^= 4;
				num2 ^= num;
			}
			Span<byte> destination = output.Slice(i, 8);
			BinaryPrimitives.WriteUInt32BigEndian(destination, num);
			BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(4), num2);
		}
	}

	public void DecryptBlocks(ReadOnlySpan<byte> input, Span<byte> output)
	{
		if (input.Length % 8 != 0 || output.Length != input.Length)
		{
			throw new ArgumentException("Expected equal whole-block spans");
		}
		for (int i = 0; i < input.Length; i += 8)
		{
			ReadOnlySpan<byte> source = input.Slice(i, 8);
			uint num = BinaryPrimitives.ReadUInt32BigEndian(source);
			uint num2 = BinaryPrimitives.ReadUInt32BigEndian(source.Slice(4));
			num ^= F3(num2, _roundKeys[7]);
			num2 ^= F2(num, _roundKeys[5], _roundKeys[6]);
			num ^= F1(num2, _roundKeys[4]);
			for (int num3 = 31; num3 > 0; num3--)
			{
				int num4 = (((num3 & 1) == 0) ? 4 : 0);
				num2 ^= num;
				num ^= F3(num2, _roundKeys[num4 + 3]);
				num2 ^= F2(num, _roundKeys[num4 + 1], _roundKeys[num4 + 2]);
				num ^= F1(num2, _roundKeys[num4]);
			}
			Span<byte> destination = output.Slice(i, 8);
			BinaryPrimitives.WriteUInt32BigEndian(destination, num);
			BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(4), num ^ num2);
		}
	}

	private static uint F1(uint y, uint k0)
	{
		uint num = y + k0;
		uint num2 = num + BitOperations.RotateLeft(num, 1) - 1;
		return num2 ^ BitOperations.RotateLeft(num2, 4);
	}

	private static uint F2(uint x, uint k1, uint k2)
	{
		uint num = x + k1;
		num = num + 1 + BitOperations.RotateLeft(num, 2);
		num = k2 + (num ^ BitOperations.RotateLeft(num, 8));
		num = BitOperations.RotateLeft(num, 1) - num;
		return (num | x) ^ BitOperations.RotateLeft(num, 16);
	}

	private static uint F3(uint y, uint k3)
	{
		uint num = y + k3;
		return BitOperations.RotateLeft(num, 2) + num + 1;
	}

	private static uint[] KeySchedule(ReadOnlySpan<byte> masterKey)
	{
		uint[] array = new uint[8];
		for (int i = 0; i < 8; i++)
		{
			array[i] = BinaryPrimitives.ReadUInt32BigEndian(masterKey.Slice(i * 4, 4));
		}
		uint num = BinaryPrimitives.ReadUInt32BigEndian(masterKey.Slice(32, 4));
		uint num2 = BinaryPrimitives.ReadUInt32BigEndian(masterKey.Slice(36, 4));
		uint num3 = num ^ num2;
		uint[] array2 = new uint[8];
		uint num4 = num3 + array[0];
		uint num5 = num4 - 1 + BitOperations.RotateLeft(num4, 1);
		array2[0] = num5 ^ num ^ BitOperations.RotateLeft(num5, 4);
		num4 = array[1] + array2[0];
		uint num6 = num4 + 1 + BitOperations.RotateLeft(num4, 2);
		uint num7 = array[2] + (num6 ^ BitOperations.RotateLeft(num6, 8));
		uint num8 = BitOperations.RotateLeft(num7, 1) - num7;
		array2[1] = num3 ^ (num8 | array2[0]) ^ BitOperations.RotateLeft(num8, 16);
		num4 = array2[1] + array[3];
		array2[2] = array2[0] ^ (BitOperations.RotateLeft(num4, 2) + num4 + 1);
		array2[3] = array2[2] ^ array2[1];
		num4 = array2[3] + array[4];
		uint num9 = num4 - 1 + BitOperations.RotateLeft(num4, 1);
		array2[4] = num9 ^ array2[2] ^ BitOperations.RotateLeft(num9, 4);
		num4 = array2[4] + array[5];
		uint num10 = num4 + 1 + BitOperations.RotateLeft(num4, 2);
		uint num11 = array[6] + (num10 ^ BitOperations.RotateLeft(num10, 8));
		uint num12 = BitOperations.RotateLeft(num11, 1) - num11;
		array2[5] = array2[3] ^ (num12 | array2[4]) ^ BitOperations.RotateLeft(num12, 16);
		num4 = array2[5] + array[7];
		array2[6] = array2[4] ^ (BitOperations.RotateLeft(num4, 2) + num4 + 1);
		array2[7] = array2[5] ^ array2[6];
		return array2;
	}
}
