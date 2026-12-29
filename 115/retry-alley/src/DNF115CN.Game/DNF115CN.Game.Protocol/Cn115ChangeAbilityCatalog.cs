using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 装备变更属性表（etc/changeability/**）专用解析器。
///
/// 为什么不能用通用 Sections()：changeability.etc 是「重复 [info] 块」，
/// 块内 [option] 是行内值（部分 + 6 个整数），[material item] 是按 [部位] 分组的变长元组。
/// 通用解析只能给出扁平标签序列，块边界与分组都会丢。
///
/// 实测结构（我们的 Script.pvf，2026-11-26）：
///   [info]
///     [change ability type] change epic
///     [option] weapon 1 0 100 0 1 1 1
///     [material item] [weapon] 2 10319615 165 0 20000 [pants] 2
///   [/info]
/// </summary>
public sealed class Cn115ChangeAbilityCatalog
{
	public sealed record Option(string Part, int[] Values);

	public sealed record Material(string Part, int[] Values);

	public sealed record Entry(string Type, IReadOnlyList<Option> Options, IReadOnlyList<Material> Materials, string SourcePath);

	private readonly Dictionary<string, Entry> byPath;

	private Cn115ChangeAbilityCatalog(Dictionary<string, Entry> byPath)
	{
		this.byPath = byPath;
	}

	public int Count => byPath.Count;

	public Entry? Find(string path)
	{
		return byPath.TryGetValue(path.Replace('\\', '/').Trim('/').ToLowerInvariant(), out Entry? e) ? e : null;
	}

	public static Cn115ChangeAbilityCatalog ParseAll(PvfContentSource source, IProtocolLog? log)
	{
		Dictionary<string, Entry> map = new Dictionary<string, Entry>(StringComparer.Ordinal);
		int fail = 0;
		int entries = 0;
		foreach (string path in source.Paths("etc/changeability/", ".etc"))
		{
			try
			{
				Entry e = Parse(source.Read(path), path);
				if (!string.IsNullOrEmpty(e.Type))
				{
					map[path] = e;
					entries += e.Options.Count + e.Materials.Count;
				}
			}
			catch (Exception ex)
			{
				fail++;
				log?.Write(ProtocolLogLevel.Warn, "CHANGEABILITY", $"{path} 解析失败：{ex.GetType().Name}: {ex.Message}", null);
			}
		}
		int paramsOk = 0;
		int paramsFail = 0;
		int effects = 0;
		foreach (string path in source.Paths("etc/changeability/changeability/", ".etc"))
		{
			try
			{
				IReadOnlyList<PvfSection> secs = PvfTokens.Sections(source.Read(path), quotedLabels: false);
				effects += ParseParameter(secs).Count;
				paramsOk++;
			}
			catch (Exception ex)
			{
				paramsFail++;
				log?.Write(ProtocolLogLevel.Warn, "CHANGEABILITY", $"参数脚本 {path} 失败：{ex.GetType().Name}: {ex.Message}", null);
			}
		}
		log?.Write(ProtocolLogLevel.Info, "CHANGEABILITY",
			$"专用解析：main records={map.Count} fail={fail} options+materials={entries} | param scripts ok={paramsOk} fail={paramsFail} effects={effects}", null);
		return new Cn115ChangeAbilityCatalog(map);
	}

	public static Entry Parse(IReadOnlyList<PvfToken> tokens, string sourcePath)
	{
		IReadOnlyList<PvfSection> sections = PvfTokens.Sections(tokens, quotedLabels: false);
		string type = string.Empty;
		List<Option> options = new List<Option>();
		List<Material> materials = new List<Material>();
		bool inInfo = false;
		foreach (PvfSection s in sections)
		{
			if (s.Name == "info")
			{
				inInfo = true;
				continue;
			}
			if (s.Name == "/info")
			{
				inInfo = false;
				continue;
			}
			if (!inInfo)
			{
				continue;
			}
			if (s.Name == "change ability type")
			{
				type = s.Values.FirstOrDefault()?.Text ?? string.Empty;
				continue;
			}
			if (s.Name.StartsWith("option", StringComparison.Ordinal))
			{
				Option? o = ReadOption(s);
				if (o != null)
				{
					options.Add(o);
				}
				continue;
			}
			if (s.Name.EndsWith("material item", StringComparison.Ordinal))
			{
				materials.AddRange(ReadMaterials(s, s.Name));
			}
		}
		return new Entry(type, options, materials, sourcePath);
	}

	/// <summary>参数脚本：等 changeability/changeability/** 下的 if/then 效果脚本。</summary>
	public static IReadOnlyList<(string Stat, int Value)> ParseParameter(IReadOnlyList<PvfSection> sections)
	{
		List<(string, int)> list = new List<(string, int)>();
		foreach (PvfSection s in sections)
		{
			if (s.Name == "stat by condition")
			{
				string? stat = s.Values.FirstOrDefault(v => !v.IsInteger)?.Text;
				int[] nums = s.Values.Where(v => v.IsInteger).Select(v => v.Bits).ToArray();
				if (stat != null && nums.Length > 0)
				{
					list.Add((stat, nums[0]));
				}
			}
		}
		return list;
	}

	private static Option? ReadOption(PvfSection s)
	{
		PvfToken? part = s.Values.FirstOrDefault(v => !v.IsInteger);
		if (part?.Text == null)
		{
			return null;
		}
		int[] nums = s.Values.Where(v => v.IsInteger).Select(v => v.Bits).ToArray();
		return new Option(part.Text, nums);
	}

	private static IEnumerable<Material> ReadMaterials(PvfSection s, string kind)
	{
		List<Material> list = new List<Material>();
		string? part = null;
		List<int> nums = new List<int>();
		foreach (PvfToken v in s.Values)
		{
			if (!v.IsInteger)
			{
				if (part != null && nums.Count > 0)
				{
					list.Add(new Material(part, nums.ToArray()));
				}
				part = v.Text;
				nums = new List<int>();
			}
			else
			{
				nums.Add(v.Bits);
			}
		}
		if (part != null && nums.Count > 0)
		{
			list.Add(new Material(part, nums.ToArray()));
		}
		return list;
	}
}
