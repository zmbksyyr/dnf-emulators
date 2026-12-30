using System;

namespace DNF115CN.Protocol.Integrity;

public static class DfoChecksums
{
	private const uint KoopmanPolynomial = 1303941417u;

	private static readonly uint[] KoopmanTable = BuildTable(1303941417u);

	public static uint Crc32Dfo(uint init, ReadOnlySpan<byte> data)
	{
		uint num = ~init;
		ReadOnlySpan<byte> readOnlySpan = data;
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			byte b = readOnlySpan[i];
			num = KoopmanTable[(num ^ b) & 0xFF] ^ (num >> 8);
		}
		return ~num;
	}

	public static uint MakeChecksumToOneByte(uint crc)
	{
		byte num = (byte)crc;
		byte b = (byte)(crc >> 8);
		byte b2 = (byte)(crc >> 16);
		byte b3 = (byte)(crc >> 24);
		byte b4 = (byte)(num ^ b ^ b2 ^ b3 ^ 0x18);
		return (crc & 0xFFFFFF00u) | b4;
	}

	public static uint Crc32N(ReadOnlySpan<byte> data)
	{
		return MakeChecksumToOneByte(Crc32Dfo(0u, data));
	}

	public static uint SuperFastHash(ReadOnlySpan<byte> data)
	{
		if (data.IsEmpty)
		{
			return 0u;
		}
		uint num = (uint)data.Length;
		int num2 = data.Length & 3;
		int num3 = data.Length >> 2;
		int num4 = 0;
		for (int i = 0; i < num3; i++)
		{
			num += (uint)(data[num4] | (data[num4 + 1] << 8));
			uint num5 = (uint)((data[num4 + 2] | (data[num4 + 3] << 8)) << 11) ^ num;
			num = (num << 16) ^ num5;
			num += num >> 11;
			num4 += 4;
		}
		switch (num2)
		{
		case 3:
			num += (uint)(data[num4] | (data[num4 + 1] << 8));
			num ^= num << 16;
			num ^= (uint)(data[num4 + 2] << 18);
			num += num >> 11;
			break;
		case 2:
			num += (uint)(data[num4] | (data[num4 + 1] << 8));
			num ^= num << 11;
			num += num >> 17;
			break;
		case 1:
			num += data[num4];
			num ^= num << 10;
			num += num >> 1;
			break;
		}
		num ^= num << 3;
		num += num >> 5;
		num ^= num << 4;
		num += num >> 17;
		num ^= num << 25;
		return num + (num >> 6);
	}

	public static byte MakeHash(ReadOnlySpan<byte> data, byte keyByte)
	{
		uint num = SuperFastHash(data);
		return (byte)((byte)(num ^ (num >> 8) ^ (num >> 16) ^ (num >> 24)) ^ keyByte);
	}

	private static uint[] BuildTable(uint polynomial)
	{
		uint[] array = new uint[256];
		for (int i = 0; i < 256; i++)
		{
			uint num = (uint)i;
			for (int j = 0; j < 8; j++)
			{
				num = (num >> 1) ^ (((num & 1) != 0) ? polynomial : 0);
			}
			array[i] = num;
		}
		return array;
	}
}
