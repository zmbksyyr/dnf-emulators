#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 非 section 形态表的读取器（P0-2 修订版，2026-11-24 按 Codex 方案重写）
 * ============================================================================
 * 静态取证（2026-11-24）：
 *   chn_compound(20) / pvparcade(18)  → list  ：`1 `X.etc` 2 `Y.etc``（id → 路径）
 *   itemdictionary(24)               → rows+text：数字列 + 中文名，无标签（6.4MB）
 *   independentdrop(161)             → empty ：样本 0 字节
 *
 * 旧实现的两个毛病（已由隔离探针复现）：
 *   · ReadRows 跳过空值、按「非空值计数」切列 —— 一列空就整行错位；
 *   · ReadPairs 遇到不是整数/字符串的组合就 continue 猜过去，且异常一律吞成空表。
 * 新实现：列数不整除、行内出现 section 标签、成对结构非法、id 重复 —— 全部显式报错。
 * ============================================================================
 */
public static class PvfFlatTables
{
	public sealed record Pair(int Id, string Value);

	/// <summary>list 形态：整数 → 紧随其后的字符串（路径/名字）。结构非法即报错。</summary>
	public static IReadOnlyList<Pair> ReadPairs(PvfGameContent content, string path)
	{
		IReadOnlyList<PvfToken> tokens = content.Source.Read(path);
		if (tokens.Count % 2 != 0)
		{
			throw new InvalidDataException($"odd pair token count: {path}");
		}
		List<Pair> result = new List<Pair>();
		HashSet<int> ids = new HashSet<int>();
		for (int i = 0; i < tokens.Count; i += 2)
		{
			PvfToken id = tokens[i];
			PvfToken value = tokens[i + 1];
			if (!id.IsInteger || value.Kind is not (3 or 6 or 8 or 10) || value.Text == null)
			{
				throw new InvalidDataException($"invalid pair path={path} token={i}");
			}
			if (!ids.Add(id.Bits))
			{
				throw new InvalidDataException($"duplicate id={id.Bits} path={path}");
			}
			result.Add(new Pair(id.Bits, value.Text));
		}
		return result;
	}

	/// <summary>rows 形态：按固定列数切行；空值也占一列，尾行不完整即报错。</summary>
	public static IReadOnlyList<IReadOnlyList<string>> ReadRows(PvfGameContent content, string path, int columns)
	{
		if (columns <= 0)
		{
			throw new ArgumentOutOfRangeException(nameof(columns));
		}
		IReadOnlyList<PvfToken> tokens = content.Source.Read(path);
		if (tokens.Count % columns != 0)
		{
			throw new InvalidDataException($"incomplete row path={path} tokens={tokens.Count} columns={columns}");
		}
		List<IReadOnlyList<string>> rows = new List<IReadOnlyList<string>>();
		for (int i = 0; i < tokens.Count; i += columns)
		{
			string[] row = new string[columns];
			for (int j = 0; j < columns; j++)
			{
				if (tokens[i + j].Kind == 3 && tokens[i + j].Label != null)
				{
					throw new InvalidDataException($"section in flat row token={i + j}");
				}
				row[j] = PvfSectionTree.Value(tokens[i + j]);
			}
			rows.Add(row);
		}
		return rows;
	}

	/// <summary>启动自检：把 4 个非 section 系统的样本读一遍并落数字。</summary>
	public static void Probe(IProtocolLog? log)
	{
		if (!PvfSystemTableIndex.Truthy(Environment.GetEnvironmentVariable("DFO_FLATPROBE"), fallback: true))
		{
			return;
		}
		PvfGameContent? content = PvfGameContent.Current;
		if (content == null)
		{
			return;
		}
		(string Path, string Kind)[] probes = new (string, string)[]
		{
			("etc/chn_compound/compoundavatar.etc", "list"),
			("etc/pvparcade/arcadeapcinfolist.etc", "list"),
			("etc/itemdictionary/(r)avatardictionary.etc", "rows"),
			("etc/independentdrop/0_job_mapping_table.etc", "empty")
		};
		foreach ((string path, string kind) in probes)
		{
			try
			{
				if (!content.Source.Contains(path))
				{
					log?.Write(ProtocolLogLevel.Info, "FLAT", $"{path.Split('/').Last(),-30} 不存在", null);
					continue;
				}
				if (kind == "list")
				{
					IReadOnlyList<Pair> pairs = ReadPairs(content, path);
					string sample = string.Join(" | ", pairs.Take(3).Select(p => p.Id + "=" + p.Value));
					log?.Write(ProtocolLogLevel.Info, "FLAT", $"{path.Split('/').Last(),-30} list pairs={pairs.Count,-4} {sample}", null);
				}
				else
				{
					IReadOnlyList<PvfToken> tokens = content.Source.Read(path);
					string sample = string.Join(",", tokens.Take(12).Select(t => PvfSectionTree.Value(t)));
					log?.Write(ProtocolLogLevel.Info, "FLAT", $"{path.Split('/').Last(),-30} {kind} tokens={tokens.Count,-6} {sample}", null);
				}
			}
			catch (Exception ex)
			{
				log?.Write(ProtocolLogLevel.Warn, "FLAT", $"{path.Split('/').Last()} 读取失败（保留诊断）：{ex.GetType().Name}: {ex.Message}", null);
			}
		}
	}
}
