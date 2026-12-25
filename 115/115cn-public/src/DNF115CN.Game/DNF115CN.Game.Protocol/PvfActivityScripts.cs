using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.RegularExpressions.Generated;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

internal static class PvfActivityScripts
{
	private sealed record Button(string? Window, (int Table, string Key)? Tooltip);

	private static readonly string[] CalendarXuis = new string[16]
	{
		"cal.xui", "calendar.xui", "calender.xui", "calendarui.xui", "ui/cal.xui", "ui/calendar.xui", "ui/calender.xui", "ui/cal/cal.xui", "xui/cal.xui", "xui/calendar.xui",
		"xui/calender.xui", "xui/calendarui.xui", "cal/cal.xui", "calendar/calendar.xui", "client/ui/calendar.xui", "xui/etc/calendar.xui"
	};

	private static readonly string[] MissionPrefixes = new string[26]
	{
		"每日", "通关", "参加", "前往", "登录", "进入", "累积", "完成", "获得", "使用",
		"消灭", "领取", "开始", "到达", "查看", "选品", "恭喜", "感谢", "物品栏", "奖励",
		"今日", "踏出", "第一", "包出", "正与", "去陪"
	};

	private static readonly string[] DateFormats = new string[5] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd H:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd H:mm", "yyyy-MM-dd" };

