using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class RaidEntryCostCn115
{
	public sealed record Member(ushort Actor, bool CanPay, uint CarriedCount);

	public const ushort Notification = 585;

	public static byte[] Encode(IReadOnlyList<Member> members)
	{
		if (members.Count > 64 || members.Select((Member m) => m.Actor).Distinct().Count() != members.Count || members.Any(delegate(Member m)
		{
			ushort actor = m.Actor;
			return (actor == 0 || actor == ushort.MaxValue) ? true : false;
		}))
		{
			throw new ArgumentException("Invalid raid cost roster");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(members.Count);
		foreach (Member member in members)
		{
			binaryWriter.Write(member.Actor);
			binaryWriter.Write(member.CanPay ? ((byte)1) : ((byte)0));
			binaryWriter.Write((short)Math.Min(member.CarriedCount, 32767L));
		}
		return memoryStream.ToArray();
	}
}
