using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 2026 版攻坚配置改成了编译表（.ctp），字段名与旧 .etc 脚本一致（PHASE / DUNGEONS / LOCATIONS 等），
/// 这里把编译表还原成 <see cref="PvfModernRaidCatalog.Entry"/>，让现有现代攻坚流程直接复用。
/// 数值全部来自表内记录，不做任何推断。
/// </summary>
public static class PvfCompiledRaid
{
	public const string MichaelaNormalPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.normal.ctp";

	public const string MichaelaHardPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.hard.ctp";

	public const string MichaelaSinglePath = "contents/2026/fallensaintmichaela/etc/michaelaraid.single.ctp";

	public const string MichaelaMatchPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.match.ctp";

	public const string DelezieNormalPath = "contents/2025/delezie_of_plague/etc/delezieraid.normal.ctp";

	public const string DelezieHardPath = "contents/2025/delezie_of_plague/etc/delezieraid.hard.ctp";

	public const string DelezieSinglePath = "contents/2025/delezie_of_plague/etc/delezieraid.single.ctp";

	public const string DelezieMatchPath = "contents/2025/delezie_of_plague/etc/delezieraid.match.ctp";

	private sealed class Node(PvfCompiledRecord record)
	{
		public PvfCompiledRecord Record { get; } = record;

		public List<Node> Children { get; } = new List<Node>();

		public string Name => Record.Name.Trim().Trim('[', ']').Trim();
	}

