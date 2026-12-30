#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 系统级 etc 表索引（主包 Script.pvf）
 * ============================================================================
 * 背景（静态取证 2026-11-24）：
 *   · 主包根 etc 表 12,280 张，服务端源码仅字面引用 76 张（0.6%），Paths() 枚举仅 6 处。
 *   · 也就是说缺口不是"漏了几张"，而是"没有系统级装载"。
 *
 * 本文件先做最便宜的一步：按系统前缀枚举 + 计数 + 抽一张表数标签，
 * 把“每个系统有多少张表、能不能读”变成日志里的硬数字。
 * 解析语义（字段含义）后续逐系统补。
 *
 * 环境变量：
 *   DFO_SYSINDEX=0  关闭索引（默认 1）
 * ============================================================================
 */
public static class PvfSystemTableIndex
{
	/// <summary>要统计的系统前缀（按 2026-11-24 缺口表排序）。</summary>
	public static readonly string[] Systems = new string[]
	{
		"etc/changeability/",
		"etc/newrandomoption/",
		"etc/customability/",
		"etc/115lvability/",
		"etc/115lvability2/",
		"etc/110lvability/",
		"etc/105lvability/",
		"etc/randomoption/",
		"etc/independentdrop/",
		"etc/fixability/",
		"etc/equipmentspecificity/",
		"etc/gcontents/",
		"etc/itemdictionary/",
		"etc/chn_compound/",
		"etc/chn_avatarmarket/",
		"etc/pvparcade/",
		"etc/pvppracticecombo/",
		"etc/raid/",
		"etc/avatardisjoint/",
		"etc/pvprevisiontable/"
	};

