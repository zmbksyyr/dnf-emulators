using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Crypto;

public sealed class DfoRijndael12Cipher
{
	private const int Rounds = 12;

	private const int SubKeyCount = 52;

	private static readonly uint[] T0 = Rijndael12Tables.Algo9T0;

	private static readonly uint[] T1 = Rijndael12Tables.Algo9T1;

	private static readonly uint[] T2 = Rijndael12Tables.Algo9T2;

	private static readonly uint[] T3 = Rijndael12Tables.Algo9T3;

	private static readonly uint[] Tbl5 = Rijndael12Tables.Algo9Tbl5;

	private static readonly uint[] SBoxWords = Rijndael12Tables.Algo9SBoxWords;

	private static readonly byte[] SBox = Rijndael12Tables.Algo9SBox;

	private static readonly uint[] Rcon = Rijndael12Tables.Algo9Rcon;

	private readonly uint[] _forwardSubKeys;

	private readonly uint[] _inverseSubKeys;

	public int AlgoId => 9;

	public string Name => "DFO-Rijndael12";

	public int BlockSize => 16;

	public int KeySize => 16;

	public DfoRijndael12Cipher(ReadOnlySpan<byte> masterKey)
	{
		if (masterKey.Length != 16)
		{
			throw new ArgumentException($"DFO Rijndael-12 needs a 16B key, got {masterKey.Length}B", "masterKey");
		}
		(_forwardSubKeys, _inverseSubKeys) = KeySchedule(masterKey);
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
		ProcessBlocks(input, output, _forwardSubKeys);
	}

	public void DecryptBlocks(ReadOnlySpan<byte> input, Span<byte> output)
	{
		ProcessBlocks(input, output, _inverseSubKeys);
	}

	private void ProcessBlocks(ReadOnlySpan<byte> input, Span<byte> output, uint[] subKeys)
	{
		if (input.Length % 16 != 0 || output.Length != input.Length)
		{
			throw new ArgumentException("Invalid block spans");
		}
		Span<byte> destination = stackalloc byte[16];
		Span<byte> span = stackalloc byte[16];
		for (int i = 0; i < input.Length; i += 16)
		{
			ReadOnlySpan<byte> readOnlySpan = input.Slice(i, 16);
			for (int j = 0; j < 4; j++)
			{
				uint value = BinaryPrimitives.ReadUInt32BigEndian(readOnlySpan.Slice(j * 4, 4)) ^ subKeys[j];
				BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(j * 4, 4), value);
			}
			for (int k = 1; k < 12; k++)
			{
				for (int l = 0; l < 4; l++)
				{
					int num = 3 - l;
					uint value2 = subKeys[4 * k + l] ^ T0[destination[num]] ^ T1[destination[4 + num]] ^ T2[destination[8 + num]] ^ T3[destination[12 + num]];
					BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(l * 4, 4), value2);
				}
				span.CopyTo(destination);
			}
			int num2 = 48;
			Span<byte> span2 = output.Slice(i, 16);
			for (int m = 0; m < 4; m++)
			{
				int num3 = 3 - m;
				uint value3 = subKeys[num2 + m] ^ (T0[destination[num3]] & 0xFF000000u) ^ (T1[destination[4 + num3]] & 0xFF0000) ^ (T2[destination[8 + num3]] & 0xFF00) ^ (T3[destination[12 + num3]] & 0xFF);
				BinaryPrimitives.WriteUInt32BigEndian(span2.Slice(m * 4, 4), value3);
			}
		}
	}

	private static (uint[] Forward, uint[] Inverse) KeySchedule(ReadOnlySpan<byte> masterKey)
	{
		byte[] array = new byte[16];
		for (int i = 0; i < 4; i++)
		{
			uint value = BinaryPrimitives.ReadUInt32BigEndian(masterKey.Slice(i * 4, 4));
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(i * 4, 4), value);
		}
		uint[] array2 = new uint[52];
		for (int j = 0; j <= 12; j++)
		{
			RoundKeyFromWorkingState(array).CopyTo(array2, j * 4);
			if (j < 12)
			{
				array = AdvanceWorkingState(array, Rcon[j]);
			}
		}
		uint[] array3 = new uint[52];
		for (int k = 0; k < 4; k++)
		{
			array3[k] = array2[48 + k];
			array3[48 + k] = array2[k];
		}
		for (int l = 1; l < 12; l++)
		{
			for (int m = 0; m < 4; m++)
			{
				array3[4 * l + m] = InverseTransform(array2[4 * (12 - l) + m]);
			}
		}
		return (Forward: array2, Inverse: array3);
	}

	private static uint[] RoundKeyFromWorkingState(byte[] working)
	{
		uint num = SBoxWords[working[15]];
		uint num2 = SBoxWords[working[14]];
		uint num3 = SBoxWords[working[13]];
		uint num4 = SBoxWords[working[12]];
		for (int num5 = 2; num5 >= 0; num5--)
		{
			num = ScheduleMix(num, working[4 * num5 + 3]);
			num2 = ScheduleMix(num2, working[4 * num5 + 2]);
			num3 = ScheduleMix(num3, working[4 * num5 + 1]);
			num4 = ScheduleMix(num4, working[4 * num5]);
		}
		return new uint[4] { num, num2, num3, num4 };
	}

	private static uint ScheduleMix(uint previousLane, byte sBoxIndex)
	{
		return ((Tbl5[previousLane & 0xFF] & 0xFF) | (Tbl5[(previousLane >> 8) & 0xFF] & 0xFF00) | (Tbl5[(previousLane >> 16) & 0xFF] & 0xFF0000) | (Tbl5[(previousLane >> 24) & 0xFF] & 0xFF000000u)) ^ SBoxWords[sBoxIndex];
	}

	private static byte[] AdvanceWorkingState(byte[] working, uint rconWord)
	{
		byte[] array = new byte[16];
		for (int i = 0; i < 4; i++)
		{
			byte b = working[4 * i + 3];
			byte b2 = working[4 * ((i + 3) % 4) + 2];
			byte b3 = working[4 * ((i + 2) % 4) + 1];
			byte b4 = working[4 * ((i + 1) % 4)];
			uint num = T0[b] ^ T1[b2] ^ T2[b3] ^ T3[b4];
			if (i == 0)
			{
				num ^= rconWord;
			}
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(i * 4, 4), num);
		}
		return array;
	}

	private static uint InverseTransform(uint word)
	{
		return T0[SBox[(word >> 24) & 0xFF]] ^ T1[SBox[(word >> 16) & 0xFF]] ^ T2[SBox[(word >> 8) & 0xFF]] ^ T3[SBox[word & 0xFF]];
	}
}
