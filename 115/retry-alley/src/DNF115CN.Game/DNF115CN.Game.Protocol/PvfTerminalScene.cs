using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class PvfTerminalScene
{
	public static QuestTerminalScene? Read(uint objective, uint final, IReadOnlyList<PvfToken> action, IReadOnlyList<(int Id, PvfToken[] Tokens)> cinematics)
	{
		HashSet<int> bound = (from p in action.Select((PvfToken t, int i) => (t: t, i: i))
			where p.i > 0 && action[p.i - 1].Text == "[CINEMATIC]" && p.t.IsInteger
			select p.t.Bits).ToHashSet();
		List<QuestTerminalScene> list = new List<QuestTerminalScene>();
		foreach (var item2 in cinematics.Where<(int, PvfToken[])>(((int Id, PvfToken[] Tokens) c) => bound.Contains(c.Id)))
		{
			PvfToken[] item = item2.Item2;
			IReadOnlyList<PvfToken> readOnlyList = PvfTokens.Sections(item, quotedLabels: false).SingleOrDefault((PvfSection s) => s.Name == "map")?.Values;
			if (readOnlyList == null || readOnlyList.Count != 1)
			{
				continue;
			}
			PvfToken pvfToken = readOnlyList[0];
			if (!pvfToken.IsInteger || pvfToken.Bits != final)
			{
				continue;
			}
			int num = Array.FindIndex(item, (PvfToken t) => t.Text == "[CHANGE MAP]");
			if (num < 0 || item.Count((PvfToken t) => t.Text == "[CHANGE MAP]") != 1)
			{
				continue;
			}
			int num2 = Array.FindIndex(item, num + 1, (PvfToken t) => t.Text == "[/CHANGE MAP]");
			if (num2 < 0)
			{
				continue;
			}
			IReadOnlyList<PvfSection> fields = PvfTokens.Sections(item[(num + 1)..num2], quotedLabels: false);
			int? num3 = N("x min");
			int? num4 = N("x max");
			int? num5 = N("y min");
			int? num6 = N("y max");
			bool flag = !num3.HasValue || num3.GetValueOrDefault() <= 0 || !num5.HasValue || num5.GetValueOrDefault() <= 0 || num4 < num3 || num6 < num5;
			bool flag2;
			if (!flag)
			{
				if (num4.HasValue)
				{
					int valueOrDefault = num4.GetValueOrDefault();
					if (valueOrDefault <= 32767 && valueOrDefault != 255)
					{
						flag2 = false;
						goto IL_02cb;
					}
				}
				flag2 = true;
				goto IL_02cb;
			}
			goto IL_02cf;
			IL_0303:
			bool flag3 = flag2;
			goto IL_0307;
			IL_0307:
			if (!flag3 && N("z min") == 0 && N("z max") == 0)
			{
				list.Add(new QuestTerminalScene(objective, (short)num3.Value, (short)num4.Value, (short)num5.Value, (short)num6.Value));
			}
			continue;
			IL_02cb:
			flag = flag2;
			goto IL_02cf;
			IL_02cf:
			flag3 = flag;
			if (!flag3)
			{
				if (num6.HasValue)
				{
					int valueOrDefault = num6.GetValueOrDefault();
					if (valueOrDefault <= 32767 && valueOrDefault != 255)
					{
						flag2 = false;
						goto IL_0303;
					}
				}
				flag2 = true;
				goto IL_0303;
			}
			goto IL_0307;
			int? N(string name)
			{
				IReadOnlyList<PvfToken> readOnlyList2 = fields.SingleOrDefault((PvfSection s) => s.Name == name)?.Values;
				if (readOnlyList2 != null && readOnlyList2.Count == 1)
				{
					PvfToken pvfToken2 = readOnlyList2[0];
					if (pvfToken2.IsInteger)
					{
						return pvfToken2.Bits;
					}
				}
				return null;
			}
		}
		if (list.Count != 1)
		{
			return null;
		}
		return list[0];
	}

	public static bool Contains(QuestTerminalScene rule, uint x, uint y)
	{
		if (x >= rule.XMin && x <= rule.XMax && y >= rule.YMin)
		{
			return y <= rule.YMax;
		}
		return false;
	}
}
