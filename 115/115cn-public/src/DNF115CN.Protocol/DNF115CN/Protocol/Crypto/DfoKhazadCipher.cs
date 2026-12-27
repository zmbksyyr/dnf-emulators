using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Crypto;

public sealed class DfoKhazadCipher
{
	private static readonly ulong[] RoundConstants = new ulong[9] { 13426408565767393869uL, 5813177072391199308uL, 16921598099679435686uL, 16017237453504165884uL, 16401706991639806318uL, 11946760726941774082uL, 14754950254187240029uL, 6907534250037898332uL, 17809203173758168974uL };

	private static readonly ulong[][] T = LoadTables();

	private static readonly ulong[] TSBox = T[0];

	private readonly ulong[] _forwardKeys;

	private readonly ulong[] _inverseKeys;

	public int AlgoId => 11;

	public string Name => "Khazad-like";

	public int BlockSize => 8;

	public int KeySize => 16;

	public DfoKhazadCipher(ReadOnlySpan<byte> masterKey)
	{
		if (masterKey.Length != 16)
		{
			throw new ArgumentException($"DFO Khazad needs a 16B key, got {masterKey.Length}B", "masterKey");
		}
		(_forwardKeys, _inverseKeys) = KeySchedule(masterKey);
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

	private static ulong[][] LoadTables()
	{
		using Stream stream = typeof(DfoKhazadCipher).Assembly.GetManifestResourceStream("DNF115CN.KhazadTables") ?? throw new InvalidDataException("Missing algorithm tables");
		byte[] array = new byte[16384];
		stream.ReadExactly(array);
		int[] array2 = new int[8] { 0, 7, 6, 5, 4, 3, 2, 1 };
		ulong[][] array3 = new ulong[8][];
		for (int i = 0; i < 8; i++)
		{
			array3[i] = new ulong[256];
			for (int j = 0; j < 256; j++)
			{
				array3[i][j] = BinaryPrimitives.ReadUInt64LittleEndian(array.AsSpan(array2[i] * 2048 + j * 8));
			}
		}
		return array3;
	}

	public void EncryptBlocks(ReadOnlySpan<byte> input, Span<byte> output)
	{
		ProcessBlocks(input, output, _forwardKeys);
	}

	public void DecryptBlocks(ReadOnlySpan<byte> input, Span<byte> output)
	{
		ProcessBlocks(input, output, _inverseKeys);
	}

	private void ProcessBlocks(ReadOnlySpan<byte> input, Span<byte> output, ulong[] roundKeys)
	{
		if (input.Length % 8 != 0 || input.Length != output.Length)
		{
			throw new ArgumentException("Invalid block spans");
		}
		for (int i = 0; i < input.Length; i += 8)
		{
			ulong num = BinaryPrimitives.ReadUInt64BigEndian(input.Slice(i, 8)) ^ roundKeys[0];
			for (int j = 1; j < 8; j++)
			{
				num = roundKeys[j] ^ TMix(num);
			}
			ulong num2 = roundKeys[8];
			for (int k = 0; k < 8; k++)
			{
				num2 ^= T[k][(num >> k * 8) & 0xFF] & (ulong)(255L << k * 8);
			}
			BinaryPrimitives.WriteUInt64BigEndian(output.Slice(i, 8), num2);
		}
	}

	private static (ulong[] Forward, ulong[] Inverse) KeySchedule(ReadOnlySpan<byte> masterKey)
	{
		ulong num = BinaryPrimitives.ReadUInt64BigEndian(masterKey.Slice(8, 8));
		ulong num2 = BinaryPrimitives.ReadUInt64BigEndian(masterKey.Slice(0, 8));
		ulong[] array = new ulong[9];
		ulong num3 = num;
		ulong num4 = num2;
		for (int i = 0; i < 9; i++)
		{
			ulong num5 = (array[i] = num4 ^ TMix(num3) ^ RoundConstants[i]);
			num4 = num3;
			num3 = num5;
		}
		ulong[] array2 = new ulong[9]
		{
			array[8],
			0uL,
			0uL,
			0uL,
			0uL,
			0uL,
			0uL,
			0uL,
			0uL
		};
		for (int j = 1; j < 8; j++)
		{
			array2[j] = TCompose(array[8 - j]);
		}
		array2[8] = array[0];
		return (Forward: array, Inverse: array2);
	}

	private static ulong TMix(ulong value)
	{
		ulong num = 0uL;
		for (int i = 0; i < 8; i++)
		{
			num ^= T[i][(value >> i * 8) & 0xFF];
		}
		return num;
	}

	private static ulong TCompose(ulong value)
	{
		ulong num = 0uL;
		for (int i = 0; i < 8; i++)
		{
			ulong num2 = TSBox[(value >> i * 8) & 0xFF] & 0xFF;
			num ^= T[i][num2];
		}
		return num;
	}
}