	private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);

	[GeneratedRegex("<(\\d{1,4})::([^<>]{1,200})>")]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex Reference()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Reference_5.Instance;
	}

	[GeneratedRegex("[一-\u9fff]")]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex Chinese()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Chinese_6.Instance;
	}

	[GeneratedRegex("[%@/=<>]|第\\d|\\d+次|\\d+周|\\(男\\)|\\(女\\)")]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex NotTitleText()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__NotTitleText_7.Instance;
	}

	[GeneratedRegex("^chn_name_|synergy|dice|dialog|tech_|mission|monster|npc|boss|hint|explain|desc|^(?!.*event).*_name$", RegexOptions.IgnoreCase)]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex NotTitleKey()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__NotTitleKey_8.Instance;
	}

	[GeneratedRegex("event.*(name|title)|(name|title).*event", RegexOptions.IgnoreCase)]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex EventTitleKey()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__EventTitleKey_9.Instance;
	}

	[GeneratedRegex("mail.*title", RegexOptions.IgnoreCase)]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex MailTitleKey()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__MailTitleKey_10.Instance;
	}

	[GeneratedRegex("title|name", RegexOptions.IgnoreCase)]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex TitleKey()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__TitleKey_11.Instance;
	}

	[GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{3,}$")]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex BareKey()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__BareKey_12.Instance;
	}

	[GeneratedRegex("^[\\[<【《“\"「(（]?\\s*([^\\]>】》”\"」)）]{2,30}?)\\s*[\\]>】》”\"」)）]?\\s*(?:活动)?(?:第\\d+天)?(?:任务)?(?:尊享礼遇|礼遇)?奖励已送达")]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex MailDelivered()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__MailDelivered_13.Instance;
	}

	[GeneratedRegex("^\\d{4}-\\d{2}-\\d{2}$")]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex DateOnly()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__DateOnly_14.Instance;
	}

	[GeneratedRegex("^\\d{1,2}:\\d{2}(:\\d{2})?$")]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex TimeOnly()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__TimeOnly_15.Instance;
	}

	[GeneratedRegex("^\\d{4,6}_")]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex DatePrefix()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__DatePrefix_16.Instance;
	}

	public static PvfActivityCatalog Build(string fingerprint, IReadOnlyList<PvfToken> registry, Func<string, (IReadOnlyList<PvfToken>? Tokens, string Form)> script, Func<string, bool> exists, IReadOnlyList<PvfToken>? informationButtons, Func<int, string, string?> findString)
	{
		Dictionary<int, Button> dictionary = Buttons(informationButtons ?? Array.Empty<PvfToken>());
		Dictionary<int, PvfActivityCatalog.Activity> dictionary2 = new Dictionary<int, PvfActivityCatalog.Activity>();
		int? num = null;
		foreach (PvfToken item3 in registry)
		{
			if (item3.IsInteger)
			{
				num = item3.Bits;
				continue;
			}
			byte kind = item3.Kind;
			if ((kind != 3 && kind != 6) || 1 == 0)
			{
				continue;
			}
			string text = item3.Text;
			if (text == null || text.Length <= 0 || !num.HasValue)
			{
				continue;
			}
			int valueOrDefault = num.GetValueOrDefault();
			num = null;
			bool flag = ((valueOrDefault <= 0 || valueOrDefault > 10999) ? true : false);
			if (!flag && !dictionary2.ContainsKey(valueOrDefault))
			{
				string text2 = text.Replace('\\', '/').Trim('/');
				var (readOnlyList, form) = script(text2.ToLowerInvariant());
				dictionary.TryGetValue(valueOrDefault, out var value);
				var (text3, region) = Describe(text2);
				var (text4, nameSource, hint) = Name(readOnlyList ?? Array.Empty<PvfToken>(), value, findString);
				if (text4.Length == 0)
				{
					nameSource = "代号";
					text4 = text3;
				}
				(string Window, string Source) tuple4 = Window(text2, value, exists);
				string item = tuple4.Window;
				string item2 = tuple4.Source;
				(long, long)? tuple5 = ((readOnlyList == null) ? (((long, long)?)null) : Period(readOnlyList));
				dictionary2[valueOrDefault] = new PvfActivityCatalog.Activity(valueOrDefault, text2, text3, region, text4, nameSource, hint, item, item2, Category(text2), tuple5?.Item1, tuple5?.Item2, form);
			}
		}
		return new PvfActivityCatalog(fingerprint, dictionary2.Values.OrderBy((PvfActivityCatalog.Activity a) => a.Id).ToArray());
	}

	private static Dictionary<int, Button> Buttons(IReadOnlyList<PvfToken> tokens)
	{
		Dictionary<int, Button> dictionary = new Dictionary<int, Button>();
		List<List<PvfToken>> list = new List<List<PvfToken>>();
		List<PvfToken> list2 = null;
		foreach (PvfToken token in tokens)
		{
			if (token.Kind == 3 && token.Label == "info")
			{
				list.Add(list2 = new List<PvfToken>());
			}
			else if (token.Kind == 3 && token.Label == "/info")
			{
				list2 = null;
			}
			else
			{
				list2?.Add(token);
			}
		}
		foreach (List<PvfToken> item in list)
		{
			IReadOnlyList<PvfSection> source = PvfTokens.Sections(item, quotedLabels: false);
			string text = null;
			IReadOnlyList<PvfToken> readOnlyList = source.FirstOrDefault((PvfSection s) => s.Name == "link popupwindow type")?.Values;
			if (readOnlyList != null && readOnlyList.Count >= 1 && readOnlyList[0].Kind == 6)
			{
				string text2 = readOnlyList[0].Text?.Trim();
				if (text2 != null && text2.Length > 0)
				{
					IEnumerable<int> source2 = (from t in readOnlyList.Skip(1)
						where t.IsInteger
						select t.Bits).Concat(new _003C_003Ez__ReadOnlyArray<int>(new int[2])).Take(2);
					text = text2 + "/" + string.Join('/', source2.Select((int n) => n.ToString(CultureInfo.InvariantCulture)));
				}
			}
			(int, string)? tuple = null;
			foreach (PvfSection item2 in source.Where((PvfSection s) => s.Name == "tooltip"))
			{
				for (int num = 0; num + 1 < item2.Values.Count; num++)
				{
					if (tuple.HasValue)
					{
						break;
					}
					if (!(item2.Values[num].Text == "enable"))
					{
						continue;
					}
					string text3 = item2.Values[num + 1].Text;
					if (text3 != null)
					{
						Match match = Reference().Match(text3);
						if (match != null && match.Success)
						{
							tuple = (int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture), match.Groups[2].Value);
						}
					}
				}
			}
			foreach (int item3 in from v in source.Where((PvfSection s) => s.Name == "event").SelectMany((PvfSection s) => s.Values)
				where v.IsInteger
				select v.Bits)
			{
				dictionary[item3] = (dictionary.TryGetValue(item3, out var value) ? new Button(value.Window ?? text, value.Tooltip ?? tuple) : new Button(text, tuple));
			}
		}
		return dictionary;
	}

	private static string Clean(string text)
	{
		return text.Replace("\\n", " ", StringComparison.Ordinal).Trim().Trim(new char[9] { '[', ']', '【', '】', '<', '>', '《', '》', ' ' })
			.Trim();
	}

	private static bool Titleish(string text, int minimum = 4)
	{
		if (Chinese().IsMatch(text) && text.Length >= minimum && text.Length <= 24 && !MissionPrefixes.Any((string p) => text.StartsWith(p, StringComparison.Ordinal)) && !text.EndsWith('。') && !text.EndsWith('？') && !text.EndsWith('?') && !text.EndsWith('：') && !text.EndsWith(':'))
		{
			return !NotTitleText().IsMatch(text);
		}
		return false;
	}

	private static (string Name, string Source, string Hint) Name(IReadOnlyList<PvfToken> tokens, Button? button, Func<int, string, string?> find)
	{
		string text5 = default;
		(int, string)? tuple = button?.Tooltip;
		if (tuple.HasValue)
		{
			(int, string) valueOrDefault = tuple.GetValueOrDefault();
			string text = find(valueOrDefault.Item1, valueOrDefault.Item2);
			if (text != null && Titleish(Clean(text), 2))
			{
				return (Name: Clean(text), Source: "按钮提示", Hint: "");
			}
		}
		List<(string, string)> list = new List<(string, string)>();
		HashSet<(int, string)> hashSet = new HashSet<(int, string)>();
		foreach (PvfToken token in tokens)
		{
			string text2 = token.Text;
			if (text2 == null || text2.Length <= 0 || list.Count >= 80)
			{
				continue;
			}
			foreach (Match item3 in Reference().Matches(text2))
			{
				(int, string) item = (int.Parse(item3.Groups[1].ValueSpan, CultureInfo.InvariantCulture), item3.Groups[2].Value);
				if (hashSet.Add(item))
				{
					string text3 = find(item.Item1, item.Item2);
					if (text3 != null && text3.Length > 0)
					{
						list.Add((item.Item2, text3));
					}
				}
			}
			if (token.Kind == 6 && BareKey().IsMatch(text2) && TitleKey().IsMatch(text2) && hashSet.Add((0, text2)))
			{
				string text4 = find(23, text2) ?? find(20, text2);
				if (text4 != null && text4.Length > 0 && text4 != text2)
				{
					list.Add((text2, text4));
				}
			}
		}
		(int, int, string, string)[] source = (from r in list.Select(((string Key, string Text) row, int index) => (Rank: (!EventTitleKey().IsMatch(row.Key)) ? (MailTitleKey().IsMatch(row.Key) ? 1 : (TitleKey().IsMatch(row.Key) ? 2 : 3)) : 0, Index: index, Key: row.Key, Text: Clean(row.Text)))
			where !NotTitleKey().IsMatch(r.Key)
			orderby r.Rank, r.Index
			select r).ToArray();
		foreach (var item4 in source.Where(((int Rank, int Index, string Key, string Text) r) => r.Rank < 2))
		{
			if (Titleish(item4.Item4))
			{
				return (Name: item4.Item4, Source: "活动标题", Hint: "");
			}
		}
		foreach (var item5 in list)
		{
			string item2 = item5.Item2;
			Match match2 = MailDelivered().Match(item2.Trim());
			int num;
			if (match2 != null && match2.Success)
			{
				text5 = Clean(match2.Groups[1].Value);
				if (text5 != null && text5.Length >= 3)
				{
					num = (Chinese().IsMatch(text5) ? 1 : 0);
					goto IL_0384;
				}
			}
			num = 0;
			goto IL_0384;
			IL_0384:
			bool flag = (byte)num != 0;
			if (flag)
			{
				bool flag2 = ((text5 == "活动" || text5 == "奖励") ? true : false);
				flag = !flag2;
			}
			if (flag)
			{
				return (Name: text5, Source: "奖励邮件", Hint: "");
			}
		}
		foreach (var item6 in source.Where(((int Rank, int Index, string Key, string Text) r) => r.Rank == 2))
		{
			if (Titleish(item6.Item4))
			{
				return (Name: item6.Item4, Source: "活动标题", Hint: "");
			}
		}
		return (Name: "", Source: "", Hint: list.Select(((string Key, string Text) k) => Clean(k.Text)).FirstOrDefault((string t) => Titleish(t)) ?? "");
	}

	private static int? ActivityRoot(string[] parts)
	{
		if (parts.Length <= 5 || !parts[0].Equals("live", StringComparison.OrdinalIgnoreCase))
		{
			if (parts.Length <= 3 || !parts[0].Equals("contents", StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}
			return 3;
		}
		return 5;
	}

	private static (string Code, string Region) Describe(string path)
	{
		string[] array = path.Split('/');
		string text3;
		if (array.Length > 2 && array[0].Equals("live", StringComparison.OrdinalIgnoreCase))
		{
			string text = array[2].ToLowerInvariant();
			string text2;
			if (text == "chn")
			{
				text2 = "国服";
			}
			else
			{
				text2 = ((!(text == "kor")) ? text.ToUpperInvariant() : "韩服");
			}
			text3 = text2;
		}
		else
		{
			text3 = (array[0].Equals("contents", StringComparison.OrdinalIgnoreCase) ? "内容系统" : "通用旧版");
		}
		string item = text3;
		if (path.Contains("/routine_event/", StringComparison.OrdinalIgnoreCase))
		{
			item = "国服常驻";
		}
		int? num = ActivityRoot(array);
		object obj;
		if (num.HasValue)
		{
			int valueOrDefault = num.GetValueOrDefault();
			obj = array[valueOrDefault - 1];
		}
		else
		{
			obj = Path.GetFileNameWithoutExtension(path);
		}
		string input = (string)obj;
		return (Code: DatePrefix().Replace(input, ""), Region: item);
	}

	private static byte Category(string path)
	{
		if (!path.StartsWith("live/else/", StringComparison.OrdinalIgnoreCase))
		{
			if (!path.StartsWith("contents/", StringComparison.OrdinalIgnoreCase))
			{
				return 3;
			}
			return 4;
		}
		return 2;
	}

	private static (string Window, string Source) Window(string path, Button? button, Func<string, bool> exists)
	{
		string[] array = path.Split('/');
		int num = array.Length - 1;
		while (num >= (ActivityRoot(array) ?? (array.Length - 1)) && num > 0)
		{
			string text = string.Join('/', array[..num]);
			string[] calendarXuis = CalendarXuis;
			foreach (string text2 in calendarXuis)
			{
				if (exists((text + "/" + text2).ToLowerInvariant()))
				{
					return (Window: text + "/" + text2 + "/0/0", Source: "活动日历xui");
				}
			}
			num--;
		}
		string text3 = button?.Window;
		if (text3 == null)
		{
			return (Window: "", Source: "");
		}
		return (Window: text3, Source: "HUD按钮弹窗");
	}

	private static (long Start, long End)? Period(IReadOnlyList<PvfToken> tokens)
	{
		foreach (PvfSection item in from s in PvfTokens.Sections(tokens, quotedLabels: false)
			where s.Name.Contains("period", StringComparison.Ordinal)
			orderby (!(s.Name == "event period")) ? 1 : 0
			select s)
		{
			string[] array = (from v in item.Values
				where v.Kind == 6 && v.Text != null
				select v.Text.Trim()).ToArray();
			List<long> list = new List<long>();
			for (int num = 0; num < array.Length; num++)
			{
				if (list.Count >= 2)
				{
					break;
				}
				if (DateTime.TryParseExact((DateOnly().IsMatch(array[num]) && num + 1 < array.Length && TimeOnly().IsMatch(array[num + 1])) ? (array[num] + " " + array[++num]) : array[num], DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
				{
					list.Add(new DateTimeOffset(result, ChinaOffset).ToUnixTimeSeconds());
				}
			}
			if (list.Count == 2 && list[0] < list[1])
			{
				return (list[0], list[1]);
			}
		}
		return null;
	}
}
