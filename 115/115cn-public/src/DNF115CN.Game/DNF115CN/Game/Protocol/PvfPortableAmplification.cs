using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfPortableAmplification
{
	public sealed record Step(int FailureWeight, int Penalty, int Decrease);

	private readonly Step[] steps;

	public PvfPortableAmplification(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfPortableAmplification(JsonElement source)
	{
		JsonElement[] array = source.GetProperty("scripts").GetProperty("etc/amplifyupgrade.etc").GetProperty("tokens")
			.EnumerateArray()
			.ToArray();
		int num = Array.FindIndex(array, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[table type]");
		int num2 = Array.FindIndex(array, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[/table]");
		if (num < 0 || num2 <= num + 2 || array[num + 1][1].GetString() != "amplify" || (num2 - num - 2) % 24 != 0)
		{
			throw new InvalidDataException("Unsupported 115CN amplification table shape");
		}
		steps = new Step[(num2 - num - 2) / 24];
		for (int num3 = 0; num3 < steps.Length; num3++)
		{
			Span<JsonElement> span = array.AsSpan(num + 2 + num3 * 24, 24);
			if (span.ToArray().Any((JsonElement t) =>
			{
				int int4 = t[0].GetInt32();
				bool flag4 = ((int4 == 0 || int4 == 2) ? true : false);
				return !flag4;
			}))
			{
				throw new InvalidDataException("Non-numeric amplification row");
			}
			int @int = span[8][1].GetInt32();
			int int2 = span[10][1].GetInt32();
			int int3 = span[11][1].GetInt32();
			bool flag = ((@int < 0 || @int > 100000) ? true : false);
			bool flag2 = flag;
			if (!flag2)
			{
				bool flag3 = ((int2 < 1 || int2 > 3) ? true : false);
				flag2 = flag3;
			}
			if (flag2 || int3 < 0 || span[14][1].GetInt32() <= 0 || span[15][1].GetInt32() != num3 + 1)
			{
				throw new InvalidDataException("Invalid amplification row controls");
			}
			steps[num3] = new Step(@int, int2, int3);
		}
	}

	public Step Require(PvfContentRecord source, byte level, bool protectedDestruction = false)
	{
		JsonElement[] array = PvfUpgradeTicket.Values(source, "[action type]");
		if (!Matches(source) || ((array[0].GetString() == "[portable amplify]") ? (array.Length != 3) : (array.Length != 4)) || array[1].GetInt32() < 0 || array[2].GetInt32() < array[1].GetInt32() || level < array[1].GetInt32() || level > array[2].GetInt32() || level >= 31 || level >= steps.Length)
		{
			throw new InvalidDataException("Unsupported portable amplifier or current upgrade level");
		}
		Step step = steps[level];
		if (step.Penalty == 3 && !protectedDestruction)
		{
			throw new InvalidDataException("Destructive amplification and compensation are not implemented");
		}
		if (array.Length == 4)
		{
			int @int = array[3].GetInt32();
			if ((@int < 0 || @int > 100000) ? true : false)
			{
				throw new InvalidDataException("Invalid portable amplification success bonus");
			}
			long num = Math.Min(100000L, (100000L - (long)step.FailureWeight) * (100000L + (long)@int) / 100000);
			step = step with
			{
				FailureWeight = checked(100000 - (int)num)
			};
		}
		return step;
	}

	public static bool Matches(PvfContentRecord source)
	{
		JsonElement[] array = PvfUpgradeTicket.Values(source, "[action type]");
		bool flag = array != null && array.Length > 0 && array[0].ValueKind == JsonValueKind.String;
		if (flag)
		{
			string text = array[0].GetString();
			bool flag2 = ((text == "[portable amplify]" || text == "[new portable amplify]") ? true : false);
			flag = flag2;
		}
		return flag;
	}

	public static bool SupportsMetadata(PvfContentRecord source, string tag, bool permanentItems)
	{
		switch (tag)
		{
		case "[action type]":
			return true;
		case "[seria welcome]":
			return PvfUpgradeTicket.Values(source, tag).Length == 0;
		case "[value]":
		{
			JsonElement[] array2 = PvfUpgradeTicket.Values(source, tag);
			uint value;
			return array2 != null && array2.Length == 1 && array2[0].ValueKind == JsonValueKind.Number && array2[0].TryGetUInt32(out value);
		}
		case "[action usable server type]":
		{
			JsonElement[] array = PvfUpgradeTicket.Values(source, tag);
			return array != null && array.Length == 1 && array[0].GetString() == "[general server]";
		}
		case "[weekly delete item]":
		case "[able expire by em]":
			return permanentItems;
		default:
			return false;
		}
	}

	public static PvfUpgradeTicket TargetRule(PvfContentRecord source, byte level)
	{
		JsonElement[] array = PvfUpgradeTicket.Values(source, "[check usable itemlevel]");
		int num = array.Length;
		bool flag = ((num == 0 || num == 2) ? true : false);
		if (!flag || (array.Length == 2 && (array[0].GetInt32() < 0 || array[1].GetInt32() < array[0].GetInt32())))
		{
			throw new InvalidDataException("Invalid portable amplifier equipment range");
		}
		return new PvfUpgradeTicket(1, checked((byte)(level + 1)), 0, (array.Length != 0) ? array[0].GetInt32() : 0, (array.Length == 0) ? int.MaxValue : array[1].GetInt32());
	}
}
