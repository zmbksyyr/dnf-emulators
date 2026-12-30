using System;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Game.Protocol;

public sealed class PvfRubyCurseAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	private readonly PvfAdventureBuilder builder = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));

	public QuestAdventureProfile Build(int dungeon, uint seed)
	{
		Random random = new Random((int)seed);
		PvfRubyCurseCatalog.FloorRule floorRule = content.GetRubyCurse().FindFloor(dungeon);
		int num = (((object)floorRule != null) ? random.Next(floorRule.Mazes.Length) : 0);
		return Build(dungeon, num, ((object)floorRule != null) ? random.Next(floorRule.Mazes[num].BossCells.Length) : 0, random.Next);
	}

	public QuestAdventureProfile Build(int dungeon, int maze, int bossCell, Func<int, int> choose)
	{
		PvfRubyCurseCatalog rubyCurse = content.GetRubyCurse();
		PvfRubyCurseCatalog.FloorRule floorRule = rubyCurse.FindFloor(dungeon);
		if ((object)floorRule != null)
		{
			if (maze < 0 || maze >= floorRule.Mazes.Length || bossCell < 0 || bossCell >= floorRule.Mazes[maze].BossCells.Length)
			{
				throw new InvalidDataException("Unregistered Ruby layout");
			}
			return builder.BuildRubyCurse(rubyCurse, floorRule, maze, bossCell, choose, envelope);
		}
		if (!rubyCurse.HiddenDungeons.ContainsKey(dungeon) || maze != 0 || bossCell != 0)
		{
			throw new InvalidDataException("Unregistered Ruby hidden encounter");
		}
		return builder.BuildLegacyRaid(dungeon, 0, 0, envelope).Profile;
	}
}
