using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public static class PvfMazeSelection
{
	public static QuestAdventureProfile? ImplicitQuest(IEnumerable<QuestAdventureProfile> profiles, uint dungeon, byte level, IReadOnlySet<ushort> active)
	{
		QuestAdventureProfile[] array = profiles.Where((QuestAdventureProfile p) => p.Id == dungeon && p.QuestOnlyEntry && !p.Ordinary && p.CinematicScene == 0 && level >= p.MinimumLevel && active.Contains(p.Quest)).Take(2).ToArray();
		if (array.Length != 1)
		{
			return null;
		}
		return array[0];
	}

	public static QuestAdventureProfile? Choose(IReadOnlyList<QuestAdventureProfile> variants, Random random)
	{
		if (variants.Count == 0)
		{
			return null;
		}
		if (variants.All((QuestAdventureProfile v) => !v.MazeWeight.HasValue))
		{
			return variants[random.Next(variants.Count)];
		}
		if (variants.Any((QuestAdventureProfile v) => !v.MazeWeight.HasValue) || variants.Select((QuestAdventureProfile v) => v.Id).Distinct().Count() != 1)
		{
			throw new InvalidDataException("Incomplete maze weights");
		}
		long num = variants.Sum((QuestAdventureProfile v) => v.MazeWeight.Value);
		if (num <= 0)
		{
			throw new InvalidDataException("No selectable maze");
		}
		long num2 = random.NextInt64(num);
		foreach (QuestAdventureProfile variant in variants)
		{
			if (num2 < variant.MazeWeight.Value)
			{
				return variant;
			}
			num2 -= variant.MazeWeight.Value;
		}
		throw new InvalidOperationException("Maze weight overflow");
	}
}
