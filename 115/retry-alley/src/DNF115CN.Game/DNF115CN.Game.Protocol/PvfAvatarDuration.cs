using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfAvatarDuration
{
	private static readonly bool AllowMissingDurationTable =
		!string.Equals(Environment.GetEnvironmentVariable("DFO_AVATAR_NO_DURATION"), "0", StringComparison.Ordinal);

	public static uint Days(PvfContentRecord source, byte selection)
	{
		// 无 [avatar type select] 表的时装/光环包：视为永久（0 天），而不是整包拒绝。
		// 开关 DFO_AVATAR_NO_DURATION=0 可恢复原版行为（抛异常）。
		if (AllowMissingDurationTable && !source.Sections.TryGetProperty("[avatar type select]", out _))
		{
			return 0;
		}
		if (selection == 0 || !source.Sections.TryGetProperty("[avatar type select]", out var groups) || groups.GetArrayLength() == 0 || groups.EnumerateArray().Any((JsonElement g) => !JsonElement.DeepEquals(g, groups[0])))
		{
			throw new InvalidDataException("Missing or ambiguous avatar duration table");
		}
		JsonElement jsonElement = groups[0];
		int num = 1;
		int num2 = 0;
		uint? num3 = null;
		while (num2 < jsonElement.GetArrayLength())
		{
			if (num2 + 7 > jsonElement.GetArrayLength() || !jsonElement[num2].TryGetUInt32(out var value))
			{
				throw new InvalidDataException("Truncated avatar duration row");
			}
			for (int num4 = 1; num4 < 7; num4++)
			{
				if (!jsonElement[num2 + num4].TryGetInt32(out var _))
				{
					throw new InvalidDataException("Invalid avatar duration row");
				}
			}
			int @int = jsonElement[num2 + 6].GetInt32();
			bool flag = ((@int < 0 || @int > 16) ? true : false);
			if (flag || num2 + 7 + @int > jsonElement.GetArrayLength())
			{
				throw new InvalidDataException("Invalid avatar socket count");
			}
			for (int num5 = 0; num5 < @int; num5++)
			{
				if (jsonElement[num2 + 7 + num5].ValueKind != JsonValueKind.String)
				{
					throw new InvalidDataException("Invalid avatar socket declaration");
				}
			}
			if (num == selection)
			{
				num3 = value;
			}
			num2 += 7 + @int;
			num++;
		}
		return num3 ?? throw new InvalidDataException("Avatar duration selection is outside its table");
	}
}
