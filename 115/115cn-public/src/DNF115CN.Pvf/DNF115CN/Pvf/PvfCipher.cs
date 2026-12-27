using System;
using System.Buffers.Binary;
using System.Text;

namespace DNF115CN.Pvf;

public static class PvfCipher
{
	public enum Scheme
	{
		Legacy,
		Protected
	}

	public const uint DataConstant = 2531011u;

	public const uint StringConstant = 2531017u;

	private const uint Multiplier = 214013u;

	public static void ApplyGuard(Span<byte> header)
	{
		if (header.Length >= 28)
		{
			for (int i = 24; i < 28; i++)
			{
				header[i] ^= 85;
			}
		}
	}

	public static uint DeriveSeed(string key, Scheme scheme)
	{
		ArgumentException.ThrowIfNullOrEmpty(key, "key");
		if (scheme == Scheme.Legacy)
		{
			byte[] bytes = Encoding.ASCII.GetBytes(key);
			if (bytes.Length < 4)
			{
				throw new ArgumentException("pvf key needs at least 4 characters", "key");
			}
			return (uint)(1988257537 * bytes[0] + 449 * (bytes[3] + 449 * (bytes[2] + 449 * bytes[1])));
		}
		if (key.Length < 4)
		{
			throw new ArgumentException("pvf key needs at least 4 characters", "key");
		}
		return (uint)(866031377 * key[0] + 915 * (key[3] + 915 * (key[2] + 915 * key[1])));
	}

	public static void Transform(string key, Span<byte> buffer, Scheme scheme, uint constant)
	{
		if (!buffer.IsEmpty)
		{
			TransformWithSeed(DeriveSeed(key, scheme), buffer, constant);
		}
	}

	public static void TransformWithSeed(uint seed, Span<byte> buffer, uint constant)
	{
		int length = buffer.Length;
		int num = length;
		if (length >= 4)
		{
			int num2 = length >> 2;
			num = length - (num2 << 2);
			for (int i = 0; i < num2; i++)
			{
				uint num3 = 214013 * seed + constant;
				seed = 214013 * num3 + constant;
				uint num4 = (num3 & 0xFFFF0000u) + (seed >> 16);
				Span<byte> span = buffer.Slice(i << 2, 4);
				uint value = BinaryPrimitives.ReadUInt32LittleEndian(span) ^ num4;
				BinaryPrimitives.WriteUInt32LittleEndian(span, value);
			}
		}
		if (num > 0)
		{
			uint num5 = 214013 * seed + constant;
			uint num6 = 214013 * num5 + constant;
			uint value2 = (num5 & 0xFFFF0000u) + (num6 >> 16);
			Span<byte> destination = stackalloc byte[4];
			BinaryPrimitives.WriteUInt32LittleEndian(destination, value2);
			int num7 = length - num;
			for (int j = 0; j < num; j++)
			{
				buffer[num7 + j] ^= destination[j];
			}
		}
	}
}
