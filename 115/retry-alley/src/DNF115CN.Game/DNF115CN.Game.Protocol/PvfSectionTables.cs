#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 系统表按需加载（不预加载）
 * ============================================================================
 * 实测（2026-11-24）：单表读取 ≈1.75ms；changeability 有 5,069 张，
 * 全量预加载 ≈9s，会拖慢启动。因此：
 *   · 启动只建路径索引（PvfSystemTableIndex，35ms）
 *   · 某个系统第一次被访问时才读它的表，并缓存
 *
 * 只有 section 形态（有 [label]）走这里；list / rows+text / empty 三种形态
 * 由各自专用读取器处理（见 PvfSystemTableIndex.ClassifyShape 的结论）。
 * ============================================================================
 */
public static class PvfSectionTables
{
	/// <summary>系统前缀 → 该系统的表路径（首次访问时填充）。</summary>
	private static readonly ConcurrentDictionary<string, Lazy<IReadOnlyList<string>>> Index = new();

	/// <summary>单表缓存：path → sections。</summary>
	private static readonly ConcurrentDictionary<string, Lazy<IReadOnlyList<PvfSection>>> Tables = new();

	/// <summary>缓存键与读取参数统一规范化：反斜杠→斜杠、去首尾斜杠、小写。</summary>
	private static string NormalizePath(string path)
		=> path.Replace('\\', '/').Trim('/').ToLowerInvariant();

	public static IReadOnlyList<string> PathsOf(PvfGameContent content, string systemPrefix)
	{
		string prefix = NormalizePath(systemPrefix);
		if (prefix.Length != 0)
		{
			prefix += "/";
		}
		string key = content.Source.Fingerprint + "|" + prefix;
		Lazy<IReadOnlyList<string>> lazy = Index.GetOrAdd(key, _ => new Lazy<IReadOnlyList<string>>(
			() => content.Source.Paths(prefix, ".etc")));
		try
		{
			return lazy.Value;
		}
		catch
		{
			EvictExact(Index, key, lazy);
			throw;
		}
	}

	public static IReadOnlyList<PvfSection>? Load(PvfGameContent content, string path)
	{
		string normalized = NormalizePath(path);
		string key = content.Source.Fingerprint + "|" + normalized;
		Lazy<IReadOnlyList<PvfSection>> lazy = Tables.GetOrAdd(key, _ => new Lazy<IReadOnlyList<PvfSection>>(
			() => PvfTokens.Sections(content.Source.Read(normalized), quotedLabels: false)));
		try
		{
			return lazy.Value;
		}
		catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is PvfFormatException)
		{
			EvictExact(Tables, key, lazy);
			return null;
		}
		catch
		{
			EvictExact(Tables, key, lazy);
			throw;
		}
	}

	/// <summary>只在缓存里仍是同一个 Lazy 时移除；用于「不缓存失败结果」（P0-3/P1-1）。</summary>
	public static void EvictExact<T>(ConcurrentDictionary<string, Lazy<T>> cache, string key, Lazy<T> expected)
	{
		((ICollection<KeyValuePair<string, Lazy<T>>>)cache).Remove(new KeyValuePair<string, Lazy<T>>(key, expected));
	}

	/// <summary>启动自检：只读一张表，证明按需路径可用，并给出单表耗时。</summary>
	public static void Probe(IProtocolLog? log, string path)
	{
		try
		{
			PvfGameContent? content = PvfGameContent.Current;
			if (content == null)
			{
				return;
			}
			if (!content.Source.Contains(path))
			{
				log?.Write(ProtocolLogLevel.Info, "SECTBL", $"样本不存在：{path}", null);
				return;
			}
			Stopwatch sw = Stopwatch.StartNew();
			IReadOnlyList<PvfSection>? secs = Load(content, path);
			sw.Stop();
			if (secs == null)
			{
				log?.Write(ProtocolLogLevel.Warn, "SECTBL", $"读取失败：{path}", null);
				return;
			}
			log?.Write(ProtocolLogLevel.Info, "SECTBL",
				$"按需读取 {path.Split('/').Last()} sections={secs.Count} 耗时={sw.ElapsedMilliseconds}ms " +
				$"首字段=[{string.Join(",", secs.Take(8).Select(s => s.Name))}]", null);
		}
		catch (Exception ex)
		{
			log?.Write(ProtocolLogLevel.Warn, "SECTBL", $"自检异常（已吞）：{ex.GetType().Name}: {ex.Message}", null);
		}
	}
}
