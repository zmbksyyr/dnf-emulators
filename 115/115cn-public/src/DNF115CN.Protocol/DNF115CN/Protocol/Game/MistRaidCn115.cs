using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class MistRaidCn115
{
	public sealed record Choice(ushort First, ushort Second);

	public sealed record Member(int Actor, byte Element);

	public sealed record Selection(int Actor, ushort First, ushort Second);

	public sealed record SunMoonBuffRequest(byte SelectionCount, int BuffIndex);

	public const ushort Ready = 2188;

	public const ushort Select = 2192;

	public const ushort SunMoonBuffSelect = 2193;

	public const ushort KeyPatternResult = 2194;

	public const ushort MemberState = 2516;

	public const ushort MemberChoice = 2518;

	public const ushort SunMoon = 2519;

	public const ushort Terminus = 2520;

	public const ushort Timeline = 2521;

	public const ushort Debuffs = 2522;

	public const int Seats = 12;

	public static Choice ParseChoice(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8)
		{
			throw new InvalidDataException("Invalid Mist choice extent");
		}
		return new Choice(BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(3)));
	}

	public static SunMoonBuffRequest ParseSunMoonBuff(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16)
		{
			throw new InvalidDataException("Invalid Mist sun/moon buff extent");
		}
		return new SunMoonBuffRequest(body[1], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(2)));
	}

	public static int ParseKeyPatternResult(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8)
		{
			throw new InvalidDataException("Invalid Mist key-pattern-result extent");
		}
		return BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1));
	}

	public static byte[] EncodeMembers(IReadOnlyDictionary<int, Member> seats)
	{
		ValidateSeats(seats.Keys, seats.Values.Select((Member m) => m.Actor));
		if (seats.Values.Any((Member m) => m.Element > 5))
		{
			throw new ArgumentException("Invalid Mist beast element");
		}
		byte[] array = new byte[60];
		for (int num = 0; num < 12; num++)
		{
			Member member = seats.GetValueOrDefault(num) ?? new Member(-1, 5);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num * 5), member.Actor);
			array[num * 5 + 4] = member.Element;
		}
		return array;
	}

	public static byte[] EncodeChoices(IReadOnlyDictionary<int, Selection> seats)
	{
		ValidateSeats(seats.Keys, seats.Values.Select((Selection m) => m.Actor));
		byte[] array = new byte[96];
		for (int num = 0; num < 12; num++)
		{
			Selection selection = seats.GetValueOrDefault(num) ?? new Selection(-1, ushort.MaxValue, ushort.MaxValue);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num * 8), selection.Actor);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num * 8 + 4), selection.First);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num * 8 + 6), selection.Second);
		}
		return array;
	}

	public static byte[] SymbolAccepted(BakalBattleCn115.SymbolChange change)
	{
		byte[] array = new byte[14]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0
		};
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(5), change.Id);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(9), change.Value);
		array[13] = change.Operation;
		return array;
	}

	public static byte[] EntryInfo(ReadOnlySpan<byte> envelope)
	{
		if (envelope.Length != 64 || envelope[13] != 0)
		{
			throw new InvalidDataException("Unsupported Mist N28 envelope");
		}
		byte[] array = envelope.ToArray();
		array[4] = 1;
		array[8] = (array[9] = 0);
		byte b;
		array[11] = (b = byte.MaxValue);
		array[10] = b;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(16), 1);
		array[18] = 11;
		array[30] = 1;
		return array;
	}

	private static void ValidateSeats(IEnumerable<int> seats, IEnumerable<int> actors)
	{
		int[] array = actors.ToArray();
		if (seats.Any((int s) => (s < 0 || s >= 12) ? true : false) || array.Any((int a) => a <= 0) || array.Distinct().Count() != array.Length)
		{
			throw new ArgumentException("Invalid Mist raid seats or actor ownership");
		}
	}
}
