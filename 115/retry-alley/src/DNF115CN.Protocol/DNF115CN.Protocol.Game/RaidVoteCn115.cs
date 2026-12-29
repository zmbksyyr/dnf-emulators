using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class RaidVoteCn115
{
	public enum Ballot
	{
		Waiting,
		Agree,
		Reject
	}

	public sealed record Member(ushort Actor, Ballot Choice);

	public const ushort Open = 2343;

	public const ushort Update = 2344;

	public const ushort CharacterReady = 1220;

	public const int Size = 170;

	public const int Slots = 20;

	public static byte[] EncodeStart(IReadOnlyList<Member> members, bool complete, byte mode, byte nativePrefix = 0)
	{
		int count = members.Count;
		bool flag = ((count < 1 || count > 20) ? true : false);
		if (flag || members.Any(delegate(Member m)
		{
			ushort actor = m.Actor;
			return ((actor == 0 || actor == ushort.MaxValue) ? true : false) || !Enum.IsDefined(m.Choice);
		}) || members.Select((Member m) => m.Actor).Distinct().Count() != members.Count)
		{
			throw new ArgumentException("Invalid CN raid ballot roster", "members");
		}
		byte[] array = new byte[170];
		array[0] = nativePrefix;
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), 1);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(5), complete ? 1 : 0);
		for (int num = 0; num < 20; num++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(13 + num * 8), 3);
		}
		for (int num2 = 0; num2 < members.Count; num2++)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9 + num2 * 8), members[num2].Actor);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(13 + num2 * 8), (int)members[num2].Choice);
		}
		array[169] = mode;
		return array;
	}

	public static byte[] EncodeCharacterReady(byte nativeValue = 0)
	{
		return new byte[1] { nativeValue };
	}

	public static byte[] StartResponse()
	{
		return new byte[1] { 1 };
	}
}
