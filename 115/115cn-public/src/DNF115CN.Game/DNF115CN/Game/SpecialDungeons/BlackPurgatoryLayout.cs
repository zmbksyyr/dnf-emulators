using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class BlackPurgatoryLayout
{
	public sealed record Checkpoint(string RulesHash, int Mode, int Maze, int Invasion, Dictionary<int, int> FixedApcs);

	private readonly Dictionary<int, int> fixedApcs;

	public int Mode { get; }

	public int Maze { get; }

	public int Invasion { get; }

	public string RulesHash { get; }

	public IReadOnlyDictionary<int, int> FixedApcs => new Dictionary<int, int>(fixedApcs);

	public BlackPurgatoryLayout(PvfBlackPurgatoryCatalog catalog, int mode, int maze, Random random)
	{
		PvfBlackPurgatoryCatalog.Mode mode2 = catalog.Modes[mode];
		if (maze < 0 || maze >= mode2.Mazes.Length)
		{
			throw new InvalidDataException("Unregistered Black Purgatory layout");
		}
		Mode = mode;
		Maze = maze;
		RulesHash = catalog.Fingerprint;
		fixedApcs = new Dictionary<int, int>();
		PvfBlackPurgatoryCatalog.Maze maze2 = mode2.Mazes[maze];
		int[] fixedApcMaps = maze2.FixedApcMaps;
		foreach (int key in fixedApcMaps)
		{
			long choice = random.NextInt64(((IEnumerable<PvfBlackPurgatoryCatalog.Apc>)mode2.Apcs).Sum((Func<PvfBlackPurgatoryCatalog.Apc, long>)((PvfBlackPurgatoryCatalog.Apc a) => a.Weight)));
			fixedApcs.Add(key, mode2.Apcs.First((PvfBlackPurgatoryCatalog.Apc a) => (choice -= a.Weight) < 0).Rescue);
		}
		int num = random.Next(100);
		Invasion = -1;
		for (int num2 = 0; num2 < maze2.Invasions.Length; num2++)
		{
			if ((num -= maze2.Invasions[num2].Weight) < 0)
			{
				Invasion = num2;
				break;
			}
		}
	}

	private BlackPurgatoryLayout(PvfBlackPurgatoryCatalog catalog, Checkpoint saved)
	{
		if (saved.RulesHash != catalog.Fingerprint || !catalog.Modes.TryGetValue(saved.Mode, out PvfBlackPurgatoryCatalog.Mode mode) || saved.Maze < 0 || saved.Maze >= mode.Mazes.Length)
		{
			throw new InvalidDataException("Black Purgatory layout rules changed");
		}
		PvfBlackPurgatoryCatalog.Maze maze = mode.Mazes[saved.Maze];
		if (saved.Invasion < -1 || saved.Invasion >= maze.Invasions.Length || (saved.Invasion == -1 && maze.Invasions.Sum((PvfBlackPurgatoryCatalog.Invasion i) => i.Weight) == 100) || (saved.Invasion >= 0 && maze.Invasions[saved.Invasion].Weight <= 0) || !saved.FixedApcs.Keys.ToHashSet().SetEquals(maze.FixedApcMaps) || saved.FixedApcs.Values.Any((int id) => !mode.Apcs.Any((PvfBlackPurgatoryCatalog.Apc a) => a.Rescue == id && a.Weight > 0)))
		{
			throw new InvalidDataException("Invalid frozen Black Purgatory choices");
		}
		Mode = saved.Mode;
		Maze = saved.Maze;
		Invasion = saved.Invasion;
		RulesHash = saved.RulesHash;
		fixedApcs = new Dictionary<int, int>(saved.FixedApcs);
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(RulesHash, Mode, Maze, Invasion, new Dictionary<int, int>(fixedApcs));
	}

	public static BlackPurgatoryLayout Restore(PvfBlackPurgatoryCatalog catalog, Checkpoint saved)
	{
		return new BlackPurgatoryLayout(catalog, saved);
	}
}
