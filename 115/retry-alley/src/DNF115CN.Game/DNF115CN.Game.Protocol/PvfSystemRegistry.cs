#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 主 PVF 全系统注册表（T10）
 * ============================================================================
 * 目标：把 etc/ 下所有 .etc 表按「系统」纳入可寻址索引，而不是逐个系统硬编码。
 *
 * 事实（主 PVF 实测）：etc/ 下 12,280 张 .etc，分布在 97 个系统目录。
 * 做法：一次 Paths("etc/", ".etc") 枚举 → 按第二段目录分组 → 每组建「相对名 → 路径」。
 *      不预加载表内容；取表仍走 PvfSectionTables 的按需 Load + 失败剔除。
 *
 * 不做的事：不推断字段语义、不给系统起业务名、不猜 id 规则。
 * ============================================================================
 */
public static class PvfSystemRegistry
{
	public const string EtcRoot = "etc/";

	/// <summary>一个系统目录：前缀、表数、样本路径。</summary>
	public sealed record SystemInfo(string Name, string Prefix, int TableCount, string SamplePath);

	public sealed record TableEntry(string System, string Name, string Path, PvfSectionNode Root, int SectionCount, int LeafCount)
	{
		public IReadOnlyList<string> TopLabels =>
			Root.Children.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
	}

	private static readonly ConcurrentDictionary<string, Lazy<IReadOnlyList<SystemInfo>>> Systems
		= new();
	private static readonly ConcurrentDictionary<string, Lazy<IReadOnlyDictionary<string, string>>> Names
		= new();
	private static readonly ConcurrentDictionary<string, Lazy<TableEntry?>> Entries = new();

	private static string Normalize(string s)
		=> s.Replace('\\', '/').Trim('/').ToLowerInvariant();

	/// <summary>etc/ 下按第二段目录分组（一次枚举，按指纹缓存）。</summary>
	public static IReadOnlyList<SystemInfo> SystemsOf(PvfGameContent content)
	{
		string key = content.Source.Fingerprint;
		return Systems.GetOrAdd(key, _ => new Lazy<IReadOnlyList<SystemInfo>>(() =>
		{
			Dictionary<string, List<string>> groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
			foreach (string path in content.Source.Paths(EtcRoot, ".etc"))
			{
				string rel = path.Substring(EtcRoot.Length);
				int slash = rel.IndexOf('/');
				string sys = slash > 0 ? rel.Substring(0, slash) : "(root)";
				if (!groups.TryGetValue(sys, out List<string>? list))
				{
					groups[sys] = list = new List<string>();
				}
				list.Add(path);
			}
			return groups
				.OrderByDescending(g => g.Value.Count)
				.ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
				.Select(g => new SystemInfo(
					g.Key,
					g.Key == "(root)" ? EtcRoot : EtcRoot + g.Key + "/",
					g.Value.Count,
					g.Value.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).First()))
				.ToArray();
		})).Value;
	}

	/// <summary>某系统下的相对名 → 路径。</summary>
	public static IReadOnlyDictionary<string, string> NamesOf(PvfGameContent content, string system)
	{
		SystemInfo? info = SystemsOf(content).FirstOrDefault(s => string.Equals(s.Name, system, StringComparison.OrdinalIgnoreCase));
		string prefix = info?.Prefix ?? Normalize(EtcRoot + system) + "/";
		string key = content.Source.Fingerprint + "|" + prefix;
		return Names.GetOrAdd(key, _ => new Lazy<IReadOnlyDictionary<string, string>>(() =>
		{
			Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (string path in content.Source.Paths(prefix, ".etc"))
			{
				string rel = path.Substring(prefix.Length);
				if (rel.EndsWith(".etc", StringComparison.OrdinalIgnoreCase))
				{
					rel = rel.Substring(0, rel.Length - 4);
				}
				map[Normalize(rel)] = path;
			}
			return map;
		})).Value;
	}

	/// <summary>按「系统 + 相对名」取表。</summary>
	public static TableEntry? TryGet(PvfGameContent content, string system, string name, IProtocolLog? log = null)
	{
		string norm = Normalize(name);
		IReadOnlyDictionary<string, string> map = NamesOf(content, system);
		if (!map.TryGetValue(norm, out string? path))
		{
			return null;
		}
		string key = content.Source.Fingerprint + "|" + Normalize(system) + "|" + norm;
		Lazy<TableEntry?> lazy = Entries.GetOrAdd(key, _ => new Lazy<TableEntry?>(() =>
		{
			try
			{
				IReadOnlyList<PvfSection>? sections = PvfSectionTables.Load(content, path);
				if (sections == null)
				{
					return null;
				}
				PvfSectionNode root = PvfSectionTree.Build(sections);
				return new TableEntry(Normalize(system), norm, path, root, sections.Count,
					PvfSectionTree.Leaves(root).Count());
			}
			catch (Exception ex) when (ex is IOException || ex is InvalidDataException)
			{
				log?.Write(ProtocolLogLevel.Warn, "SYSTEMS", $"{system}/{norm} 解析失败：{ex.GetType().Name}: {ex.Message}", null);
				return null;
			}
		}));
		try
		{
			TableEntry? entry = lazy.Value;
			if (entry == null)
			{
				PvfSectionTables.EvictExact(Entries, key, lazy);
			}
			return entry;
		}
		catch
		{
			PvfSectionTables.EvictExact(Entries, key, lazy);
			throw;
		}
	}

	/// <summary>启动自检：报系统数、表总数、前 8 个系统；并解析一条样本。</summary>
	public static void WarmUp(IProtocolLog? log)
	{
		PvfGameContent? content = PvfGameContent.Current;
		if (content == null)
		{
			return;
		}
		try
		{
			IReadOnlyList<SystemInfo> systems = SystemsOf(content);
			int total = systems.Sum(s => s.TableCount);
			log?.Write(ProtocolLogLevel.Info, "SYSTEMS",
				$"{EtcRoot} 全系统：systems={systems.Count} tables={total}", null);
			string top = string.Join(", ", systems.Take(8).Select(s => s.Name + "=" + s.TableCount));
			log?.Write(ProtocolLogLevel.Info, "SYSTEMS", $"前 8 个系统：{top}", null);

			SystemInfo? first = systems.FirstOrDefault(s => s.Name != "(root)");
			if (first != null)
			{
				string sampleName = first.SamplePath.Substring(first.Prefix.Length);
				if (sampleName.EndsWith(".etc", StringComparison.OrdinalIgnoreCase))
				{
					sampleName = sampleName.Substring(0, sampleName.Length - 4);
				}
				TableEntry? e = TryGet(content, first.Name, sampleName, log);
				if (e != null)
				{
					log?.Write(ProtocolLogLevel.Info, "SYSTEMS",
						$"样本 {e.System}/{e.Name} sections={e.SectionCount} leaves={e.LeafCount} 顶层=[{string.Join(",", e.TopLabels)}]", null);
				}
			}
		}
		catch (Exception ex)
		{
			log?.Write(ProtocolLogLevel.Warn, "SYSTEMS", $"索引失败：{ex.GetType().Name}: {ex.Message}", null);
		}
	}
}
