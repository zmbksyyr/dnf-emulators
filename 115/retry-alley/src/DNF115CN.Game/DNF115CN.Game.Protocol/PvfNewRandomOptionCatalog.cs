#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * newrandomoption（新随机属性）数据层 —— T6 修订
 * ============================================================================
 * 主 PVF：etc/newrandomoption/ 共 2,432 张 .etc。实测命名并不统一：
 *   newrandomoption_p_N.etc        1,058
 *   newrandomoption_r_N.etc          610
 *   N_newrandomoption_p.etc          264
 *   N_amalgamationoption_p.etc       244
 *   control_N_N / utility_N_N / skill_N_N …  各 20
 *   260806_michaela_soleequipment/N_option.etc  12
 * 因此【不按文件名推 id】，索引键 = 相对路径；命名模式只统计，不赋业务语义。
 *
 * 取表：按相对名 Load + Build，成功缓存；失败精确剔除，不预处理全表。
 * ============================================================================
 */
public static class PvfNewRandomOptionCatalog
{
	public const string RootPrefix = "etc/newrandomoption/";

	public sealed record Entry(string Name, string Path, PvfSectionNode Root, int SectionCount, int LeafCount)
	{
		public IReadOnlyList<string> TopLabels =>
			Root.Children.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
	}

	private static readonly ConcurrentDictionary<string, Lazy<IReadOnlyDictionary<string, string>>> Indexes = new();
	private static readonly ConcurrentDictionary<string, Lazy<Entry?>> Entries = new();
	private static readonly ConcurrentDictionary<string, Lazy<IReadOnlyDictionary<int, string>>> DescriptionCache = new();

	private static string Normalize(string name)
		=> name.Replace('\\', '/').Trim('/').ToLowerInvariant();

	/// <summary>相对名（不含前缀与 .etc）→ 表路径。</summary>
	public static IReadOnlyDictionary<string, string> IndexOf(PvfGameContent content)
	{
		string key = content.Source.Fingerprint;
		return Indexes.GetOrAdd(key, _ => new Lazy<IReadOnlyDictionary<string, string>>(() =>
		{
			Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (string path in content.Source.Paths(RootPrefix, ".etc"))
			{
				string rel = path.Substring(RootPrefix.Length);
				if (rel.EndsWith(".etc", StringComparison.OrdinalIgnoreCase))
				{
					rel = rel.Substring(0, rel.Length - 4);
				}
				map[Normalize(rel)] = path;
			}
			return map;
		})).Value;
	}

