using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using DNF115CN.Protocol.Crypto;
using DNF115CN.Protocol.Integrity;

namespace DNF115CN.Protocol.Game;

public static class GamePacketCn115
{
	public static byte[] BuildOp2(ReadOnlySpan<byte> material, ReadOnlySpan<byte> plain, bool compressed)
	{
		if (material.Length != 334 || plain.IsEmpty || plain.Length > 8388608)
		{
			throw new ArgumentException("Invalid OP2 material or plaintext length");
		}
		byte[] array;
		if (compressed)
		{
			using MemoryStream memoryStream = new MemoryStream();
			using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
			{
				zLibStream.Write(plain);
			}
			array = memoryStream.ToArray();
		}
		else
		{
			array = plain.ToArray();
		}
		byte[] array2 = new byte[(array.Length + 15) / 16 * 16];
		array.CopyTo(array2, 0);
		byte[] array3 = new byte[array2.Length];
		new DfoRc6Cipher(material.Slice(32, 60)).EncryptBlocks(array2, array3);
		return Seal(0, 2, array3, compressed);
	}

	public static byte[] EncryptAes(ReadOnlySpan<byte> material, ReadOnlySpan<byte> plain)
	{
		if (material.Length != 334)
		{
			throw new ArgumentException("Expected 334 bytes", "material");
		}
		byte[] array = new byte[(plain.Length + 15) / 16 * 16];
		plain.CopyTo(array);
		using Aes aes = Aes.Create();
		aes.Key = material.Slice(124, 16).ToArray();
		return aes.EncryptEcb(array, PaddingMode.None);
	}

	public static byte[] DecryptAes(ReadOnlySpan<byte> material, ReadOnlySpan<byte> encrypted)
	{
		if (material.Length != 334 || encrypted.Length % 16 != 0)
		{
			throw new ArgumentException("Invalid session material or AES block length");
		}
		using Aes aes = Aes.Create();
		aes.Key = material.Slice(124, 16).ToArray();
		return aes.DecryptEcb(encrypted, PaddingMode.None);
	}

	public static byte[] Seal(byte category, ushort op, ReadOnlySpan<byte> encrypted, bool compressed = false)
	{
		byte[] array = new byte[16 + encrypted.Length];
		array[0] = category;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), op);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), (uint)array.Length);
		uint value = DfoChecksums.Crc32Dfo(0u, encrypted);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(7), value);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(11), value);
		array[15] = (compressed ? ((byte)1) : ((byte)0));
		encrypted.CopyTo(array.AsSpan(16));
		return array;
	}
}
