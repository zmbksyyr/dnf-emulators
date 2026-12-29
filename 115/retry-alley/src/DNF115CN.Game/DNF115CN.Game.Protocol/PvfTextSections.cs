using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// PVF 文本（<c>.cos</c> / <c>.etc</c>）的**行保真**读取器。
/// </summary>
/// <remarks>
/// 为什么需要它：<c>DNF115CN.Pvf.PvfTokens</c> 解出来的 token 流**不带行边界**
/// （<c>PvfToken(byte Kind, int Bits, string? Text)</c>，<c>Kind==0</c> 整数 / <c>2</c> 浮点 / <c>3</c> 区块标签 / <c>6</c> 文本）。
/// 于是 <c>[achievement list]</c> 这种「一个标签 + 上千行不定宽数据」的段，
/// 用 token 流做定宽切分会把行切错（实测 829 行里 792 行 12 列、37 行 13 列）。
/// 本类改读 <c>PvfContentSource.ReadText(path)</c> 的原文，按物理行切分，因此行边界与 PVF 文件一致。
///
/// 语法按 <c>PvfTokens.ParseText</c> 的口径复刻（原文事实，不是猜测）：
/// <list type="bullet">
/// <item><c>//</c> 起头到行尾是注释；</item>
/// <item>反引号 `` ` `` / 双引号 <c>"</c> 内可以有空格，整段算一格；</item>
/// <item>方括号 <c>[name]</c> 是区块开始、<c>[/name]</c> 是结束，区块名统一小写（与 <c>PvfToken.Label</c> 一致）。</item>
/// </list>
///
/// 已知边界：本读取器只服务「标签 → 行」两层的文本表；二进制资源（<c>.img/.ani/.als</c>）不走这里。
/// </remarks>
internal static class PvfTextSections
{
	/// <summary>一个区块节点；同名区块会并列出现（如 <c>[category]</c>），子区块按嵌套栈收集。</summary>
	public sealed class Node
	{
		public Node(string name)
		{
			Name = name;
		}

		/// <summary>区块名，已 <see cref="string.ToLowerInvariant"/>（与 <c>PvfToken.Label</c> 同口径）。</summary>
		public string Name { get; }

		/// <summary>本区块自己的数据行（子区块的行不混进来）。</summary>
		public List<string[]> Rows { get; } = new List<string[]>();

		/// <summary>直接子区块，按出现顺序。</summary>
		public List<Node> Children { get; } = new List<Node>();

		/// <summary>递归找所有名为 <paramref name="name"/> 的子孙区块。</summary>
		public IEnumerable<Node> Descendants(string name)
		{
			foreach (Node child in Children)
			{
				if (string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase))
				{
					yield return child;
				}
				foreach (Node deeper in child.Descendants(name))
				{
					yield return deeper;
				}
			}
		}

