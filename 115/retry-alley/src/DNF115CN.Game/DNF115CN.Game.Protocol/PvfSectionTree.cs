#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 嵌套树读取器（覆盖 11,186 张 section 形态表）
 * ============================================================================
 * 结论（静态取证 2026-11-24）：
 *   · changeability.etc 是「重复 [info] 块」，块内 [option] 为行内值；
 *   · amalgamationenchant.etc / 20108_option.etc 是「单记录嵌套树」，
 *     [parameter] → [if] → [time] / [then] → [stat by condition]。
 * 两者共用一个模型：节点 = 标签 + 自己的值 + 子节点。
 *
 * 配对规则（PVF 的显式闭合）：
 *   · 段名以 "/" 开头 = 闭合上一个同名容器；
 *   · 自身有值的标签视为叶子（不再压栈），无值的视为容器（压栈）。
 * 这样叶子不会被后续兄弟标签错误嵌套。
 * ============================================================================
 */
public sealed class PvfSectionNode
{
	public string Name { get; init; } = string.Empty;

	/// <summary>文本视图（兼容旧调用方）；保留类型的信息在 Tokens。</summary>
	public List<string> Values { get; } = new List<string>();

	/// <summary>原始 token（含 Kind/Bits/Text）；空字符串与 float 都保留。</summary>
	public List<PvfToken> Tokens { get; } = new List<PvfToken>();

	public List<PvfSectionNode> Children { get; } = new List<PvfSectionNode>();

	/// <summary>该节点在扁平段列表中的下标；(root) 为默认 -1。</summary>
	public int SectionIndex { get; init; } = -1;

	/// <summary>容器为对应闭合段下标；叶子为其自身下标。</summary>
	public int EndSectionIndex { get; internal set; } = -1;

	/// <summary>true = 有配对闭合段的容器。</summary>
	public bool IsContainer { get; init; }

	public PvfSectionNode? Child(string name) =>
		Children.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

	public IEnumerable<PvfSectionNode> All(string name) =>
		Children.Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

	public string? First => Values.Count > 0 ? Values[0] : null;

	public int Int(int fallback = 0) =>
		First != null && int.TryParse(First, out int v) ? v : fallback;
}

public static class PvfSectionTree
{
	/// <summary>按 token 的真实类型取值：整数用 Bits，float 用 Single，字符串用 Text。</summary>
	internal static string Value(PvfToken t) => t.Kind switch
	{
		0 => t.Bits.ToString(CultureInfo.InvariantCulture),
		2 => t.Single.ToString("R", CultureInfo.InvariantCulture),
		3 or 6 or 8 or 10 => t.Text ?? string.Empty,
		5 or 7 => string.Empty,
		_ => t.Bits.ToString(CultureInfo.InvariantCulture)
	};

