using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Crypto;

public sealed class DfoBlowfishCipher
{
	private static readonly uint[] InitialP = new uint[18]
	{
		608135816u, 2242054355u, 320440878u, 57701188u, 2752067618u, 698298832u, 137296536u, 3964562569u, 1160258022u, 953160567u,
		3193202383u, 887688300u, 3232508343u, 3380367581u, 1065670069u, 3041331479u, 2450970073u, 2306472731u
	};

	private readonly uint[] _p = new uint[18];

	private readonly uint[] _s = new uint[1024];

	public int AlgoId => 7;

	public string Name => "Blowfish-DFO";

	public int BlockSize => 8;

	public int KeySize => 56;

	public DfoBlowfishCipher(ReadOnlySpan<byte> masterKey)
	{
		int length = masterKey.Length;
		if ((length < 4 || length > 56) ? true : false)
		{
			throw new ArgumentException($"DFO Blowfish needs a 4..56B key, got {masterKey.Length}B", "masterKey");
		}
		InitialP.CopyTo(_p, 0);
		TutorialCipherTables.BlowfishInitialSBoxes.CopyTo(_s, 0);
		DeriveState(masterKey);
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
			uint left = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i, 4));
			uint right = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i + 4, 4));
			EncryptBlock(ref left, ref right);
			BinaryPrimitives.WriteUInt32BigEndian(output.Slice(i, 4), left);
			BinaryPrimitives.WriteUInt32BigEndian(output.Slice(i + 4, 4), right);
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
			uint left = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i, 4));
			uint right = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(i + 4, 4));
			DecryptBlock(ref left, ref right);
			BinaryPrimitives.WriteUInt32BigEndian(output.Slice(i, 4), left);
			BinaryPrimitives.WriteUInt32BigEndian(output.Slice(i + 4, 4), right);
		}
	}

	private void DeriveState(ReadOnlySpan<byte> masterKey)
	{
		int num = Math.Min(masterKey.Length, 56);
		int num2 = 0;
		for (int i = 0; i < 18; i++)
		{
			uint num3 = 0u;
			for (int j = 0; j < 4; j++)
			{
				num3 = (num3 << 8) | masterKey[num2];
				num2 = (num2 + 1) % num;
			}
			_p[i] ^= num3;
		}
		uint left = 0u;
		uint right = 0u;
		for (int k = 0; k < 10; k += 2)
		{
			EncryptBlock(ref left, ref right);
			_p[k] = left;
			_p[k + 1] = right;
		}
		for (int l = 0; l < 4; l++)
		{
			int num4 = l * 256;
			for (int m = 0; m < 128; m += 2)
			{
				EncryptBlock(ref left, ref right);
				_s[num4 + m] = left;
				_s[num4 + m + 1] = right;
			}
		}
	}

	private uint F(uint x)
	{
		uint num = x & 0xFF;
		uint num2 = (x >> 8) & 0xFF;
		uint num3 = (x >> 16) & 0xFF;
		uint num4 = x >> 24;
		return _s[768 + num] + (_s[512 + num2] ^ (_s[num4] + _s[256 + num3]));
	}

	private void EncryptBlock(ref uint left, ref uint right)
	{
		uint num2;
		uint num;
		for (int i = 0; i < 16; i++)
		{
			left ^= _p[i];
			right ^= F(left);
			num = right;
			num2 = left;
			left = num;
			right = num2;
		}
		num2 = right;
		num = left;
		left = num2;
		right = num;
		right ^= _p[16];
		left ^= _p[17];
	}

	private void DecryptBlock(ref uint left, ref uint right)
	{
		uint num3;
		uint num2;
		for (int num = 17; num > 1; num--)
		{
			left ^= _p[num];
			right ^= F(left);
			num2 = right;
			num3 = left;
			left = num2;
			right = num3;
		}
		num3 = right;
		num2 = left;
		left = num3;
		right = num2;
		right ^= _p[1];
		left ^= _p[0];
	}
}
