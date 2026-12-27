using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace DNF115CN.Protocol.Game;

public static class GuildIdentityCn115
{
	public sealed record Entry(uint GuildId, byte[] NameBytes, uint Mark, byte Rank, ushort Emblem = 0);

	public const int GuildIdOffset = 26;

	public const int NameLengthBaseOffset = 46;

	public const int RankBaseOffset = 61;

	public const int MaxNameBytes = 63;

	private static readonly Encoding Gbk = InitializeGbk();

	private static Encoding InitializeGbk()
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		return Encoding.GetEncoding(936);
	}

	public static byte[] EncodeNameGbk(string? name)
	{
		if (string.IsNullOrEmpty(name))
		{
			return Array.Empty<byte>();
		}
		string text = name.Replace("\0", string.Empty, StringComparison.Ordinal);
		if (text.Length == 0)
		{
			return Array.Empty<byte>();
		}
		byte[] bytes = Gbk.GetBytes(text);
		if (bytes.Length <= 63)
		{
			return bytes;
		}
		for (int num = text.Length; num > 0; num--)
		{
			byte[] bytes2 = Gbk.GetBytes(text.Substring(0, num));
			if (bytes2.Length <= 63)
			{
				return bytes2;
			}
		}
		return Array.Empty<byte>();
	}

	public static Entry Read(ReadOnlySpan<byte> tail)
	{
		int num = CreatureWorldCn115.Read(tail).Name.Length;
		uint guildId = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(26));
		int num2 = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(46 + num)));
		byte[] nameBytes = ((num2 == 0) ? Array.Empty<byte>() : tail.Slice(50 + num, num2).ToArray());
		uint mark = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(50 + num + num2));
		ushort emblem = BinaryPrimitives.ReadUInt16LittleEndian(tail.Slice(54 + num + num2));
		byte rank = tail[61 + num + num2];
		return new Entry(guildId, nameBytes, mark, rank, emblem);
	}

	public static byte[] Apply(ReadOnlySpan<byte> tail, uint guildId, string? name, uint mark, byte rank, ushort emblem = 0)
	{
		return Apply(tail, guildId, (guildId == 0) ? ReadOnlySpan<byte>.Empty : ((ReadOnlySpan<byte>)EncodeNameGbk(name)), mark, rank, emblem);
	}

	public static byte[] Apply(ReadOnlySpan<byte> tail, uint guildId, ReadOnlySpan<byte> nameBytes, uint mark, byte rank, ushort emblem = 0)
	{
		CreatureWorldCn115.Entry entry = CreatureWorldCn115.Read(tail);
		Entry entry2 = Read(tail);
		if (tail[8] != 0)
		{
			throw new InvalidDataException("Unsupported variable mode0 prefix");
		}
		if (guildId == 0)
		{
			nameBytes = ReadOnlySpan<byte>.Empty;
			mark = 0u;
			rank = 0;
			emblem = 0;
		}
		else
		{
			if (nameBytes.Length > 63 || nameBytes.IndexOf((byte)0) >= 0)
			{
				throw new ArgumentException("Invalid guild name in mode0 entity tail", "nameBytes");
			}
			rank = (byte)Math.Clamp((int)rank, 1, 5);
		}
		int num = entry.Name.Length;
		int num2 = entry2.NameBytes.Length;
		int length = nameBytes.Length;
		byte[] array = new byte[tail.Length - num2 + length];
		tail.Slice(0, 46 + num).CopyTo(array);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(26), guildId);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(46 + num), length);
		if (length > 0)
		{
			nameBytes.CopyTo(array.AsSpan(50 + num));
		}
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(50 + num + length), mark);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(54 + num + length), emblem);
		tail.Slice(56 + num + num2).CopyTo(array.AsSpan(56 + num + length));
		array[61 + num + length] = rank;
		return array;
	}
}
