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
 * 按名字取表的数据层（T7 customability / T8 changeability）
 * ============================================================================
 * 这几个系统的组织方式和 newrandomoption 不同：不是「一个 id 一张表」，
 * 而是按名字分文件，例如：
 *   etc/changeability/changeability/<组>/absol_dam1.etc
 *   etc/customability/amalgamationenchant/<组>/siroco_inc_dam1_1.etc
 * 根目录下还有一张索引表（changeability.etc / amalgamationenchant.etc）。
 *
 * 设计同 T6：一次枚举建「相对名 → 路径」索引，按需 Load + Build，失败单独剔除；
 * 不预加载（changeability 5,069 张、customability 1,570 张）。
 * 键 = 去掉前缀与 .etc 的相对路径（小写、正斜杠）。
 * ============================================================================
 */
public static class PvfNamedTableCatalog
{
	public sealed record Entry(string Name, string Path, PvfSectionNode Root, int SectionCount, int LeafCount)
	{
		public IReadOnlyList<string> TopLabels =>
			Root.Children.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
	}

	private static readonly ConcurrentDictionary<string, Lazy<IReadOnlyDictionary<string, string>>> Indexes = new();
	private static readonly ConcurrentDictionary<string, Lazy<Entry?>> Entries = new();

	private static string Normalize(string name)
		=> name.Replace('\\', '/').Trim('/').ToLowerInvariant();

	/// <summary>相对名 → 表路径（按 指纹+前缀 缓存）。</summary>
	public static IReadOnlyDictionary<string, string> IndexOf(PvfGameContent content, string prefix)
	{
		string key = content.Source.Fingerprint + "|" + prefix;
		return Indexes.GetOrAdd(key, _ => new Lazy<IReadOnlyDictionary<string, string>>(() =>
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

	/// <summary>按相对名取表；不存在或解析失败返回 null。</summary>
	public static Entry? TryGet(PvfGameContent content, string prefix, string name, IProtocolLog? log = null)
	{
		string norm = Normalize(name);
		IReadOnlyDictionary<string, string> map = IndexOf(content, prefix);
		if (!map.TryGetValue(norm, out string? path))
		{
			return null;
		}
		string key = content.Source.Fingerprint + "|" + prefix + "|" + norm;
		Lazy<Entry?> lazy = Entries.GetOrAdd(key, _ => new Lazy<Entry?>(() =>
		{
			try
			{
				IReadOnlyList<PvfSection>? sections = PvfSectionTables.Load(content, path);
				if (sections == null)
				{
					return null;
				}
				PvfSectionNode root = PvfSectionTree.Build(sections);
				int leaves = PvfSectionTree.Leaves(root).Count();
				return new Entry(norm, path, root, sections.Count, leaves);
			}
			catch (Exception ex) when (ex is IOException || ex is InvalidDataException)
			{
				log?.Write(ProtocolLogLevel.Warn, "SYSTABLE", $"{prefix} {norm} 解析失败：{ex.GetType().Name}: {ex.Message}", null);
				return null;
			}
		}));
		try
		{
			Entry? entry = lazy.Value;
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

	/// <summary>启动自检：报表数 + 解析一张指定样本（通常是根索引表）。</summary>
	public static void WarmUp(IProtocolLog? log, string prefix, string sampleName, string tag)
	{
		PvfGameContent? content = PvfGameContent.Current;
		if (content == null)
		{
			return;
		}
		try
		{
			IReadOnlyDictionary<string, string> map = IndexOf(content, prefix);
			log?.Write(ProtocolLogLevel.Info, tag, $"{prefix} 索引完成：tables={map.Count}", null);
			Entry? sample = TryGet(content, prefix, sampleName, log);
			if (sample != null)
			{
				log?.Write(ProtocolLogLevel.Info, tag,
					$"样本 {sample.Name} sections={sample.SectionCount} leaves={sample.LeafCount} " +
					$"顶层=[{string.Join(",", sample.TopLabels)}]", null);
			}
			else
			{
				log?.Write(ProtocolLogLevel.Warn, tag, $"样本 {sampleName} 未解析", null);
			}
		}
		catch (Exception ex)
		{
			log?.Write(ProtocolLogLevel.Warn, tag, $"{prefix} 索引失败：{ex.GetType().Name}: {ex.Message}", null);
		}
	}
}
