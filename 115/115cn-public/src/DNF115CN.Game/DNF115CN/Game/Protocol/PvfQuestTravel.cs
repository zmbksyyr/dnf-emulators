using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record PvfQuestTravel(uint Town, uint Area, ushort X, ushort Y, byte Minimum, ushort[] Required, ushort[] Excluded)
{
	public static bool Supports(PvfContentRecord? item)
	{
		if ((object)item == null)
		{
			return false;
		}
		JsonElement sections = item.Sections;
		if (sections.TryGetProperty("[action type]", out var value) && value.GetArrayLength() == 1 && value[0].GetArrayLength() == 1 && value[0][0].GetString() == "[move to airship]" && sections.TryGetProperty("[stackable type]", out var value2) && value2[0][0].GetString() == "[unlimited waste]" && sections.TryGetProperty("[use action packet]", out var value3))
		{
			return value3[0][0].GetInt32() == 1;
		}
		return false;
	}
}