	/// <summary>按相对名取表（例 "newrandomoption/newrandomoption_p_1"）。</summary>
	public static Entry? TryGet(PvfGameContent content, string name, IProtocolLog? log = null)
	{
		string norm = Normalize(name);
		IReadOnlyDictionary<string, string> map = IndexOf(content);
		if (!map.TryGetValue(norm, out string? path))
		{
			return null;
		}
		string key = content.Source.Fingerprint + "|" + norm;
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
				log?.Write(ProtocolLogLevel.Warn, "NEWRANDOM", $"{norm} 解析失败：{ex.GetType().Name}: {ex.Message}", null);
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


	/// <summary>Labels keyed by the current PVF list IDs for the custom-option selection API.</summary>
	public static IReadOnlyDictionary<int, string> Descriptions(PvfGameContent content)
	{
		string key = content.Source.Fingerprint;
		Lazy<IReadOnlyDictionary<int, string>> lazy = DescriptionCache.GetOrAdd(key,
			_ => new Lazy<IReadOnlyDictionary<int, string>>(() => ReadDescriptions(content)));
		try
		{
			return lazy.Value;
		}
		catch
		{
			PvfSectionTables.EvictExact(DescriptionCache, key, lazy);
			throw;
		}
	}

	private static IReadOnlyDictionary<int, string> ReadDescriptions(PvfGameContent content)
	{
		Dictionary<int, string> labels = new();
		PvfStringTable strings = new(content.Documents);
		foreach ((int id, string relative) in PvfTokens.List(content.Source.Read(RootPrefix + "newrandomoption.lst")))
		{
			string path = relative.Replace('\\', '/').ToLowerInvariant();
			if (!content.Source.Contains(path))
			{
				path = RootPrefix + path;
			}
			if (!content.Source.Contains(path))
			{
				continue;
			}
			// Description tokens are flat labels. Some valid option scripts have
			// unmatched gameplay containers, so their text uses the flat reader.
			JsonElement sections = PvfDocuments.Sections(content.Documents.Tokens(path));
			foreach (string label in new[] { "[basic explain]", "[detail explain]" })
			{
				if (!sections.TryGetProperty(label, out JsonElement rows))
				{
					continue;
				}
				string text = string.Join("\n", rows.EnumerateArray()
					.SelectMany(row => row.EnumerateArray())
					.Where(token => token.ValueKind == JsonValueKind.String)
					.Select(token => token.GetString()));
				if (!string.IsNullOrWhiteSpace(text))
				{
					labels[id] = strings.Expand(text).Replace("\\n", "\n").Replace("%%", "%");
					break;
				}
			}
		}
		return new ReadOnlyDictionary<int, string>(labels);
	}

	/// <summary>把相对名归到命名模式（只用于统计，不解释语义）。</summary>
	private static string ShapeOf(string name)
	{
		string file = name.Split('/').Last();
		int digits = 0;
		while (digits < file.Length && char.IsDigit(file[digits]))
		{
			digits++;
		}
		if (digits > 0 && file.Length > digits && file[digits] == '_')
		{
			return "#_" + file.Substring(digits + 1);
		}
		int start = -1;
		for (int i = file.Length - 1; i >= 0; i--)
		{
			if (char.IsDigit(file[i]))
			{
				start = i;
				continue;
			}
			break;
		}
		if (start > 0 && file[start - 1] == '_')
		{
			return file.Substring(0, start) + "#";
		}
		return file;
	}

	/// <summary>启动自检：报总数、目录分布、命名模式分布，并解析一条样本。</summary>
	public static void WarmUp(IProtocolLog? log)
	{
		PvfGameContent? content = PvfGameContent.Current;
		if (content == null)
		{
			return;
		}
		try
		{
			IReadOnlyDictionary<string, string> map = IndexOf(content);
			log?.Write(ProtocolLogLevel.Info, "NEWRANDOM", $"{RootPrefix} 索引完成：tables={map.Count}", null);

			string byDir = string.Join(", ", map.Keys
				.GroupBy(k => k.Contains('/') ? k.Substring(0, k.LastIndexOf('/')) : "(root)")
				.OrderByDescending(g => g.Count())
				.Take(5)
				.Select(g => g.Key + "=" + g.Count()));
			log?.Write(ProtocolLogLevel.Info, "NEWRANDOM", $"目录分布：{byDir}", null);

			string byShape = string.Join(", ", map.Keys
				.GroupBy(ShapeOf)
				.OrderByDescending(g => g.Count())
				.Take(6)
				.Select(g => g.Key + "=" + g.Count()));
			log?.Write(ProtocolLogLevel.Info, "NEWRANDOM", $"命名模式：{byShape}", null);

			string sample = map.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? string.Empty;
			if (sample.Length > 0)
			{
				Entry? e = TryGet(content, sample, log);
				if (e != null)
				{
					log?.Write(ProtocolLogLevel.Info, "NEWRANDOM",
						$"样本 {e.Name} sections={e.SectionCount} leaves={e.LeafCount} 顶层=[{string.Join(",", e.TopLabels)}]", null);
				}
			}
		}
		catch (Exception ex)
		{
			log?.Write(ProtocolLogLevel.Warn, "NEWRANDOM", $"索引失败：{ex.GetType().Name}: {ex.Message}", null);
		}
	}
}
