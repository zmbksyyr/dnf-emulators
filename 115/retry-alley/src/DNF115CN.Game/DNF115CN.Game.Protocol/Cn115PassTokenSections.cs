using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// <see cref="PvfToken"/> 流 → 区块树（`[name] … [/name]`）。
/// </summary>
/// <remarks>
/// <para><b>为什么不用 <see cref="PvfTextSections"/></b>：那套按「物理行」切 cell，入口是
/// <c>PvfContentSource.ReadText</c>（UTF-16 原文）。本轮实测的 6 份活动文件（802/2698 的
/// <c>NewCharacterPassEvent.evt</c>、2966 的 <c>BoostUpPass.etc</c>、3154 的 <c>SnowMageSurfer.evt</c>）
/// 在归档里是**token 脚本**（<c>PvfContentSource.Read</c> 返回 <see cref="PvfToken"/>[]），
/// 没有「行」的概念：一个区块后面紧跟的连续 value token 就是它的一行。这里按 token 流切，
/// 与 <c>PvfTokens.Sections</c> 的口径一致（label token 开新区块，其余 token 归当前区块）。</para>
/// <para><b>隐式闭合</b>：PVF 允许只写 <c>[tag]</c> 不写 <c>[/tag]</c>；本类照样按出现顺序挂到当前栈顶，
/// 并且提供 <see cref="All"/> 做整树递归查找，所以「缺闭合导致层级错位」不会让字段丢失。</para>
/// </remarks>
internal static class Cn115PassTokenSections
{
	internal sealed class Section
	{
		internal Section(string name)
		{
			Name = name;
		}

		internal string Name { get; }

		internal List<string[]> Rows { get; } = new List<string[]>();

		internal List<Section> Children { get; } = new List<Section>();
	}

	/// <summary>token 流 → 顶层区块（顺序与文件一致）。</summary>
	internal static IReadOnlyList<Section> Read(IReadOnlyList<PvfToken> tokens)
	{
		ArgumentNullException.ThrowIfNull(tokens);
		List<Section> roots = new List<Section>();
		List<Section> stack = new List<Section>();
		List<string> row = new List<string>();
		foreach (PvfToken token in tokens)
		{
			string? label = token.Label;
			if (label != null)
			{
				Flush();
				if (label.Length > 0 && label[0] == '/')
				{
					// 闭合：弹到最近一个同名层，找不到就忽略（PVF 里有孤立的 [/x]）。
					string open = label.Substring(1);
					int index = stack.FindLastIndex(s => string.Equals(s.Name, open, StringComparison.OrdinalIgnoreCase));
					if (index >= 0)
					{
						stack.RemoveRange(index, stack.Count - index);
					}
					continue;
				}
				Section section = new Section(label);
				if (stack.Count == 0)
				{
					roots.Add(section);
				}
				else
				{
					stack[^1].Children.Add(section);
				}
				stack.Add(section);
				continue;
			}
			string? cell = Cell(token);
			if (cell != null)
			{
				row.Add(cell);
			}
		}
		Flush();
		return roots;

		void Flush()
		{
			if (row.Count == 0)
			{
				return;
			}
			if (stack.Count > 0)
			{
				stack[^1].Rows.Add(row.ToArray());
			}
			row.Clear();
		}
	}

	/// <summary>整棵树里所有同名区块（递归、按文件顺序）。</summary>
	internal static IReadOnlyList<Section> All(IReadOnlyList<Section> roots, string name)
	{
		List<Section> found = new List<Section>();
		foreach (Section root in roots)
		{
			Walk(root);
		}
		return found;
		void Walk(Section section)
		{
			if (string.Equals(section.Name, name, StringComparison.OrdinalIgnoreCase))
			{
				found.Add(section);
			}
			foreach (Section child in section.Children)
			{
				Walk(child);
			}
		}
	}

	/// <summary>同名区块的所有行（每个区块的行按顺序拼起来）。</summary>
	internal static IReadOnlyList<string[]> Rows(IReadOnlyList<Section> roots, string name)
	{
		List<string[]> rows = new List<string[]>();
		foreach (Section section in All(roots, name))
		{
			rows.AddRange(section.Rows);
		}
		return rows;
	}

