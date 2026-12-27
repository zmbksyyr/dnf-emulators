using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Crypto;

public sealed class DfoMisty1Cipher
{
	private static readonly ushort[] ScheduleConstants = new ushort[8] { 291, 17767, 35243, 52719, 65244, 47768, 30292, 12816 };

	private readonly uint[] _subKeys = new uint[64];

	private readonly uint[] _s7 = TutorialCipherTables.Misty1S7;

	private readonly uint[] _s9 = TutorialCipherTables.Misty1S9;

	public int AlgoId => 6;

	public string Name => "MISTY1-DFO";

	public int BlockSize => 8;

	public int KeySize => 16;

	public DfoMisty1Cipher(ReadOnlySpan<byte> masterKey)
	{
		if (masterKey.Length != 16)
		{
			throw new ArgumentException($"DFO MISTY1 needs a 16B key, got {masterKey.Length}B", "masterKey");
		}
		KeySchedule(masterKey);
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
			throw new ArgumentException("Expected complete 8-byte blocks");
		}
		for (int i = 0; i < input.Length; i += 8)
		{
			uint num = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i, 4));
			uint num2 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i + 4, 4));
			for (int j = 0; j < 8; j += 2)
			{
				int num3 = 1 + j;
				uint value = MixFl(num, _subKeys[num3 - 1], _subKeys[num3 + 7]);
				num2 ^= Fi(value, j);
				uint value2 = Fi(num2, j + 1);
				num ^= MixFl(value2, _subKeys[num3], _subKeys[num3 + 8]);
			}
			BinaryPrimitives.WriteUInt32BigEndian(output.Slice(i, 4), num);
			BinaryPrimitives.WriteUInt32BigEndian(output.Slice(i + 4, 4), num2);
		}
	}

	public void DecryptBlocks(ReadOnlySpan<byte> input, Span<byte> output)
	{
		if (input.Length % 8 != 0 || output.Length != input.Length)
		{
			throw new ArgumentException("Expected complete 8-byte blocks");
		}
		for (int i = 0; i < input.Length; i += 8)
		{
			uint num = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i, 4));
			uint num2 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i + 4, 4));
			for (int num3 = 6; num3 >= 0; num3 -= 2)
			{
				uint value = Fi(num2, num3 + 1);
				num ^= MixFl(value, _subKeys[num3 + 1], _subKeys[num3 + 9]);
				uint value2 = MixFl(num, _subKeys[num3], _subKeys[num3 + 8]);
				num2 ^= Fi(value2, num3);
			}
			BinaryPrimitives.WriteUInt32BigEndian(output.Slice(i, 4), num);
			BinaryPrimitives.WriteUInt32BigEndian(output.Slice(i + 4, 4), num2);
		}
	}

	private void KeySchedule(ReadOnlySpan<byte> masterKey)
	{
		ushort[] array = new ushort[8];
		for (int i = 0; i < 8; i++)
		{
			array[i] = BinaryPrimitives.ReadUInt16BigEndian(masterKey.Slice(i * 2, 2));
		}
		ushort[] array2 = new ushort[8];
		for (int j = 0; j < 8; j++)
		{
			array2[j] = (ushort)(array[j] ^ ScheduleConstants[j]);
		}
		for (int k = 0; k < 8; k++)
		{
			_subKeys[k] = Rol16(array[k & 7], 1);
			_subKeys[8 + k] = array2[(k + 2) & 7];
			_subKeys[16 + k] = Rol16(array[(k + 1) & 7], 5);
			_subKeys[24 + k] = Rol16(array[(k + 5) & 7], 8);
			_subKeys[32 + k] = Rol16(array[(k + 6) & 7], 13);
			_subKeys[40 + k] = array2[(k + 4) & 7];
			_subKeys[48 + k] = array2[(k + 3) & 7];
			_subKeys[56 + k] = array2[(k + 7) & 7];
		}
	}

	private static uint MixFl(uint value, uint andKey, uint orKey)
	{
		uint num = (value >> 16) & 0xFFFF;
		uint num2 = value & 0xFFFF;
		uint value2 = num & (andKey & 0xFFFF);
		uint num3 = num2 ^ Rol16Value(value2);
		uint num4 = orKey | num3;
		return (((num ^ Rol16Value(num4 & 0xFFFF)) & 0xFFFF) << 16) | (num3 & 0xFFFF);
	}

	private uint Fi(uint value, int keyBase)
	{
		uint num = value & 0xFFFF;
		uint num2 = FiStage((_subKeys[keyBase + 16] ^ ((value >> 16) & 0xFFFF)) & 0xFFFF, _subKeys[keyBase + 40]);
		uint num3 = num ^ num2;
		uint num4 = FiStage((_subKeys[keyBase + 24] ^ num) & 0xFFFF, _subKeys[keyBase + 48]);
		uint num5 = num3 ^ num4;
		uint num6 = FiStage((_subKeys[keyBase + 32] ^ num3) & 0xFFFF, _subKeys[keyBase + 56]);
		uint num7 = num5 ^ num6;
		return (num5 << 16) + num7;
	}

	private uint FiStage(uint input, uint roundKey)
	{
		uint num = _s9[(input >> 7) & 0x1FF];
		uint num2 = (input & 0x7F) ^ num;
		uint num3 = (num2 & 0x7F) ^ _s7[input & 0x7F] ^ (roundKey >> 9);
		uint num4 = num3 ^ _s9[(num2 ^ (roundKey & 0x1FF)) & 0x1FF];
		uint num5 = ((num4 & 0x7F) ^ _s7[num3]) << 9;
		return num4 + num5;
	}

	private static uint Rol16(ushort value, int count)
	{
		count &= 0xF;
		if (count != 0)
		{
			return (uint)(((value << count) | (value >> 16 - count)) & 0xFFFF);
		}
		return value;
	}

	private static uint Rol16Value(uint value)
	{
		return ((value << 1) | (value >> 15)) & 0xFFFF;
	}
}
