using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class MichaelaWorldCn115
{
	public sealed record Layout(int RecordBytes, int? FixedCount, uint ReaderRva);

	public sealed record Snapshot(byte[][] Records, int ConsumedBytes);

	public sealed record Location(int Index, int Dungeon, int NativeState, long Cell12, int Cell20, byte Cell24)
	{
		public byte[] Encode()
		{
			byte[] array = new byte[25];
			BinaryPrimitives.WriteInt32LittleEndian(array, Index);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), Dungeon);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), NativeState);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(12), Cell12);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(20), Cell20);
			array[24] = Cell24;
			return array;
		}

		public static Location Decode(ReadOnlySpan<byte> data)
		{
			if (data.Length != 25)
			{
				throw Bad("Wrong location width");
			}
			return new Location(BinaryPrimitives.ReadInt32LittleEndian(data), BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4)), BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8)), BinaryPrimitives.ReadInt64LittleEndian(data.Slice(12)), BinaryPrimitives.ReadInt32LittleEndian(data.Slice(20)), data[24]);
		}
	}

	public sealed record Record2944(
		int ResourceLocationIndex,
		int RuntimeInstanceId,
		int Cell8 = 4,
		long DeadlineUnixSeconds = 0,
		int TotalDurationSeconds = 0,
		byte Cell24 = 0)
	{
		public byte[] Encode() =>
			new Location(ResourceLocationIndex, RuntimeInstanceId, Cell8, DeadlineUnixSeconds, TotalDurationSeconds, Cell24).Encode();

		public static Record2944 Decode(ReadOnlySpan<byte> data)
		{
			Location loc = Location.Decode(data);
			return new Record2944(loc.Index, loc.Dungeon, loc.NativeState, loc.Cell12, loc.Cell20, loc.Cell24);
		}
	}

	public sealed record RuntimeObject2945(
		int InstanceId,
		int Operation,
		int ResourceObjectIndex,
		int ResourceLocationIndex,
		int FaceImageIndex,
		int NativeState)
	{
		public byte[] Encode()
		{
			byte[] row = new byte[24];
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(0), InstanceId);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(4), Operation);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(8), ResourceObjectIndex);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(12), ResourceLocationIndex);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(16), FaceImageIndex);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(20), NativeState);
			return row;
		}

		public static RuntimeObject2945 Decode(ReadOnlySpan<byte> data)
		{
			if (data.Length != 24) throw Bad("Wrong runtime object width");
			return new RuntimeObject2945(
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0)),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4)),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8)),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(12)),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(16)),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(20)));
		}
	}

	public sealed record ObjectGauge2946(
		int ResourceObjectIndex,
		long StaticHp,
		long NativeHp12,
		long NativeContribution20 = 0,
		long Party1Contribution = 0,
		long Party2Contribution = 0,
		long Party3Contribution = 0,
		sbyte NativeHpLockIndex = -1,
		int GroggyVal = 0,
		uint GroggyType = 0,
		bool NativeObjectLocked = false)
	{
		public byte[] Encode()
		{
			byte[] row = new byte[94];
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(0), ResourceObjectIndex);
			BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(4), StaticHp);
			BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(12), NativeHp12);
			BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(20), NativeContribution20);
			BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(28), Party1Contribution);
			BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(36), Party2Contribution);
			BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(44), Party3Contribution);
			// Tail[42] starts at offset 52 (0x34): tail[32] (+84 / 0x54) = sbyte HpLockIndex (default -1),
			// tail[33..36] (+85) = groggyVal, tail[37..40] (+89) = groggyType, tail[41] (+93 / 0x5D) = locked.
			row[84] = unchecked((byte)NativeHpLockIndex);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(85), GroggyVal);
			BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(89), GroggyType);
			row[93] = NativeObjectLocked ? (byte)1 : (byte)0;
			return row;
		}

		public static ObjectGauge2946 Decode(ReadOnlySpan<byte> data)
		{
			if (data.Length != 94) throw Bad("Wrong object gauge width");
			return new ObjectGauge2946(
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0)),
				BinaryPrimitives.ReadInt64LittleEndian(data.Slice(4)),
				BinaryPrimitives.ReadInt64LittleEndian(data.Slice(12)),
				BinaryPrimitives.ReadInt64LittleEndian(data.Slice(20)),
				BinaryPrimitives.ReadInt64LittleEndian(data.Slice(28)),
				BinaryPrimitives.ReadInt64LittleEndian(data.Slice(36)),
				BinaryPrimitives.ReadInt64LittleEndian(data.Slice(44)),
				unchecked((sbyte)data[84]),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(85)),
				BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(89)),
				data[93] != 0);
		}
	}

	public sealed record ObjectBuffs2947(
		int ResourceObjectIndex,
		int Slot0Type = 13,
		byte Slot0Count = 0,
		int Slot1Type = 13,
		byte Slot1Count = 0,
		int Slot2Type = 13,
		byte Slot2Count = 0,
		byte NativeCell19 = 0,
		int NativeCell20 = 0,
		byte NativeCell24 = 0)
	{
		public byte[] Encode()
		{
			byte[] row = new byte[25];
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(0), ResourceObjectIndex);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(4), Slot0Type);
			row[8] = Slot0Count;
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(9), Slot1Type);
			row[13] = Slot1Count;
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(14), Slot2Type);
			row[18] = Slot2Count;
			row[19] = NativeCell19;
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(20), NativeCell20);
			row[24] = NativeCell24;
			return row;
		}

		public static ObjectBuffs2947 Decode(ReadOnlySpan<byte> data)
		{
			if (data.Length != 25) throw Bad("Wrong object buffs width");
			return new ObjectBuffs2947(
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0)),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4)),
				data[8],
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(9)),
				data[13],
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(14)),
				data[18],
				data[19],
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(20)),
				data[24]);
		}
	}

	public sealed record BuffAvailability2948(
		int NativeRecipientScope,
		int NativeBuffType,
		byte Count,
		int ActiveUntilUnixSeconds = 0,
		int NativeCell13 = 0)
	{
		public byte[] Encode()
		{
			byte[] row = new byte[17];
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(0), NativeRecipientScope);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(4), NativeBuffType);
			row[8] = Count;
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(9), ActiveUntilUnixSeconds);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(13), NativeCell13);
			return row;
		}

		public static BuffAvailability2948 Decode(ReadOnlySpan<byte> data)
		{
			if (data.Length != 17) throw Bad("Wrong buff availability width");
			return new BuffAvailability2948(
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0)),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4)),
				data[8],
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(9)),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(13)));
		}
	}

	public sealed record ClearEvent2949(
		int RuntimeInstanceId,
		int ResourceObjectIndex,
		int ResourceLocationIndex,
		int Party)
	{
		public byte[] Encode()
		{
			byte[] row = new byte[16];
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(0), RuntimeInstanceId);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(4), ResourceObjectIndex);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(8), ResourceLocationIndex);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(12), Party);
			return row;
		}

		public static ClearEvent2949 Decode(ReadOnlySpan<byte> data)
		{
			if (data.Length != 16) throw Bad("Wrong clear event width");
			return new ClearEvent2949(
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0)),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4)),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8)),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(12)));
		}
	}

	public sealed record Score2950(int CharacterId, long Score)
	{
		public byte[] Encode()
		{
			byte[] row = new byte[12];
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(0), CharacterId);
			BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(4), Score);
			return row;
		}

		public static Score2950 Decode(ReadOnlySpan<byte> data)
		{
			if (data.Length != 12) throw Bad("Wrong score width");
			return new Score2950(
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0)),
				BinaryPrimitives.ReadInt64LittleEndian(data.Slice(4)));
		}
	}

	public sealed record MemberLocation2781(
		int ActorId,
		int PrevLocationIndex,
		int LocationIndex,
		byte Cell12 = 0,
		int Cell13 = 200000)
	{
		public byte[] Encode()
		{
			byte[] body = new byte[17];
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0), ActorId);
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), PrevLocationIndex);
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8), LocationIndex);
			body[12] = Cell12;
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13), Cell13);
			return body;
		}

		public static MemberLocation2781 Decode(ReadOnlySpan<byte> data)
		{
			if (data.Length != 17) throw Bad("Wrong member location width");
			return new MemberLocation2781(
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0)),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4)),
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8)),
				data[12],
				BinaryPrimitives.ReadInt32LittleEndian(data.Slice(13)));
		}
	}

	public sealed record ObjectEvent2785(
		int NativeSeconds,
		int Event,
		int ResourceObjectIndex,
		int Cell12 = -1,
		int Party = 1)
	{
		public byte[] EncodeRow()
		{
			byte[] row = new byte[20];
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(0), NativeSeconds);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(4), Event);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(8), ResourceObjectIndex);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(12), Cell12);
			BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(16), Party);
			return row;
		}
	}

	public const ushort Locations = 2944;
	public const ushort RuntimeObjects = 2945;
	public const ushort ObjectGauges = 2946;
	public const ushort ObjectBuffs = 2947;
	public const ushort BuffAvailability = 2948;
	public const ushort ClearEvent = 2949;

	// Legacy constant aliases kept for source compatibility with existing callers/tests.
	public const ushort Parties = 2945;
	public const ushort Members = 2946;
	public const ushort Objects = 2947;
	public const ushort Timers = 2948;
	public const ushort NativeState = 2949;

	public const ushort Score = 2950;
	public const ushort Ranking = 2951;
	public const ushort Actor = 2952;

	public const ushort RaidNotice = 1778;
	public const ushort MemberLocation = 2781;
	public const ushort TeleportUsableTime = 2782;
	public const ushort ObjectEvent = 2785;

	public static byte[] EncodeRanking2951(Score2950 self, IReadOnlyList<Score2950> members)
	{
		byte[][] rows = new byte[13][];
		rows[0] = self.Encode();
		for (int i = 0; i < 12; i++)
		{
			rows[i + 1] = i < members.Count ? members[i].Encode() : new byte[12];
		}
		return Encode(Ranking, rows);
	}

	public static byte[] EncodeActor2952(int actorId)
	{
		byte[] row = new byte[4];
		BinaryPrimitives.WriteInt32LittleEndian(row, actorId);
		return row;
	}

	public static byte[] EncodeTeleportUsableTime2782(int actorId, uint usableUnixSeconds)
	{
		byte[] body = new byte[8];
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0), actorId);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), usableUnixSeconds);
		return body;
	}

	public static byte[] EncodeObjectEvents2785(IReadOnlyList<ObjectEvent2785> events)
	{
		ArgumentNullException.ThrowIfNull(events);
		byte[] body = new byte[checked(4 + events.Count * 20)];
		BinaryPrimitives.WriteInt32LittleEndian(body, events.Count);
		for (int i = 0; i < events.Count; i++)
		{
			events[i].EncodeRow().CopyTo(body, 4 + i * 20);
		}
		return body;
	}

	public static byte[] EncodeChainColorNotice1778(byte party)
	{
		byte[] body = new byte[25];
		body[0] = 15;
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), 1);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(5), 7);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(9), Math.Max(0, party - 1));
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13), -1);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(17), -1);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(21), -1);
		return body;
	}

	public static byte[] EncodeIntrusionNotice1778(int subType, int actorId)
	{
		byte[] body = new byte[25];
		body[0] = 15;
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), 1);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(5), subType);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(9), actorId);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13), -1);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(17), -1);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(21), -1);
		return body;
	}

	public static Layout LayoutFor(ushort notification)
	{
		return notification switch
		{
			2944 => new Layout(25, null, 98548832u), 
			2945 => new Layout(24, null, 98549152u), 
			2946 => new Layout(94, null, 98549744u), 
			2947 => new Layout(25, null, 98549456u), 
			2948 => new Layout(17, null, 98548496u), 
			2949 => new Layout(16, 1, 98548704u), 
			2950 => new Layout(12, 1, 98548240u), 
			2951 => new Layout(12, 13, 98548016u), 
			2952 => new Layout(4, 1, 98548368u), 
			_ => throw new ArgumentOutOfRangeException("notification", "Not a Michaela world notification"), 
		};
	}

	public static Snapshot Decode(ushort notification, ReadOnlySpan<byte> body)
	{
		Layout layout = LayoutFor(notification);
		int num = ((!layout.FixedCount.HasValue) ? 4 : 0);
		if (body.Length < num)
		{
			throw Bad("Truncated count");
		}
		int num2 = (body.Length - num) / layout.RecordBytes;
		int? fixedCount = layout.FixedCount;
		int num3;
		if (fixedCount.HasValue)
		{
			int valueOrDefault = fixedCount.GetValueOrDefault();
			num3 = valueOrDefault;
		}
		else
		{
			num3 = (int)BinaryPrimitives.ReadUInt32LittleEndian(body);
		}
		uint num4 = (uint)num3;
		if (num4 > num2)
		{
			throw Bad("Count exceeds captured body");
		}
		int consumedBytes = checked(num + (int)num4 * layout.RecordBytes);
		byte[][] array = new byte[num4][];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = body.Slice(num + i * layout.RecordBytes, layout.RecordBytes).ToArray();
		}
		return new Snapshot(array, consumedBytes);
	}

	public static byte[] Encode(ushort notification, IReadOnlyList<byte[]> records)
	{
		ArgumentNullException.ThrowIfNull(records, "records");
		Layout layout = LayoutFor(notification);
		int? fixedCount = layout.FixedCount;
		if (fixedCount.HasValue)
		{
			int valueOrDefault = fixedCount.GetValueOrDefault();
			if (records.Count != valueOrDefault)
			{
				goto IL_0058;
			}
		}
		if (!records.Any((byte[] r) => r == null || r.Length != layout.RecordBytes))
		{
			int num = ((!layout.FixedCount.HasValue) ? 4 : 0);
			byte[] array = new byte[checked(num + records.Count * layout.RecordBytes)];
			if (num != 0)
			{
				BinaryPrimitives.WriteInt32LittleEndian(array, records.Count);
			}
			for (int num2 = 0; num2 < records.Count; num2++)
			{
				records[num2].CopyTo(array, num + num2 * layout.RecordBytes);
			}
			return array;
		}
		goto IL_0058;
		IL_0058:
		throw Bad("Wrong packed record width/count");
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("CN Michaela world: " + reason);
	}
}