	public static void WarmUp(IProtocolLog? log)
	{
		if (!Truthy(Environment.GetEnvironmentVariable("DFO_SYSINDEX"), fallback: true))
		{
			log?.Write(ProtocolLogLevel.Info, "SYSINDEX", "DFO_SYSINDEX=0：不统计", null);
			return;
		}
		PvfGameContent? content = PvfGameContent.Current;
		if (content == null)
		{
			log?.Write(ProtocolLogLevel.Warn, "SYSINDEX", "PvfGameContent 未就绪，跳过", null);
			return;
		}
		IReadOnlyList<string> allPaths;
		try
		{
			allPaths = content.Source.Paths("etc/", ".etc");
		}
		catch (Exception ex)
		{
			log?.Write(ProtocolLogLevel.Warn, "SYSINDEX", $"etc/ 枚举失败：{ex.GetType().Name}: {ex.Message}", null);
			return;
		}
		int total = 0;
		int systems = 0;
		foreach (string prefix in Systems)
		{
			try
			{
				IReadOnlyList<string> paths = allPaths.Where(
					p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
				if (paths.Count == 0)
				{
					log?.Write(ProtocolLogLevel.Info, "SYSINDEX", $"{prefix,-30} 0 张（该前缀下无表）", null);
					continue;
				}
				systems++;
				total += paths.Count;
				string sample = paths[0];
				int labels = 0;
				string firstLabels = string.Empty;
				string shape = "?";
				try
				{
					IReadOnlyList<PvfToken> tokens = content.Source.Read(sample);
					IReadOnlyList<PvfSection> secs = PvfTokens.Sections(tokens);
					labels = secs.Count;
					firstLabels = string.Join(",", secs.Take(6).Select(s => s.Name));
					shape = ClassifyShape(tokens, secs.Count);
				}
				catch (Exception ex)
				{
					firstLabels = "解析失败:" + ex.GetType().Name;
					shape = "error";
				}
				log?.Write(ProtocolLogLevel.Info, "SYSINDEX",
					$"{prefix,-30} {paths.Count,5} 张  shape={shape,-9} 样本={sample.Split('/').Last()} 标签={labels} [{firstLabels}]", null);
			}
			catch (Exception ex)
			{
				log?.Write(ProtocolLogLevel.Warn, "SYSINDEX", $"{prefix} 统计失败（已吞）：{ex.GetType().Name}: {ex.Message}", null);
			}
		}
		log?.Write(ProtocolLogLevel.Info, "SYSINDEX", $"系统级索引完成：systems={systems} tables={total}", null);
		if (Truthy(Environment.GetEnvironmentVariable("DFO_SYSINDEX_FULL"), fallback: false))
		{
			ParseAll(log, allPaths);
		}
	}

	/// <summary>
	/// 全量解析：把 Systems 前缀下的每张 .etc 都真读一遍（只做结构与计数，不解释业务语义）。
	/// 目的：把“服务端到底读了多少张系统表”从抽样变成全量，并暴露读不了的表。
	/// </summary>
	private static void ParseAll(IProtocolLog? log, IReadOnlyList<string> _)
	{
		PvfGameContent? content = PvfGameContent.Current;
		if (content == null)
		{
			return;
		}
		IReadOnlyList<string> every = content.Source.Paths("", ".etc");
		int ok = 0;
		int fail = 0;
		int sections = 0;
		var shapes = new Dictionary<string, int>(StringComparer.Ordinal);
		var errors = new Dictionary<string, int>(StringComparer.Ordinal);
		var byGroup = new Dictionary<string, (int Ok, int Fail, int Sections)>(StringComparer.Ordinal);
		foreach (string path in every)
		{
			string[] parts = path.Split('/');
			string group = parts.Length > 2 ? parts[0] + "/" + parts[1] : parts[0];
			byGroup.TryGetValue(group, out (int Ok, int Fail, int Sections) acc);
			try
			{
				IReadOnlyList<PvfToken> tokens = content.Source.Read(path);
				int n = PvfTokens.Sections(tokens).Count;
				sections += n;
				string shape = ClassifyShape(tokens, n);
				shapes[shape] = shapes.TryGetValue(shape, out int sc) ? sc + 1 : 1;
				ok++;
				byGroup[group] = (acc.Ok + 1, acc.Fail, acc.Sections + n);
			}
			catch (Exception ex)
			{
				fail++;
				string key = ex.GetType().Name;
				errors[key] = errors.TryGetValue(key, out int c) ? c + 1 : 1;
				byGroup[group] = (acc.Ok, acc.Fail + 1, acc.Sections);
			}
		}
		foreach (var kv in byGroup.OrderByDescending(k => k.Value.Ok + k.Value.Fail).Take(40))
		{
			log?.Write(ProtocolLogLevel.Info, "SYSINDEX",
				$"{kv.Key,-28} ok={kv.Value.Ok,5} fail={kv.Value.Fail,3} sections={kv.Value.Sections}", null);
		}
		string err = string.Join(",", errors.Select(kv => kv.Key + "=" + kv.Value));
		bool census = Truthy(Environment.GetEnvironmentVariable("DFO_PVF_CENSUS"), fallback: false);
		foreach (string ext in census ? new[] { ".tbl", ".lst", ".chr", ".twn", ".cos", ".skl", ".dgn", ".equ", ".stk" } : new[] { ".tbl", ".lst" })
		{
			IReadOnlyList<string> extra = content.Source.Paths("", ext);
			int eok = 0, efail = 0;
			foreach (string p2 in extra)
			{
				try { content.Source.Read(p2); eok++; }
				catch (Exception ex2) { efail++; string k2 = ex2.GetType().Name; errors[k2] = errors.TryGetValue(k2, out int c2) ? c2 + 1 : 1; }
			}
			log?.Write(ProtocolLogLevel.Info, "SYSINDEX", $"全量 {ext} 解析：total={extra.Count} ok={eok} fail={efail}", null);
		}
		string shapeText = string.Join(" ", shapes.OrderByDescending(kv => kv.Value).Select(kv => kv.Key + "=" + kv.Value));
		log?.Write(ProtocolLogLevel.Info, "SYSINDEX",
			$"全量 .etc 解析完成：total={every.Count} ok={ok} fail={fail} sections={sections} shapes=[{shapeText}] errors=[{err}]", null);
	}

	/// <summary>按 token 形态分类：section（有 [label]）/ list（id→字符串成对）/ rows（纯数值行）/ empty / raw。</summary>
	private static string ClassifyShape(IReadOnlyList<PvfToken> tokens, int labels)
	{
		if (tokens.Count == 0)
		{
			return "empty";
		}
		if (labels > 0)
		{
			return "section";
		}
		bool hasText = false;
		bool hasInt = false;
		int pairs = 0;
		for (int i = 0; i < tokens.Count && i < 200; i++)
		{
			if (tokens[i].IsInteger)
			{
				hasInt = true;
				if (i + 1 < tokens.Count && !tokens[i + 1].IsInteger &&
					(tokens[i + 1].Text?.Contains('.') ?? false))
				{
					pairs++;
				}
			}
			else if (!string.IsNullOrWhiteSpace(tokens[i].Text))
			{
				hasText = true;
			}
		}
		if (pairs >= 2 && hasText)
		{
			return "list";
		}
		if (hasInt && !hasText)
		{
			return "rows";
		}
		if (hasInt && hasText)
		{
			return "rows+text";
		}
		return "raw";
	}

	internal static bool Truthy(string? value, bool fallback)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return fallback;
		}
		return value.Trim().ToLowerInvariant() switch
		{
			"0" or "false" or "no" or "off" => false,
			_ => true
		};
	}
}
