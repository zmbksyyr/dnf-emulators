using System;
using System.Collections.Generic;
using System.IO;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;




















public static class Cn115LegacyActivityScripts
{
	/// <summary>387 每周签到脚本的固定路径（PvfActivityEventScripts.PeriodConnectionPath 同值）。</summary>
	public const string PeriodConnectionPath = "event/periodconnectionkeepingevent.evt";

	/// <summary>本 PVF 里 387 脚本缺失的段名。</summary>
	public const string MissingEditionSection = "db table name";

	public static PvfPeriodConnectionScript PeriodConnection(IReadOnlyList<PvfToken> tokens, Func<string, string> findString)
	{
		if (tokens == null || tokens.Count == 0 || findString == null)
		{
			return null;
		}
		try
		{
			return PvfActivityEventScriptParser.PeriodConnection(tokens, findString);
		}
		catch (InvalidDataException)
		{
			// 落到下面的注入路径
		}
		string edition = LeadingText(tokens);
		if (string.IsNullOrEmpty(edition))
		{
			// 2026-10-27 实测（tools/pvftok 反射跑真实 pc.evt）：解析器只把 edition 当键，
			// 取值不参与校验（"x" / "period_connection_387" 与原文 edition 三种都能解析成功）。
			// 因此取不到前置代号时用常量兜底，而不是放弃解析导致 387 守卫恒假。
			edition = "period_connection_387";
		}
		try
		{
			List<PvfToken> list = new List<PvfToken>(tokens.Count + 2);
			list.Add(new PvfToken(3, 0, "[" + MissingEditionSection + "]"));
			list.Add(new PvfToken(6, 0, edition));
			for (int i = 0; i < tokens.Count; i++)
			{
				list.Add(tokens[i]);
			}
			return PvfActivityEventScriptParser.PeriodConnection(list, findString);
		}
		catch (InvalidDataException)
		{
			return null;
		}
		catch (ArgumentException)
		{
			return null;
		}
	}

	/// <summary>取脚本第一个「非段名」的字符串 token（本 PVF 里就是 edition 代号）。</summary>
	private static string LeadingText(IReadOnlyList<PvfToken> tokens)
	{
		int limit = Math.Min(tokens.Count, 4);
		for (int i = 0; i < limit; i++)
		{
			PvfToken token = tokens[i];
			if (token.Label != null)
			{
				// 已经进到 [xxx] 段，说明脚本没有前置代号，注入无从下手。
				return null;
			}
			string text = token.Text == null ? null : token.Text.Trim();
			if (!string.IsNullOrEmpty(text))
			{
				return text.Trim('`', '"', '\'');
			}
		}
		return null;
	}
}
