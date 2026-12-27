using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class PvfBoostUpTraining
{
	public static bool IsTraining(IReadOnlyList<PvfToken> tokens)
	{
		for (int i = 0; i + 1 < tokens.Count; i++)
		{
			if (tokens[i].Kind == 3 && tokens[i].Text == "[dungeon mode script]" && tokens[i + 1].Text == "BoostUp")
			{
				return true;
			}
		}
		return false;
	}

	public static QuestAdventureProfile Apply(IReadOnlyList<PvfToken> tokens, QuestAdventureProfile profile)
	{
		if (!IsTraining(tokens))
		{
			throw new InvalidDataException("DGN is not BoostUp simulation training");
		}
		if (!new string[5] { "[no fatigue]", "[disable exp]", "[disable drop item]", "[disable clear reward]", "[ignore durability]" }.All(Has))
		{
			throw new InvalidDataException("BoostUp simulation training lacks its explicit no-consumption/reward policy");
		}
		int num = Enumerable.Range(0, tokens.Count - 1).FirstOrDefault((int i) => tokens[i].Text == "[free skill consume item]", -1);
		if (num < 0 || tokens[num + 1].Kind != 0 || tokens[num + 1].Bits != 1)
		{
			throw new InvalidDataException("BoostUp simulation training lacks free skill consumption");
		}
		byte[] array = Convert.FromHexString(profile.SelectionHex);
		byte[] array2 = Convert.FromHexString(profile.InfoHex);
		if (array.Length != 56 || array2.Length != 64)
		{
			throw new InvalidDataException("Invalid BoostUp entry envelope");
		}
		byte[] array3 = new byte[45];
		array3[3] = 1;
		array = DungeonSelectionEmptyCn115.Build(new DungeonSelectionEmptyCn115.Body(array3, array.AsSpan(45, 5).ToArray()));
		byte b;
		array2[11] = (b = byte.MaxValue);
		array2[10] = b;
		array2[16] = 1;
		return profile with
		{
			IsBoostUpTraining = true,
			FreeSkillMaterials = true,
			NoFatigue = true,
			DisableExperience = true,
			DisableDrop = true,
			DisableCardReward = true,
			NoClearGold = true,
			SelectionHex = Convert.ToHexString(array),
			InfoHex = Convert.ToHexString(array2)
		};
		bool Has(string label)
		{
			return tokens.Any((PvfToken t) => t.Kind == 3 && t.Text == label);
		}
	}
}