	/// <summary>默认只对已确认必须闭合的容器强制校验；业务表应传入自身 schema。</summary>
	private static readonly HashSet<string> RequiredContainers =
		new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "info", "mission", "if", "parameter" };

	/// <summary>把扁平段列表还原成嵌套树（默认容器 schema）。</summary>
	public static PvfSectionNode Build(IReadOnlyList<PvfSection> sections)
		=> Build(sections, RequiredContainers);

	/// <summary>把扁平段列表还原成嵌套树；requiredContainers 内的标签缺闭合即报错。</summary>
	public static PvfSectionNode Build(IReadOnlyList<PvfSection> sections,
		IReadOnlySet<string> requiredContainers)
	{
		Dictionary<string, Stack<int>> opens = new Dictionary<string, Stack<int>>(StringComparer.OrdinalIgnoreCase);
		Dictionary<int, int> closeToOpen = new Dictionary<int, int>();
		Dictionary<int, int> openToClose = new Dictionary<int, int>();

		for (int i = 0; i < sections.Count; i++)
		{
			string name = sections[i].Name;
			if (!name.StartsWith("/", StringComparison.Ordinal))
			{
				if (!opens.TryGetValue(name, out Stack<int>? pending))
				{
					opens[name] = pending = new Stack<int>();
				}
				// 不依赖「有没有值」决定是否参与配对。
				pending.Push(i);
			}
			else
			{
				string target = name.Substring(1);
				if (!opens.TryGetValue(target, out Stack<int>? pending) || pending.Count == 0)
				{
					throw new InvalidDataException($"orphan close section={i} name={name}");
				}
				int begin = pending.Pop();
				openToClose[begin] = i;
				closeToOpen[i] = begin;
			}
		}

		// 只有「本文件里确实存在闭合标签」的容器才强制闭合：
		// 像 amalgamationenchant.etc 的 [custom ability type] 是标量标签（无 [/…]），按容器强判会误报。
		HashSet<string> closable = new HashSet<string>(sections
			.Where(x => x.Name.StartsWith("/", StringComparison.Ordinal))
			.Select(x => x.Name.Substring(1)), StringComparer.OrdinalIgnoreCase);
		foreach (KeyValuePair<string, Stack<int>> pair in opens)
		{
			if (requiredContainers.Contains(pair.Key) && closable.Contains(pair.Key) && pair.Value.Count != 0)
			{
				throw new InvalidDataException($"missing close name={pair.Key} section={pair.Value.Peek()}");
			}
		}

		PvfSectionNode root = new PvfSectionNode { Name = "(root)", EndSectionIndex = sections.Count };
		List<PvfSectionNode> stack = new List<PvfSectionNode> { root };

		for (int i = 0; i < sections.Count; i++)
		{
			PvfSection section = sections[i];
			if (section.Name.StartsWith("/", StringComparison.Ordinal))
			{
				if (stack.Count == 1 || stack[^1].SectionIndex != closeToOpen[i])
				{
					throw new InvalidDataException($"crossed close section={i} name={section.Name}");
				}
				stack.RemoveAt(stack.Count - 1);
				continue;
			}

			bool container = openToClose.TryGetValue(i, out int end);
			PvfSectionNode node = new PvfSectionNode
			{
				Name = section.Name,
				SectionIndex = i,
				EndSectionIndex = container ? end : i,
				IsContainer = container
			};
			node.Tokens.AddRange(section.Values); // 含空字符串、float、未知 Kind
			node.Values.AddRange(section.Values.Select(Value));
			stack[^1].Children.Add(node);
			if (container)
			{
				stack.Add(node);
			}
		}

		if (stack.Count != 1)
		{
			throw new InvalidDataException("unclosed structure");
		}
		return root;
	}

	/// <summary>叶子路径枚举：a/b/c → 值列表。</summary>
	public static IEnumerable<(string Path, IReadOnlyList<string> Values)> Leaves(PvfSectionNode node, string prefix = "")
	{
		string path = prefix.Length == 0 ? node.Name : prefix + "/" + node.Name;
		if (node.Children.Count == 0 || node.Values.Count > 0)
		{
			yield return (path, node.Values);
		}
		foreach (PvfSectionNode child in node.Children)
		{
			foreach ((string p, IReadOnlyList<string> v) in Leaves(child, path))
			{
				yield return (p, v);
			}
		}
	}

	/// <summary>启动自检：打印样本表的前若干叶子路径，验证任意结构都能读。</summary>
	public static void Probe(IProtocolLog? log)
	{
		if (!PvfSystemTableIndex.Truthy(Environment.GetEnvironmentVariable("DFO_TREEPROBE"), fallback: true))
		{
			return;
		}
		PvfGameContent? content = PvfGameContent.Current;
		if (content == null)
		{
			return;
		}
		string[] probes = new string[]
		{
			"etc/changeability/changeability.etc",
			"etc/customability/amalgamationenchant.etc",
			"etc/newrandomoption/260806_michaela_soleequipment/20108_option.etc",
			"etc/avatardisjoint/emblemlistinfo_0.etc"
		};
		foreach (string path in probes)
		{
			try
			{
				if (!content.Source.Contains(path))
				{
					log?.Write(ProtocolLogLevel.Info, "TREE", $"{path,-58} 不存在", null);
					continue;
				}
				IReadOnlyList<PvfSection>? secs = PvfSectionTables.Load(content, path);
				if (secs == null)
				{
					continue;
				}
				PvfSectionNode root = Build(secs);
				List<(string Path, IReadOnlyList<string> Values)> leaves = Leaves(root).Take(200).ToList();
				string sample = string.Join(" | ", leaves.Take(4).Select(l => l.Path + "=" + string.Join(",", l.Values.Take(3))));
				log?.Write(ProtocolLogLevel.Info, "TREE",
					$"{path.Split('/').Last(),-34} nodes={root.Children.Count,-3} leaves={leaves.Count,-4} {sample}", null);
			}
			catch (Exception ex)
			{
				log?.Write(ProtocolLogLevel.Warn, "TREE", $"{path.Split('/').Last()} 失败（已吞）：{ex.GetType().Name}: {ex.Message}", null);
			}
		}
	}
}
