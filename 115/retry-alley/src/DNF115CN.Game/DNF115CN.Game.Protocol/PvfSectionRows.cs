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
 * 通用块读取器（P0-2 修订版，2026-11-24 按 Codex 方案重写）
 * ============================================================================
 * 旧实现的问题（已由隔离探针复现）：
 *   · 用 pending 把「无值标签」的名字借给下一段取值 —— 块内嵌套容器的子字段
 *     被记到父标签上，闭合标签还会变成伪字段；
 *   · 位置值列表上限 64，超限静默截断且无标记；
 *   · 空字符串与 float 被过滤，列位置失真；
 *   · Read 与 ReadBlocks 是两份不一致的独立循环。
 *
 * 新实现：块结构完全交给 PvfSectionTree 配对，这里只做「一级字段首值」视图；
 * 重复字段、多值、嵌套必须访问 ChildrenByName / Node / Tokens，Fields 不再宣称无损。
 * ============================================================================
 */
public static class PvfSectionRows
{
	/// <summary>一块的多种视图：Fields 为一级字段首值（兼容），Node/Tokens 为无损来源。</summary>
	public sealed record Block(IReadOnlyDictionary<string, string> Fields, IReadOnlyList<string> Values)
	{
		public PvfSectionNode? Node { get; init; }

		public IReadOnlyDictionary<string, IReadOnlyList<PvfSectionNode>> ChildrenByName
		{ get; init; } = new Dictionary<string, IReadOnlyList<PvfSectionNode>>();
	}

	/// <summary>读重复块；maxValues 为显式限额，超限报错而不是静默截断。</summary>
	public static IReadOnlyList<Block> ReadBlocks(PvfGameContent content, string path,
		string blockName, int maxValues = int.MaxValue)
	{
		if (maxValues < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(maxValues));
		}
		IReadOnlyList<PvfSection> sections = PvfSectionTables.Load(content, path)
			?? throw new InvalidDataException($"cannot load {path}");
		HashSet<string> schema = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { blockName };
		PvfSectionNode root = PvfSectionTree.Build(sections, schema);
		List<Block> result = new List<Block>();
		foreach (PvfSectionNode node in Outermost(root, blockName))
		{
			if (node.Tokens.Count > maxValues)
			{
				throw new InvalidDataException($"value limit path={path} section={node.SectionIndex}");
			}
			Dictionary<string, IReadOnlyList<PvfSectionNode>> grouped = node.Children
				.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(g => g.Key, g => (IReadOnlyList<PvfSectionNode>)g.ToArray(),
					StringComparer.OrdinalIgnoreCase);
			Dictionary<string, string> fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (PvfSectionNode child in node.Children)
			{
				if (child.Tokens.Count > 0)
				{
					fields.TryAdd(child.Name, PvfSectionTree.Value(child.Tokens[0]));
				}
			}
			result.Add(new Block(fields, node.Tokens.Select(PvfSectionTree.Value).ToArray())
			{
				Node = node,
				ChildrenByName = grouped
			});
		}
		return result;
	}

	private static IEnumerable<PvfSectionNode> Outermost(PvfSectionNode node, string name)
	{
		if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
		{
			yield return node;
			yield break; // 同名嵌套保留在 Node 里，不误作独立外层行
		}
		foreach (PvfSectionNode c in node.Children)
		{
			foreach (PvfSectionNode n in Outermost(c, name))
			{
				yield return n;
			}
		}
	}

	/// <summary>读一张表的重复块；blockName 不含方括号。返回一级字段首值视图。</summary>
	public static IReadOnlyList<IReadOnlyDictionary<string, string>> Read(PvfGameContent content, string path, string blockName)
		=> ReadBlocks(content, path, blockName).Select(x => x.Fields).ToArray();

	/// <summary>启动自检：对每个系统读一张样本表，打印块数与字段名，验证通用读取器能覆盖。</summary>
	public static void Probe(IProtocolLog? log)
	{
		if (!PvfSystemTableIndex.Truthy(Environment.GetEnvironmentVariable("DFO_BLOCKPROBE"), fallback: true))
		{
			return;
		}
		PvfGameContent? content = PvfGameContent.Current;
		if (content == null)
		{
			return;
		}
		(string Path, string Block)[] probes = new (string, string)[]
		{
			("etc/changeability/changeability.etc", "info"),
			("etc/customability/amalgamationenchant.etc", "custom ability type"),
			("etc/avatardisjoint/emblemlistinfo_0.etc", "result info"),
			("etc/newrandomoption/260806_michaela_soleequipment/20108_option.etc", "parameter")
		};
		foreach ((string path, string block) in probes)
		{
			try
			{
				if (!content.Source.Contains(path))
				{
					log?.Write(ProtocolLogLevel.Info, "BLOCK", $"{path.Split('/').Last(),-28} 不存在", null);
					continue;
				}
				IReadOnlyList<Block> rows = ReadBlocks(content, path, block);
				string fields = rows.Count == 0
					? "-"
					: string.Join(",", rows[0].Fields.Keys.Take(6));
				string vals = rows.Count == 0
					? "-"
					: string.Join(" ", rows[0].Values.Take(6));
				int children = rows.Count == 0 ? 0 : (rows[0].Node?.Children.Count ?? 0);
				log?.Write(ProtocolLogLevel.Info, "BLOCK",
					$"{path.Split('/').Last(),-28} block=[{block}] rows={rows.Count,-4} 子节点={children,-4} 字段=[{fields}] 值=[{vals}]", null);
			}
			catch (Exception ex)
			{
				log?.Write(ProtocolLogLevel.Warn, "BLOCK", $"{path.Split('/').Last()} 读取失败（保留诊断）：{ex.GetType().Name}: {ex.Message}", null);
			}
		}
	}
}
