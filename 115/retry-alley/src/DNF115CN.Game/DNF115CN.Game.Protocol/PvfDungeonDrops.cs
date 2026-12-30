using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDungeonDrops(PvfDungeonDrops.Data data)
{
	public sealed record Group(long[][] Equipment, long[][] Materials);

	public sealed record CustomProfile(string Contents, int[] Icons, int[][] Groups, PvfToken[][] SpecialRewards, string[] Warnings);

	public sealed record Profile(int[][] Groups, bool[] MaterialIcons, Dictionary<uint, int[]> Monsters, CustomProfile[] CustomProfiles);

	public sealed record GroupIndexParse(int[][] Groups, string[] Warnings);

	public sealed record Dungeon(Profile[] Profiles, byte GoldBasisLevel);

	public sealed record Data(Dictionary<uint, Dungeon> Dungeons, Dictionary<int, Group> Groups, Dictionary<uint, PvfBoosterTable.Group[]> Bundles, string[] MissingReferences);

	private readonly PvfRewardExpansion expansion = new PvfRewardExpansion(data.Bundles);

	private readonly ConcurrentDictionary<(uint Dungeon, byte Difficulty, uint Monster, bool Equipment), long[][]> pools = new ConcurrentDictionary<(uint, byte, uint, bool), long[][]>();

	public Profile? Find(uint dungeon, byte difficulty)
	{
		if (!data.Dungeons.TryGetValue(dungeon, out Dungeon value) || difficulty >= value.Profiles.Length || !Declares(value.Profiles[difficulty]))
		{
			return null;
		}
		return value.Profiles[difficulty];
	}

	public static bool Declares(Profile profile)
	{
		if (!profile.Groups.Any((int[] g) => g.Length != 0))
		{
			return profile.Monsters.Values.Any((int[] g) => g.Length != 0);
		}
		return true;
	}

	/// <summary>Parses the PVF count-prefixed group-index stream. Group id 0 is an empty-slot sentinel.</summary>
	public static GroupIndexParse ParseGroupIndex(IEnumerable<PvfToken> source)
	{
		PvfToken[] values = source.ToArray();
		if (values.Any((PvfToken t) => !t.IsInteger))
		{
			throw new InvalidDataException("Invalid dungeon group index stream");
		}
		List<int[]> groups = new List<int[]>();
		List<string> warnings = new List<string>();
		int position = 0;
		while (position < values.Length)
		{
			int count = values[position++].Bits;
			if (count < 0)
			{
				throw new InvalidDataException("Invalid dungeon group count");
			}
			int available = values.Length - position;
			int take = Math.Min(count, available);
			groups.Add(values.AsSpan(position, take).ToArray().Select((PvfToken t) => t.Bits).ToArray());
			position += take;
			if (count > available)
			{
				warnings.Add($"truncated-group:{count}/{available}");
				break;
			}
		}
		return new GroupIndexParse(groups.ToArray(), warnings.ToArray());
	}

	/// <summary>Preserves generic [custom group info] data instead of assuming it is a global group table.</summary>
	public static CustomProfile ParseCustomProfile(IEnumerable<PvfToken> tokens)
	{
		IReadOnlyList<PvfSection> sections = PvfTokens.Sections(tokens, quotedLabels: false);
		PvfSection[] contents = sections.Where((PvfSection s) => s.Name == "contents").ToArray();
		PvfSection[] icons = sections.Where((PvfSection s) => s.Name == "item index").ToArray();
		PvfSection[] groupIndexes = sections.Where((PvfSection s) => s.Name == "normal group index").ToArray();
		string content = string.Join(" ", contents.SelectMany((PvfSection s) => s.Values.Select((PvfToken t) => t.Text ?? (t.IsInteger ? t.Bits.ToString() : string.Empty))).Where((string s) => s.Length != 0));
		int[] itemIds = icons.SelectMany((PvfSection s) => s.Values).Select((PvfToken t) => t.IsInteger ? t.Bits : throw new InvalidDataException("Invalid custom dungeon item index")).ToArray();
		GroupIndexParse parsedGroups = ParseGroupIndex(groupIndexes.SelectMany((PvfSection s) => s.Values));
		PvfToken[][] specialRewards = sections.Where((PvfSection s) => s.Name == "special custom reward info").Select((PvfSection s) => s.Values.ToArray()).ToArray();
		return new CustomProfile(content, itemIds, parsedGroups.Groups, specialRewards, parsedGroups.Warnings);
	}

	public byte GoldBasis(uint dungeon, byte fallback)
	{
		if (!data.Dungeons.TryGetValue(dungeon, out Dungeon value) || value.GoldBasisLevel <= 0)
		{
			return fallback;
		}
		return value.GoldBasisLevel;
	}

	public long[][] Pool(uint dungeon, byte difficulty, uint monster, bool equipment)
	{
		return pools.GetOrAdd((dungeon, difficulty, monster, equipment), delegate((uint Dungeon, byte Difficulty, uint Monster, bool Equipment) key)
		{
			Profile p = Find(key.Dungeon, key.Difficulty);
			if ((object)p == null)
			{
				return Array.Empty<long[]>();
			}
			IEnumerable<int> enumerable = p.Groups.SelectMany((int[] g, int i) => g.Where((int id) => (!key.Equipment) ? (p.MaterialIcons[i] || !data.Groups.TryGetValue(id, out Group value) || value.Equipment.Length == 0) : (!p.MaterialIcons[i])));
			if (key.Equipment)
			{
				enumerable = enumerable.Concat(p.Monsters.GetValueOrDefault(key.Monster) ?? Array.Empty<int>());
			}
			return enumerable.Distinct().Where(data.Groups.ContainsKey).SelectMany((int id) => (!key.Equipment) ? data.Groups[id].Materials : data.Groups[id].Equipment)
				.ToArray();
		});
	}

	public IEnumerable<PvfOrdinaryRewards.Reward> Expand(uint item, Random random)
	{
		return expansion.Roll(item, 1u, random);
	}
}
