using System;
using System.Buffers.Binary;
using System.Numerics;

namespace DNF115CN.Protocol.Crypto;

public sealed class DfoCustom16Cipher
{
	private static readonly uint[] Constants = new uint[17]
	{
		128u, 27u, 54u, 108u, 216u, 171u, 77u, 154u, 47u, 94u,
		188u, 99u, 198u, 151u, 53u, 106u, 212u
	};

	private readonly uint[] _forward = new uint[4];

	private readonly uint[] _reverse = new uint[4];

	public DfoCustom16Cipher(ReadOnlySpan<byte> key)
	{
		if (key.Length != 16)
		{
			throw new ArgumentException("Expected a 16-byte key");
		}
		for (int i = 0; i < 4; i++)
		{
			_forward[i] = BinaryPrimitives.ReadUInt32BigEndian(key.Slice(i * 4));
		}
		uint num = Diffuse(_forward[0] ^ _forward[2]);
		_reverse[1] = num ^ _forward[1];
		_reverse[3] = num ^ _forward[3];
		uint num2 = Diffuse(_reverse[1] ^ _reverse[3]);
		_reverse[0] = num2 ^ _forward[0];
		_reverse[2] = num2 ^ _forward[2];
	}

	private static uint Diffuse(uint value)
	{
		return value ^ BitOperations.RotateLeft(value, 8) ^ BitOperations.RotateRight(value, 8);
	}

	public byte[] Transform(ReadOnlySpan<byte> input, bool decrypt)
	{
		if (input.Length % 16 != 0)
		{
			throw new ArgumentException("Expected whole 16-byte blocks");
		}
		byte[] array = new byte[input.Length];
		uint[] array2 = (decrypt ? _reverse : _forward);
		for (int i = 0; i < input.Length; i += 16)
		{
			uint num = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i));
			uint num2 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i + 4));
			uint num3 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i + 8));
			uint num4 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i + 12));
			for (int j = 0; j < 16; j++)
			{
				uint num5 = Constants[decrypt ? (16 - j) : j];
				uint num6 = Diffuse(num ^ num3 ^ ((!decrypt) ? num5 : 0));
				uint num7 = num6 ^ array2[1] ^ num2;
				uint num8 = num6 ^ array2[3] ^ num4;
				uint num9 = BitOperations.RotateLeft(num8, 2);
				uint num10 = Diffuse(num7 ^ num8);
				uint num11 = BitOperations.RotateLeft(num3 ^ num10 ^ array2[2], 5);
				uint num12 = ~(num11 | num9) ^ num7;
				uint num13 = (num12 & num11) ^ BitOperations.RotateLeft(num ^ num10 ^ num5 ^ array2[0], 1);
				uint num14 = num13 ^ num12 ^ num11 ^ num9;
				num2 = ~(num13 | num14) ^ num12;
				num = BitOperations.RotateRight(num9 ^ (num2 & num14), 1);
				num3 = BitOperations.RotateRight(num14, 5);
				num4 = BitOperations.RotateRight(num13, 2);
			}
			uint num15 = Constants[(!decrypt) ? 16 : 0];
			uint num16 = Diffuse(num ^ num3 ^ ((!decrypt) ? num15 : 0));
			num2 ^= num16 ^ array2[1];
			num4 ^= num16 ^ array2[3];
			num16 = Diffuse(num2 ^ num4);
			num ^= num16 ^ array2[0] ^ num15;
			num3 ^= num16 ^ array2[2];
			BinaryPrimitives.WriteUInt32BigEndian(array.AsSpan(i), num);
			BinaryPrimitives.WriteUInt32BigEndian(array.AsSpan(i + 4), num2);
			BinaryPrimitives.WriteUInt32BigEndian(array.AsSpan(i + 8), num3);
			BinaryPrimitives.WriteUInt32BigEndian(array.AsSpan(i + 12), num4);
		}
		return array;
	}
}
