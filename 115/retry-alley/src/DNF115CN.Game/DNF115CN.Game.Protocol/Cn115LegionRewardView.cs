using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115LegionRewardView
{
	public sealed record Packets(byte[] Base, byte[] Operation);

	public static Packets Ispins(Cn115LegionAwards.Draw draw, uint milliseconds, Func<uint, bool> equipment)
	{
		return Standard(draw, milliseconds, equipment);
	}

	public static Packets Standard(Cn115LegionAwards.Draw draw, uint milliseconds, Func<uint, bool> equipment)
	{
		List<LegionRewardCn115.AdditionalRow> list = new List<LegionRewardCn115.AdditionalRow>();
		List<LegionRewardCn115.Row> list2 = new List<LegionRewardCn115.Row>();
		byte[] array = new byte[4];
		Cn115LegionAwards.MemberDraw[] members = draw.Members;
		foreach (Cn115LegionAwards.MemberDraw memberDraw in members)
		{
			array[memberDraw.Seat] = ((memberDraw.Allowance.Amount == 0) ? ((byte)1) : ((byte)0));
			Cn115ContentRewards.Draw[] array2 = memberDraw.Items.Where(delegate(Cn115ContentRewards.Draw d)
			{
				switch (d.Kind)
				{
				case "basic":
				case "account":
				case "phase3":
					return true;
				default:
					return false;
				}
			}).ToArray();
			Cn115ContentRewards.Draw[] array3 = memberDraw.Items.Where(delegate(Cn115ContentRewards.Draw d)
			{
				string kind = d.Kind;
				return (kind == "operation" || kind == "quest") ? true : false;
			}).ToArray();
			if (array2.Length > 35 || array3.Length > 15 || array2.Length + array3.Length != memberDraw.Items.Length || (!draw.OperationSucceeded && array3.Length != 0))
			{
				throw new InvalidDataException("Legion reward exceeds its verified display categories");
			}
			for (int num = 0; num < array2.Length; num++)
			{
				list.Add(new LegionRewardCn115.AdditionalRow(memberDraw.Seat, checked((byte)num), Cn115ContentRewards.Compact(array2[num], 0), (array2[num].Kind == "account") ? 1 : 0));
			}
			for (byte b = 0; b < array3.Length; b++)
			{
				list2.Add(new LegionRewardCn115.Row(memberDraw.Seat, b, Cn115ContentRewards.Compact(array3[b], equipment(array3[b].Item.Item) ? ((ushort)1) : ((ushort)0))));
			}
		}
		return new Packets(LegionRewardCn115.Base(milliseconds, Array.Empty<LegionRewardCn115.Row>(), list, array), LegionRewardCn115.Complete(list2, array, draw.OperationSucceeded));
	}
}
