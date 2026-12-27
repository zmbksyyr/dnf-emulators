using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using DNF115CN.Protocol.Integrity;

namespace DNF115CN.Protocol.Game;

public static class ChannelInfoCn115
{
	public const int KeyMaterialSize = 334;

	public static byte[] BuildPlaintext(ReadOnlySpan<byte> keys, string host, uint server, uint channel, long unixSeconds, uint field5, uint field6, uint udpPort1, uint udpPort2)
	{
		if (keys.Length != 334)
		{
			throw new ArgumentException("Expected 334 bytes", "keys");
		}
		if (!IPAddress.TryParse(host, out IPAddress address) || address.AddressFamily != AddressFamily.InterNetwork)
		{
			throw new ArgumentException("Expected an IPv4 endpoint", "host");
		}
		if (unixSeconds <= 0)
		{
			throw new ArgumentOutOfRangeException("unixSeconds");
		}
		byte[] array = new byte[128];
		Encoding.ASCII.GetBytes(host).CopyTo(array, 0);
		return new ProtobufWriter().WriteVarint(2, 1uL).WriteBytes(3, keys).WriteBytes(4, Encoding.ASCII.GetBytes($"ch{channel}"))
			.WriteVarint(5, field5)
			.WriteVarint(6, field6)
			.WriteVarint(7, server)
			.WriteVarint(8, channel)
			.WriteVarint(9, 0uL)
			.WriteVarint(10, 0uL)
			.WriteVarint(11, (ulong)unixSeconds)
			.WriteBytes(12, array)
			.WriteVarint(13, udpPort1)
			.WriteVarint(14, udpPort2)
			.WriteVarint(30002, 0uL)
			.ToLengthPrefixedArray();
	}

	public static byte[] BuildPacket(ReadOnlySpan<byte> plaintext)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
		{
			zLibStream.Write(plaintext);
		}
		byte[] array = ChannelInfoCipher.Encrypt(memoryStream.ToArray());
		byte[] array2 = new byte[16 + array.Length];
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), 1);
		BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(3), (uint)array2.Length);
		uint value = DfoChecksums.Crc32Dfo(0u, array);
		BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(7), value);
		BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(11), value);
		array2[15] = 1;
		array.CopyTo(array2, 16);
		return array2;
	}
}