		/// <summary>
		/// 找一个名为 <paramref name="name"/> 的区块：先看直接子区块，没有再 DFS 整棵子树。
		/// 之所以要 DFS：PVF 大量使用「隐式闭合」写法（<c>[Index]</c> 下面直接跟 <c>[base expiration date]</c>，
		/// 没有 <c>[/Index]</c>），真正的兄弟区块会被解析成前一个区块的**子节点**。
		/// 直接子优先可以避免「自己的字段缺失时误取更深的同名字段」。
		/// </summary>
		public Node? Child(string name)
		{
			foreach (Node child in Children)
			{
				if (string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase))
				{
					return child;
				}
			}
			foreach (Node child in Children)
			{
				Node? deeper = child.Child(name);
				if (deeper != null)
				{
					return deeper;
				}
			}
			return null;
		}
	}

	/// <summary>整份文件 → 顶层区块列表（按出现顺序）。</summary>
	public static IReadOnlyList<Node> Read(string text)
	{
		if (text == null)
		{
			throw new ArgumentNullException(nameof(text));
		}
		List<Node> roots = new List<Node>();
		List<Node> stack = new List<Node>();
		foreach (string raw in text.Split('\n'))
		{
			string line = raw.Trim().TrimEnd('\r');
			if (line.Length == 0)
			{
				continue;
			}
			if (line.StartsWith("//", StringComparison.Ordinal))
			{
				continue;
			}
			int index = 0;
			while (index < line.Length)
			{
				while (index < line.Length && (char.IsWhiteSpace(line[index]) || line[index] == ',' || line[index] == '\ufeff'))
				{
					index++;
				}
				if (index >= line.Length)
				{
					break;
				}
				if (line[index] == '[')
				{
					int close = line.IndexOf(']', index + 1);
					if (close < 0)
					{
						// 半截标签说明这份文本不是 PVF 合法输出，当场报错，不静默吞。
						throw new FormatException("PVF text has a malformed section label: " + line);
					}
					string inner = line.Substring(index + 1, close - index - 1).Trim();
					index = close + 1;
					if (inner.Length == 0)
					{
						throw new FormatException("PVF text has an empty section label: " + line);
					}
					if (inner[0] == '/')
					{
						string closing = inner.Substring(1).Trim();
						// PVF 同一份文件里混着两种写法：显式闭合（`[event period]…[/event period]`）与
						// 「下一个标签隐式顶掉上一个」（`[main xui path]` 后面直接跟 `[instant guide xui path]`，
						// 没有闭合行；boostuppass.etc 实测如此）。所以闭合按「栈里找同名，找到就弹到那里，
						// 找不到就忽略」处理 —— 严格匹配会把合法 PVF 判成损坏。
						int match = -1;
						for (int probe = stack.Count - 1; probe >= 0; probe--)
						{
							if (string.Equals(stack[probe].Name, closing, StringComparison.OrdinalIgnoreCase))
							{
								match = probe;
								break;
							}
						}
						if (match >= 0)
						{
							stack.RemoveRange(match, stack.Count - match);
						}
						continue;
					}
					Node node = new Node(inner.ToLowerInvariant());
					if (stack.Count == 0)
					{
						roots.Add(node);
					}
					else
					{
						stack[stack.Count - 1].Children.Add(node);
					}
					if (index < line.Length && line.AsSpan(index).Trim().Length != 0)
					{
						// `[label] value...`：值与标签同一物理行，标签是**自闭合值**，不入栈。
						// 依据：categories.cos 的 `[no] 100` / `[basic] 200100` / `[name] <20::...>` 后面没有 `[/no]`。
						node.Rows.Add(Split(line.Substring(index)));
						break;
					}
					stack.Add(node);
					continue;
				}
				// `[label] value...` 形式的行：标签已入栈，本行剩下的都是该标签的数据格。
				if (stack.Count == 0)
				{
					// 区块外的裸行在 PVF 里没有语义，跳过（只会出现在文件头注释区）。
					break;
				}
				stack[stack.Count - 1].Rows.Add(Split(line.Substring(index)));
				break;
			}
		}
		// 文件尾留下未闭合的区块是 PVF 的常态（隐式闭合写法），不是损坏 ⇒ 不抛。
		// 真正的结构问题（半截标签、空标签）在扫描过程中已经抛过。
		return roots;
	}

	/// <summary>按名字找**所有**节点（整棵树 DFS，含自身层级）。PVF 里同名区块可重复出现（如 <c>[mission]</c> 5 段）。</summary>
	public static IEnumerable<Node> FindAll(IReadOnlyList<Node> roots, string name)
	{
		foreach (Node root in roots)
		{
			foreach (Node hit in FindAll(root, name))
			{
				yield return hit;
			}
		}
	}

	/// <summary>按名字找单个节点（DFS，含自身层级与子孙）。</summary>
	public static IEnumerable<Node> FindAll(Node root, string name)
	{
		if (string.Equals(root.Name, name, StringComparison.OrdinalIgnoreCase))
		{
			yield return root;
		}
		foreach (Node child in root.Children)
		{
			foreach (Node hit in FindAll(child, name))
			{
				yield return hit;
			}
		}
	}

	/// <summary>按 PVF 口径切一格行：反引号/引号内不断词，引号本身剥掉。</summary>
	public static string[] Split(string line)
	{
		List<string> cells = new List<string>();
		int index = 0;
		while (index < line.Length)
		{
			char current = line[index];
			if (char.IsWhiteSpace(current) || current == ',' || current == '\0' || current == '\ufeff')
			{
				index++;
				continue;
			}
			if (current == '/' && index + 1 < line.Length && line[index + 1] == '/')
			{
				break;
			}
			if (current == '`' || current == '"')
			{
				int start = index + 1;
				int end = line.IndexOf(current, start);
				if (end < 0)
				{
					throw new FormatException("PVF text has an unterminated quoted cell: " + line);
				}
				cells.Add(line.Substring(start, end - start));
				index = end + 1;
				continue;
			}
			int begin = index;
			while (index < line.Length && !char.IsWhiteSpace(line[index]) && line[index] != ',' && line[index] != '\0')
			{
				index++;
			}
			cells.Add(line.Substring(begin, index - begin));
		}
		return cells.ToArray();
	}

	/// <summary>把一格当整数读；不是整数就抛（调用方不需要自己防呆）。</summary>
	public static int Int(string[] cells, int index, string what)
	{
		if (index >= cells.Length || !int.TryParse(cells[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
		{
			throw new FormatException($"PVF field '{what}' is not an integer (row: {Join(cells)}).");
		}
		return value;
	}

	/// <summary>把一格当 <see cref="uint"/> 读。</summary>
	public static uint UInt(string[] cells, int index, string what)
	{
		if (index >= cells.Length || !uint.TryParse(cells[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint value))
		{
			throw new FormatException($"PVF field '{what}' is not an unsigned integer (row: {Join(cells)}).");
		}
		return value;
	}

	/// <summary>把一格当 <see cref="decimal"/> 读（属性值形如 <c>1.0</c>）。</summary>
	public static decimal Decimal(string[] cells, int index, string what)
	{
		if (index >= cells.Length || !decimal.TryParse(cells[index], NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value))
		{
			throw new FormatException($"PVF field '{what}' is not a number (row: {Join(cells)}).");
		}
		return value;
	}

	/// <summary>时间格：<c>`yyyy-MM-dd HH:mm:ss`</c> 或 <c>`yyyy-MM-dd`</c>，均按东八区解释。</summary>
	public static DateTimeOffset Date(string[] cells, int index, string what)
	{
		if (index >= cells.Length)
		{
			throw new FormatException($"PVF field '{what}' is missing.");
		}
		string text = cells[index].Trim();
		string[] formats =
		{
			"yyyy-MM-dd HH:mm:ss",
			"yyyy-MM-dd HH:mm",
			"yyyy-MM-dd",
		};
		if (!DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime local))
		{
			throw new FormatException($"PVF field '{what}' is not a PVF date: '{text}'.");
		}
		return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeSpan.FromHours(8));
	}

	private static string Join(string[] cells)
	{
		StringBuilder builder = new StringBuilder();
		for (int i = 0; i < cells.Length; i++)
		{
			if (i != 0)
			{
				builder.Append(' ');
			}
			builder.Append(cells[i]);
		}
		return builder.ToString();
	}
}
