using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 2026-11-26：按系统落专用解析（不用通用 Sections 通吃）。
/// 覆盖：
///   · etc/newrandomoption/**           每件装备的随机选项脚本（[parameter]/[if]/[then]）
///   · etc/customability/**             合成附魔：主表 + 子脚本（[grade]/[rate]/[custom grade] + if/then）
///   · etc/115lvability/**.cos          [infos]/[info]/[group]/[conversion group]/[required item]
///   · etc/itemdictionary/**.etc        [base table] id→index 对
/// 只做结构与字段抽取，业务语义由消费方决定。
/// </summary>
public static class Cn115PvfSystems2026
{
	public sealed record Effect(string Stat, int Value);

	public sealed record Script(string Path, string? Grade, int? Rate, string? CustomGrade, int Time, IReadOnlyList<Effect> Effects);

	public static IReadOnlyList<Effect> Effects(IReadOnlyList<PvfSection> sections)
	{
		List<Effect> list = new List<Effect>();
		foreach (PvfSection s in sections)
		{
			if (s.Name != "stat by condition")
			{
				continue;
			}
			string? stat = s.Values.FirstOrDefault(v => !v.IsInteger)?.Text;
			int[] nums = s.Values.Where(v => v.IsInteger).Select(v => v.Bits).ToArray();
			if (stat != null && nums.Length > 0)
			{
				list.Add(new Effect(stat, nums[0]));
			}
		}
		return list;
	}

	public static Script ParseScript(string path, IReadOnlyList<PvfSection> sections)
	{
		string? grade = null;
		string? custom = null;
		int? rate = null;
		int time = 0;
		foreach (PvfSection s in sections)
		{
			switch (s.Name)
			{
				case "grade":
					grade = s.Values.FirstOrDefault()?.Text ?? s.Values.FirstOrDefault()?.Bits.ToString();
					break;
				case "custom grade":
					custom = s.Values.FirstOrDefault()?.Text;
					break;
				case "rate":
					rate = s.Values.FirstOrDefault(v => v.IsInteger)?.Bits;
					break;
				case "time":
					time = s.Values.FirstOrDefault(v => v.IsInteger)?.Bits ?? 0;
					break;
			}
		}
		return new Script(path, grade, rate, custom, time, Effects(sections));
	}

	public static void WarmUp(PvfContentSource source, IProtocolLog? log)
	{
		ParseScripts(source, log, "etc/newrandomoption/", "NEWRANDOMOPTION");
		ParseScripts(source, log, "etc/customability/", "CUSTOMABILITY");
		ParseLvAbility(source, log);
		ParseItemDictionary(source, log);
		foreach ((string prefix, string tag) in new[]
		{
			("etc/fixability/", "FIXABILITY"), ("etc/equipmentspecificity/", "EQUIPSPEC"),
			("etc/gcontents/", "GCONTENTS"), ("etc/chn_compound/", "CHNCOMPOUND"),
			("etc/chn_avatarmarket/", "CHNAVATARMARKET"), ("etc/pvparcade/", "PVPARCADE"),
			("etc/pvppracticecombo/", "PVPPRACTICE"), ("etc/raid/", "RAID"),
			("etc/avatardisjoint/", "AVATARDISJOINT"), ("etc/pvprevisiontable/", "PVPREVISION"),
			("etc/randomoption/", "RANDOMOPTION"),
		})
		{
			ParseMisc(source, log, prefix, tag);
		}
	}

	private static void ParseScripts(PvfContentSource source, IProtocolLog? log, string prefix, string tag)
	{
		int ok = 0;
		int fail = 0;
		int effects = 0;
		int withGrade = 0;
		foreach (string path in source.Paths(prefix, ".etc"))
		{
			try
			{
				IReadOnlyList<PvfSection> secs = PvfTokens.Sections(source.Read(path), quotedLabels: false);
				Script s = ParseScript(path, secs);
				effects += s.Effects.Count;
				if (s.Grade != null)
				{
					withGrade++;
				}
				ok++;
			}
			catch (Exception ex)
			{
				fail++;
				if (fail <= 5)
				{
					log?.Write(ProtocolLogLevel.Warn, tag, $"{path} 失败：{ex.GetType().Name}: {ex.Message}", null);
				}
			}
		}
		log?.Write(ProtocolLogLevel.Info, tag, $"专用解析：files ok={ok} fail={fail} effects={effects} graded={withGrade}", null);
	}

	private static void ParseLvAbility(PvfContentSource source, IProtocolLog? log)
	{
		int ok = 0;
		int fail = 0;
		int infos = 0;
		int groups = 0;
		int required = 0;
		int effects = 0;
		foreach (string path in source.Paths("etc/115lvability/", ".cos").Concat(source.Paths("etc/115lvability/", ".etc")))
		{
			try
			{
				IReadOnlyList<PvfSection> secs = PvfTokens.Sections(source.Read(path), quotedLabels: false);
				infos += secs.Count(s => s.Name == "info");
				groups += secs.Count(s => s.Name == "group");
				required += secs.Count(s => s.Name == "required item");
				effects += Effects(secs).Count;
				ok++;
			}
			catch (Exception ex)
			{
				fail++;
				if (fail <= 5)
				{
					log?.Write(ProtocolLogLevel.Warn, "115LVABILITY", $"{path} 失败：{ex.GetType().Name}: {ex.Message}", null);
				}
			}
		}
		log?.Write(ProtocolLogLevel.Info, "115LVABILITY", $"专用解析：files ok={ok} fail={fail} info={infos} group={groups} required={required} effects={effects}", null);
	}

	/// <summary>其余系统：只做「文件能读 + 结构能量化」，字段语义留给消费方逐系统接。</summary>
	private static void ParseMisc(PvfContentSource source, IProtocolLog? log, string prefix, string tag)
	{
		int ok = 0;
		int fail = 0;
		long leaves = 0;
		foreach (string path in source.Paths(prefix, ".etc"))
		{
			try
			{
				IReadOnlyList<PvfSection> secs = PvfTokens.Sections(source.Read(path), quotedLabels: false);
				leaves += secs.Sum(x => x.Values.Count);
				ok++;
			}
			catch (Exception ex)
			{
				fail++;
				if (fail <= 3)
				{
					log?.Write(ProtocolLogLevel.Warn, tag, $"{path} 失败：{ex.GetType().Name}: {ex.Message}", null);
				}
			}
		}
		log?.Write(ProtocolLogLevel.Info, tag, $"结构解析：files ok={ok} fail={fail} leaves={leaves}", null);
	}

	private static void ParseItemDictionary(PvfContentSource source, IProtocolLog? log)
	{
		int ok = 0;
		int fail = 0;
		int pairs = 0;
		foreach (string path in source.Paths("etc/itemdictionary/", ".etc"))
		{
			try
			{
				IReadOnlyList<PvfSection> secs = PvfTokens.Sections(source.Read(path), quotedLabels: false);
				foreach (PvfSection s in secs)
				{
					if (s.Name != "base table")
					{
						continue;
					}
					pairs += s.Values.Count(v => v.IsInteger) / 2;
				}
				ok++;
			}
			catch (Exception ex)
			{
				fail++;
				if (fail <= 5)
				{
					log?.Write(ProtocolLogLevel.Warn, "ITEMDICTIONARY", $"{path} 失败：{ex.GetType().Name}: {ex.Message}", null);
				}
			}
		}
		log?.Write(ProtocolLogLevel.Info, "ITEMDICTIONARY", $"专用解析：files ok={ok} fail={fail} basePairs={pairs}", null);
	}
}
