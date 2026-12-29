using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DNF115CN.Protocol.Channel;

public static class ChannelDirectoryBuilder
{
	public const int RecordSize = 48;

	public const int Cn115RecordSize = 64;

	public const int Cn115HostWidth = 32;

	public static byte[] BuildCn115(IReadOnlyList<ChannelServer> servers)
	{
		if (servers.Count == 0)
		{
			throw new ArgumentException("频道目录为空", "servers");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((uint)servers.Count);
		foreach (ChannelServer server in servers)
		{
			binaryWriter.Write((uint)server.ServerId);
			binaryWriter.Write((uint)server.Channels.Count);
			foreach (ChannelEndpoint channel in server.Channels)
			{
				string value = (channel.WireName.StartsWith('#') ? channel.WireName : ("#" + channel.WireName));
				binaryWriter.Write(FixedAscii(value, 20));
				// Captured CN 1.0.9 response: capacity, then current population.
				binaryWriter.Write((uint)channel.MaxUsers);
				binaryWriter.Write((uint)channel.CurrentUsers);
				binaryWriter.Write(FixedAscii(channel.Host, 32, 31));
				binaryWriter.Write((uint)channel.Port);
			}
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildUs110(IReadOnlyList<ChannelServer> servers)
	{
		return BuildUs110(servers, null);
	}

	public static byte[] BuildUs110(IReadOnlyList<ChannelServer> servers, byte[]? serverNameField)
	{
		if (servers.Count == 0)
		{
			throw new ArgumentException("频道目录为空", "servers");
		}
		if (serverNameField != null && serverNameField.Length != 20)
		{
			throw new ArgumentException($"服务器名域必须是 20 字节，实际 {serverNameField.Length}", "serverNameField");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((uint)servers.Count);
		foreach (ChannelServer server in servers)
		{
			binaryWriter.Write(serverNameField ?? FixedAscii(server.WireName, 20));
			binaryWriter.Write((uint)server.Channels.Count);
			foreach (ChannelEndpoint channel in server.Channels)
			{
				WriteRecord(binaryWriter, channel, channel.WireName);
			}
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildCn90(ChannelServer server)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(1u);
		binaryWriter.Write((uint)server.ServerId);
		binaryWriter.Write((uint)server.Channels.Count);
		foreach (ChannelEndpoint channel in server.Channels)
		{
			string name = (channel.WireName.StartsWith('#') ? channel.WireName : ("#" + channel.WireName));
			WriteRecord(binaryWriter, channel, name);
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildBare(ChannelServer server)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((uint)server.Channels.Count);
		foreach (ChannelEndpoint channel in server.Channels)
		{
			string name = (channel.WireName.StartsWith('#') ? channel.WireName : ("#" + channel.WireName));
			WriteRecord(binaryWriter, channel, name);
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildCn90Update(ChannelEndpoint ch)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(0u);
		binaryWriter.Write(FixedAscii(ch.Host, 16));
		binaryWriter.Write(ch.Port);
		binaryWriter.Write(ch.MaxUsers);
		binaryWriter.Write(ch.CurrentUsers);
		return memoryStream.ToArray();
	}

	private static void WriteRecord(BinaryWriter w, ChannelEndpoint ch, string name)
	{
		w.Write(FixedAscii(name, 20));
		// Dynamic CN 56.0.21.0 evidence: the 48-byte bare layout reads
		// capacity first, then live population. Reversing these fields makes
		// an empty 0/600 directory appear as a full 600/0 directory.
		w.Write((uint)ch.MaxUsers);
		w.Write((uint)ch.CurrentUsers);
		w.Write(FixedAscii(ch.Host, 16, 15));
		w.Write((uint)ch.Port);
	}

	public static byte[] FixedAscii(string value, int width, int? maxLength = null)
	{
		byte[] bytes = Encoding.ASCII.GetBytes(value);
		int num = maxLength ?? width;
		if (bytes.Length > num)
		{
			throw new ArgumentException($"'{value}' 超过 {num} 字节");
		}
		byte[] array = new byte[width];
		bytes.CopyTo(array, 0);
		return array;
	}
}
