using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115VenusRewardView
{
	public static Cn115LegionRewardView.Packets Build(Cn115LegionAwards.Draw draw, uint milliseconds)
	{
		List<LegionRewardCn115.AdditionalRow> list = new List<LegionRewardCn115.AdditionalRow>();
		byte[] array = new byte[4];
		Cn115LegionAwards.MemberDraw[] members = draw.Members;
		foreach (Cn115LegionAwards.MemberDraw memberDraw in members)
		{
			if (memberDraw.Items.Length > 35 || memberDraw.Items.Any(delegate(Cn115ContentRewards.Draw draw2)
			{
				string kind = draw2.Kind;
				bool flag = ((kind == "basic" || kind == "operation") ? true : false);
				return !flag;
			}) || (!draw.OperationSucceeded && memberDraw.Items.Any((Cn115ContentRewards.Draw draw2) => draw2.Kind == "operation")))
			{
				throw new InvalidDataException("Venus award exceeds its captured display categories");
			}
			array[memberDraw.Seat] = ((memberDraw.Allowance.Amount == 0) ? ((byte)1) : ((byte)0));
			for (int num = 0; num < memberDraw.Items.Length; num++)
			{
				list.Add(new LegionRewardCn115.AdditionalRow(memberDraw.Seat, checked((byte)num), Cn115ContentRewards.Compact(memberDraw.Items[num], 0), 0));
			}
		}
		return new Cn115LegionRewardView.Packets(LegionRewardCn115.Base(milliseconds, Array.Empty<LegionRewardCn115.Row>(), list, array), LegionRewardCn115.Complete(Array.Empty<LegionRewardCn115.Row>(), array, draw.OperationSucceeded));
	}
}