	/// <summary>断言某个区块恰好出现一次且恰好一行，返回那一行。</summary>
	internal static string[] Single(IReadOnlyList<Section> roots, string name)
	{
		IReadOnlyList<Section> sections = All(roots, name);
		if (sections.Count != 1 || sections[0].Rows.Count != 1)
		{
			throw Bad($"[{name}] must appear exactly once with exactly one row (got {sections.Count} section(s), {sections.Sum(s => s.Rows.Count)} row(s))");
		}
		return sections[0].Rows[0];
	}

	/// <summary>允许 0 或 1 行的区块；没有就返回 null。</summary>
	internal static string[]? Optional(IReadOnlyList<Section> roots, string name)
	{
		IReadOnlyList<Section> sections = All(roots, name);
		if (sections.Count == 0)
		{
			return null;
		}
		if (sections.Count == 1 && sections[0].Rows.Count == 1)
		{
			return sections[0].Rows[0];
		}
		if (sections.Count == 1 && sections[0].Rows.Count == 0)
		{
			return null;
		}
		throw Bad($"[{name}] is neither absent nor a single row");
	}

	/// <summary>按固定宽度把多行/多组切成块（PVF 常把整张表压成一行 N 组）。</summary>
	internal static IReadOnlyList<string[]> Chunk(string[] cells, int width, string what)
	{
		if (cells.Length == 0 || cells.Length % width != 0)
		{
			throw Bad($"{what}: {cells.Length} cells is not a positive multiple of {width}");
		}
		return cells.Chunk(width).Select(chunk => chunk).ToArray();
	}

	internal static int Int(string[] cells, int index, string what)
	{
		if (index >= cells.Length || !int.TryParse(cells[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
		{
			throw Bad($"{what}: cell {index} '{Cell(cells, index)}' is not an integer");
		}
		return value;
	}

	internal static uint UInt(string[] cells, int index, string what)
	{
		if (index >= cells.Length || !uint.TryParse(cells[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint value))
		{
			throw Bad($"{what}: cell {index} '{Cell(cells, index)}' is not an unsigned integer");
		}
		return value;
	}

	internal static string Text(string[] cells, int index, string what)
	{
		if (index >= cells.Length)
		{
			throw Bad($"{what}: cell {index} is missing");
		}
		return cells[index];
	}

	/// <summary>时间格：`yyyy-MM-dd HH:mm:ss` / `yyyy-MM-dd HH:mm` / `yyyy-MM-dd`，均按东八区。</summary>
	internal static DateTimeOffset Date(string[] cells, int index, string what)
	{
		string text = Text(cells, index, what).Trim();
		string[] formats =
		{
			"yyyy-MM-dd HH:mm:ss",
			"yyyy-MM-dd HH:mm",
			"yyyy-MM-dd",
		};
		if (!DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime value))
		{
			throw Bad($"{what}: '{text}' is not a PVF date");
		}
		return new DateTimeOffset(value, TimeSpan.FromHours(8.0));
	}

	internal static InvalidDataException Bad(string what)
	{
		return new InvalidDataException("Invalid activity pass script: " + what);
	}

	private static string? Cell(PvfToken token)
	{
		if (token.IsInteger)
		{
			return token.Bits.ToString(CultureInfo.InvariantCulture);
		}
		if (token.Text != null)
		{
			return token.Text;
		}
		switch (token.Kind)
		{
		case 2:
		{
			float value = token.Single;
			return Math.Abs(value - MathF.Round(value)) < 1e-4f ? ((long)MathF.Round(value)).ToString(CultureInfo.InvariantCulture) : value.ToString("R", CultureInfo.InvariantCulture);
		}
		case 5:
		case 7:
			return string.Empty;
		default:
			throw Bad($"token kind {token.Kind} has no cell form");
		}
	}

	private static string Cell(string[] cells, int index)
	{
		return (index >= 0 && index < cells.Length) ? cells[index] : "<missing>";
	}
}
