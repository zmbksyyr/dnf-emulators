using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class PvfTrainingRoom
{
	public const uint Dungeon = 5000u;

	public const string Path = "dungeon/poongjintrainingroom/poongjintrainingroom.dgn";

	public static bool Matches(int dungeon, string path)
	{
		if ((long)dungeon == 5000)
		{
			return string.Equals(path.Replace('\\', '/'), "dungeon/poongjintrainingroom/poongjintrainingroom.dgn", StringComparison.OrdinalIgnoreCase);
		}
		return false;
	}

	public static QuestAdventureProfile Apply(IReadOnlyList<PvfToken> tokens, QuestAdventureProfile profile)
	{
		if (profile.Id != 5000 || profile.Quest != 0 || profile.Rooms.Length != 1 || profile.Rooms[0].Map.MapId != 36250 || profile.Rooms[0].Map.Records.Length != 0 || profile.Rooms[0].Layers.Length != 0 || profile.Rooms[0].WarpTargets.Length != 0 || profile.Rooms[0].Map.Prefix[0] != 0 || profile.Rooms[0].Map.Prefix[1] != 0 || tokens.Count((PvfToken t) => t.Kind == 3 && t.Text == "[maze info]") != 1)
		{
			throw new InvalidDataException("Unsupported practice room layout");
		}
		byte[] array = Convert.FromHexString(profile.RequestHex);
		array[8] = 1;
		byte[] array2 = Convert.FromHexString(profile.InfoHex);
		if (array2[7] != 0 || array2[8] != 0 || array2[9] != 0)
		{
			throw new InvalidDataException("Unsupported practice maze");
		}
		byte b;
		array2[11] = (b = byte.MaxValue);
		array2[10] = b;
		array2[12] = 1;
		array2[16] = 1;
		byte[] array3 = Convert.FromHexString(profile.SelectionHex);
		array3[1] = (array3[2] = 0);
		array3[21] = 1;
		return profile with
		{
			IsTrainingRoom = true,
			NoFatigue = true,
			FreeSkillMaterials = true,
			DisableExperience = true,
			DisableDrop = true,
			DisableCardReward = true,
			NoClearGold = true,
			RequestHex = Convert.ToHexString(array),
			InfoHex = Convert.ToHexString(array2),
			SelectionHex = Convert.ToHexString(array3)
		};
	}
}