	public static PvfModernRaidCatalog.Entry Parse(PvfCompiledTable table, int raidId, PvfRaidDirectoryCatalog.Family family, int? resetDay = null, Action<string>? trace = null)
	{
		Node root = Build(table);
		if (trace != null)
		{
			trace($"records={table.Records.Length} rootChildren={root.Children.Count} first={string.Join("|", root.Children.Take(6).Select(n => n.Name))}");
			PvfCompiledRecord[] head = table.Records.Take(4).ToArray();
			trace($"head={string.Join("|", head.Select(r => $"{r.Index}:{r.Name}@{r.Parent}#{r.Cells.Length}"))}");
		}
		PvfModernRaidCatalog.Phase[] phases = Children(root, "PHASE")
			.Select(node => ParsePhase(node, table.Sha256))
			.ToArray();
		for (int i = 0; i < phases.Length; i++)
		{
			phases[i] = phases[i] with { Index = i + 1 };
		}
		PvfModernRaidCatalog.Phase[] hardPhases = Children(root, "RAID PHASE OF HARDMODE")
			.Select(node => ParsePhase(node, table.Sha256))
			.ToArray();
		return new PvfModernRaidCatalog.Entry(
			raidId,
			table.Path,
			family,
			phases.Length,
			Int(root, "RAID MEMBER MAX", 4),
			Int(root, "RAID START MINIMUM MEMBER", 1),
			Ints(root, "WAITING ROOM"),
			Ints(root, "RECRUITING ROOM"),
			Ints(root, "WAITING ROOM NPC"),
			Int(root, "RAID PARTY MAX", 4),
			OptionalInt(root, "HARD RAID PARTY MAX"),
			OptionalInt(root, "HARD LIMIT FAME"),
			Int(root, "DISCONN MEMBER WAIT TIME", 0),
			Int(root, "START DELAY TIME", 0),
			OptionalInt(root, "PHASE TIME OVER"),
			OptionalInt(root, "HARD PHASE TIME OVER"),
			OptionalInt(root, "PHASE BREAK TIME"),
			Ints(root, "MOVIE END TIME"),
			Int(root, "RETRY", 0),
			Int(root, "WEEKLY CLEAR COUNT", 0),
			OptionalInt(root, "HARD WEEKLY CLEAR COUNT"),
			Int(root, "WEEKLY REWARD COUNT", 0),
			OptionalInt(root, "BIDDING REWARD COUNT"),
			Ints(root, "REVIVAL TIME"),
			phases,
			ParseLocations(root),
			table.Sha256)
		{
			HardPhases = hardPhases,
			ResetDay = resetDay
		};
	}

	private static Node Build(PvfCompiledTable table)
	{
		Node[] array = table.Records.Select(r => new Node(r)).ToArray();
		Node root = new Node(new PvfCompiledRecord(-1, 0, "", 0u, -1L, Array.Empty<PvfCompiledCell>(), Array.Empty<PvfCompiledReference>()));
		foreach (Node item in array)
		{
			long parent = item.Record.Parent;
			if (parent >= 0 && parent < array.Length && parent != item.Record.Index)
			{
				array[parent].Children.Add(item);
			}
			else
			{
				root.Children.Add(item);
			}
		}
		return root;
	}

	private static IEnumerable<Node> Children(Node node, string name) =>
		node.Children.Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

	private static Node? Child(Node node, string name) => Children(node, name).FirstOrDefault();

	private static PvfModernRaidCatalog.Phase ParsePhase(Node node, string fingerprint)
	{
		PvfModernRaidCatalog.Dungeon[] dungeons = (from groupNode in Children(node, "DUNGEONS")
			from info in Children(groupNode, "DUNGEON INFO")
			select ParseDungeon(info)).ToArray();
		return new PvfModernRaidCatalog.Phase(
			0,
			Text(node, "PHASE NAME"),
			OptionalInt(node, "PHASE COIN LIMIT"),
			Int(node, "MINIMAL DUNGEON CLEAR COUNT", 0),
			dungeons,
			Array.Empty<PvfModernRaidCatalog.Rule>(),
			ParseLocations(node),
			fingerprint);
	}

	private static PvfModernRaidCatalog.Dungeon ParseDungeon(Node node) =>
		new PvfModernRaidCatalog.Dungeon(
			Int(node, "INDEX", 0),
			Text(node, "TYPE"),
			Text(node, "INIT STATE") ?? string.Empty,
			Int(node, "PARTY MAX", 0),
			OptionalInt(node, "MEMBER RETRY TIME"),
			OptionalInt(node, "RETRY TIME GROUP"),
			null,
			null);

	private static PvfModernRaidCatalog.Location[] ParseLocations(Node node) =>
		(from groupNode in Children(node, "LOCATIONS")
			from info in Children(groupNode, "LOCATION INFO")
			select new PvfModernRaidCatalog.Location(
				Int(info, "LOCATION INDEX", 0),
				Int(info, "DUNGEON INDEX", 0),
				Ints(info, "LOCATION XY"),
				Text(info, "LOCATION TYPE"),
				OptionalInt(info, "MAX PLAYER"),
				null,
				Array.Empty<int>(),
				Ints(info, "MOVABLE LOCATION"),
				Ints(info, "OPPOSITE LOCATION"))).ToArray();

	private static int Int(Node node, string name, int fallback) => OptionalInt(node, name) ?? fallback;

	private static int? OptionalInt(Node node, string name)
	{
		Node? child = Child(node, name);
		if (child == null)
		{
			return null;
		}
		foreach (PvfCompiledCell cell in child.Record.Cells)
		{
			if (cell.Number.HasValue)
			{
				return (int)Math.Round(cell.Number.Value);
			}
			if (cell.Index.HasValue)
			{
				return (int)cell.Index.Value;
			}
		}
		return null;
	}

	private static int[] Ints(Node node, string name)
	{
		Node? child = Child(node, name);
		if (child == null)
		{
			return Array.Empty<int>();
		}
		List<int> list = new List<int>();
		foreach (PvfCompiledCell cell in child.Record.Cells)
		{
			if (cell.Number.HasValue)
			{
				list.Add((int)Math.Round(cell.Number.Value));
			}
			else if (cell.Index.HasValue)
			{
				list.Add((int)cell.Index.Value);
			}
		}
		return list.ToArray();
	}

	private static string? Text(Node node, string name)
	{
		Node? child = Child(node, name);
		if (child == null)
		{
			return null;
		}
		foreach (PvfCompiledCell cell in child.Record.Cells)
		{
			if (!string.IsNullOrEmpty(cell.Text))
			{
				return cell.Text;
			}
		}
		return null;
	}
}
