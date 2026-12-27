using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfClientQuestHelper
{
	public static bool Handles(string tag)
	{
		switch (tag)
		{
		case "[summon apc]":
		case "[expert type]":
		case "[sub type]":
		case "[usable period]":
			return true;
		default:
			return false;
		}
	}

	public static bool Validate(PvfContentRecord item)
	{
		if (!item.Sections.TryGetProperty("[summon apc]", out var value) || value.GetArrayLength() != 1)
		{
			return false;
		}
		int[] array = (from v in value[0].EnumerateArray()
			select v.GetInt32()).ToArray();
		if (array.Length != 5 || array[0] <= 0 || array[1] != -1 || array[2] != -1 || array[3] <= 0 || array[4] != 1 || item.Sections.GetProperty("[expert type]")[0][0].GetString() != "[doll_controller]" || item.Sections.GetProperty("[sub type]")[0][0].GetInt32() != 2)
		{
			throw new InvalidDataException("Unverified quest helper summon descriptor");
		}
		return true;
	}
}
