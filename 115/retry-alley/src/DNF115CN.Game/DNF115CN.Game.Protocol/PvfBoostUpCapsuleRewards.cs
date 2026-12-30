using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed record PvfBoostUpCapsuleRewards(string Edition, string MailTitle, ActivityRewardItem[] Rewards, DateTime? From, DateTime? Until)
{
	public const int MaximumRewards = 4;

	public static PvfBoostUpCapsuleRewards Build(string path, IReadOnlyList<PvfToken> tokens, Func<int, string, string?> find)
	{
		IReadOnlyList<PvfSection> source = PvfTokens.Sections(tokens, quotedLabels: false);
		IReadOnlyList<PvfToken> readOnlyList = source.FirstOrDefault((PvfSection s) => s.Name == "boost up capsule reward")?.Values ?? throw new InvalidDataException("Missing boost up capsule reward");
		int count = readOnlyList.Count;
		bool flag = ((count > 8 || count == 0) ? true : false);
		if (flag || readOnlyList.Count % 2 != 0 || readOnlyList.Any((PvfToken t) => !t.IsInteger || t.Bits <= 0))
		{
			throw new InvalidDataException("Invalid boost up capsule reward");
		}
		string text = source.FirstOrDefault((PvfSection s) => s.Name == "mail info")?.Values.FirstOrDefault()?.Text?.Trim();
		object obj;
		if (text == null)
		{
			obj = "";
		}
		else
		{
			Match match = Regex.Match(text, "^<(\\d+)::(.+)>$");
			obj = ((match != null && match.Success) ? (find(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), match.Groups[2].Value) ?? "") : (find(4, text) ?? find(23, text) ?? find(20, text) ?? ""));
		}
		string mailTitle = (string)obj;
		// 662 的期窗口就在同一个 boostup.evt 顶部（[event period] 两行时间）。
		// 解析失败 ⇒ (null,null) = 无窗口 = 放行（见 PvfSpecEventScriptParser.BoostUpPeriod）。
		(DateTime? from, DateTime? until) = PvfSpecEventScriptParser.BoostUpPeriod(source);
		return new PvfBoostUpCapsuleRewards(path, mailTitle, (from r in readOnlyList.Chunk(2)
			select new ActivityRewardItem((uint)r[0].Bits, (uint)r[1].Bits)).ToArray(), from, until);
	}
}
