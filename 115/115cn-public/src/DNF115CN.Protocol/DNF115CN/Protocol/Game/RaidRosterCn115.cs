using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class RaidRosterCn115
{
	public sealed record Retry(uint Group, uint Until, uint NativeValue);

	public sealed record Member(ushort Actor, byte[] Name, sbyte Job, byte Growth, byte Party, byte Level, byte[] NativePrefix, byte[] NativeAffiliation, byte NativeDiscarded, byte[] ExtraName, byte Native68, ushort Native6a, uint RecoveryUntil, Retry[] Retries, byte[] NativeTail);

	public sealed record Record(uint Key, byte[] Title, byte Raid, byte State, sbyte Phase, uint Native38, byte[] NativeMetadata, Member Leader, Member[] Members);

	public sealed record Auxiliary(byte Kind, byte[] Name, byte[] Description, byte[] NativeFlags, uint NativeValue);

	public sealed record Listing(Record Record, byte[] NativeSearchFields, Summary[] Members);

	public sealed record Summary(byte NativeRole, uint NativeValue);

	public static uint MakeKey(ushort local, byte server, byte channel)
	{
		if ((local == 0 || local == ushort.MaxValue) ? true : false)
		{
			throw new ArgumentOutOfRangeException("local");
		}
		return (uint)(local | (channel << 16) | (server << 24));
	}

	public static byte[] EncodeMembers(uint key, Member[] members, uint nativeFilter, Auxiliary[] auxiliary)
	{
		Validate(members);
		if (key == 0 || auxiliary.Length > 255 || auxiliary.Any((Auxiliary a) => a.Name.Length > 16 || a.Description.Length > 29 || a.NativeFlags.Length != 3))
		{
			throw new ArgumentException("Invalid CN raid auxiliary roster");
		}
		checked
		{
			using MemoryStream memoryStream = new MemoryStream();
			using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
			binaryWriter.Write(key);
			binaryWriter.Write(3u);
			binaryWriter.Write((byte)members.Length);
			foreach (Member member in members)
			{
				WriteMember(binaryWriter, member);
			}
			binaryWriter.Write(nativeFilter);
			binaryWriter.Write((byte)auxiliary.Length);
			foreach (Auxiliary auxiliary2 in auxiliary)
			{
				binaryWriter.Write(auxiliary2.Kind);
				WriteText(binaryWriter, auxiliary2.Name);
				WriteText(binaryWriter, auxiliary2.Description);
				binaryWriter.Write(auxiliary2.NativeFlags);
				binaryWriter.Write(auxiliary2.NativeValue);
			}
			return memoryStream.ToArray();
		}
	}

	public static byte[] EncodeFull(Record record)
	{
		Validate(record);
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(record.Key);
		binaryWriter.Write(0u);
		WriteRecord(binaryWriter, record);
		binaryWriter.Write(checked((byte)record.Members.Length));
		Member[] members = record.Members;
		foreach (Member member in members)
		{
			WriteMember(binaryWriter, member);
		}
		return memoryStream.ToArray();
	}

	public static byte[] EncodeRecord(Record record)
	{
		Validate(record);
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(record.Key);
		binaryWriter.Write(2u);
		WriteRecord(binaryWriter, record);
		return memoryStream.ToArray();
	}

	public static byte[] EncodeInspection(byte mode, Record record)
	{
		Validate(record);
		if (mode > 2)
		{
			throw new ArgumentOutOfRangeException("mode");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write(mode);
		binaryWriter.Write(record.Key);
		if (mode != 1)
		{
			WriteRecord(binaryWriter, record);
		}
		if (mode != 0)
		{
			binaryWriter.Write(checked((byte)record.Members.Length));
			Member[] members = record.Members;
			foreach (Member member in members)
			{
				WriteMember(binaryWriter, member);
			}
			binaryWriter.Write((byte)0);
		}
		return memoryStream.ToArray();
	}

	public static byte[] EncodeSearch(uint total, uint offset, Listing[] page)
	{
		if (offset > total || page.Length > 30 || (ulong)((long)offset + (long)(uint)page.Length) > (ulong)total || page.Select((Listing e) => e.Record.Key).Distinct().Count() != page.Length)
		{
			throw new ArgumentException("Invalid raid directory page");
		}
		checked
		{
			using MemoryStream memoryStream = new MemoryStream();
			using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
			binaryWriter.Write(total);
			binaryWriter.Write(offset);
			binaryWriter.Write((uint)page.Length);
			foreach (Listing listing in page)
			{
				Validate(listing.Record);
				if (listing.NativeSearchFields.Length != 3 || listing.Members.Length != listing.Record.Members.Length)
				{
					throw new ArgumentException("Invalid raid directory summary");
				}
				WriteRecord(binaryWriter, listing.Record, listing.NativeSearchFields);
				binaryWriter.Write((byte)listing.Members.Length);
				Summary[] members = listing.Members;
				foreach (Summary summary in members)
				{
					binaryWriter.Write(summary.NativeRole);
					binaryWriter.Write(summary.NativeValue);
				}
			}
			return memoryStream.ToArray();
		}
	}

	private static void WriteRecord(BinaryWriter writer, Record record, byte[]? searchFields = null)
	{
		writer.Write(record.Key);
		WriteText(writer, record.Title);
		writer.Write(record.Raid);
		writer.Write(record.State);
		writer.Write(record.Phase);
		writer.Write(record.Native38);
		writer.Write(record.NativeMetadata.AsSpan(0, 21));
		if (searchFields != null)
		{
			writer.Write(searchFields);
		}
		writer.Write(record.NativeMetadata.AsSpan(21));
		WriteMember(writer, record.Leader);
	}

	private static void Validate(Record record)
	{
		Validate(record.Leader);
		Validate(record.Members);
		if (record.Key == 0 || record.Title.Length > 255 || record.NativeMetadata.Length != 26 || !record.Members.Any((Member m) => m.Actor == record.Leader.Actor && ((ReadOnlySpan<byte>)EncodeMember(m).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)EncodeMember(record.Leader))))
		{
			throw new ArgumentException("Invalid CN raid record or leader identity");
		}
	}

	public static byte[] EncodeMember(Member member)
	{
		Validate(member);
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter writer = new BinaryWriter(memoryStream);
		WriteMember(writer, member);
		return memoryStream.ToArray();
	}

	private static void Validate(IReadOnlyList<Member> members)
	{
		int count = members.Count;
		bool flag = ((count < 1 || count > 64) ? true : false);
		if (flag || members.Select((Member m) => m.Actor).Distinct().Count() != members.Count)
		{
			throw new ArgumentException("Invalid raid roster or formation");
		}
		foreach (Member member in members)
		{
			Validate(member);
		}
	}

	private static void Validate(Member member)
	{
		ushort actor = member.Actor;
		bool flag = ((actor == 0 || actor == ushort.MaxValue) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			int num = member.Name.Length;
			bool flag3 = ((num < 1 || num > 30) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || ((ReadOnlySpan<byte>)member.Name).Contains((byte)0) || member.ExtraName.Length > 32 || member.NativePrefix.Length != 8 || member.NativeAffiliation.Length != 10 || member.NativeTail.Length != 45 || member.Retries.Length > 64 || member.Retries.Select((Retry r) => r.Group).Distinct().Count() != member.Retries.Length)
		{
			throw new ArgumentException("Invalid CN raid member extent");
		}
	}

	private static void WriteText(BinaryWriter writer, byte[] text)
	{
		writer.Write(checked((uint)text.Length));
		writer.Write(text);
	}

	private static void WriteMember(BinaryWriter writer, Member member)
	{
		writer.Write(member.Actor);
		writer.Write(member.NativePrefix[0]);
		WriteText(writer, member.Name);
		writer.Write(member.Job);
		writer.Write(member.Growth);
		writer.Write(member.Party);
		writer.Write(member.NativePrefix[1]);
		writer.Write(member.NativePrefix.AsSpan(2, 6));
		writer.Write(member.Level);
		writer.Write(member.NativeAffiliation);
		writer.Write(member.NativeDiscarded);
		WriteText(writer, member.ExtraName);
		writer.Write(member.Native68);
		writer.Write(member.Native6a);
		writer.Write(member.RecoveryUntil);
		writer.Write(checked((uint)member.Retries.Length));
		Retry[] retries = member.Retries;
		foreach (Retry retry in retries)
		{
			writer.Write(retry.Group);
			writer.Write(retry.Until);
			writer.Write(retry.NativeValue);
		}
		writer.Write(member.NativeTail);
	}
}
