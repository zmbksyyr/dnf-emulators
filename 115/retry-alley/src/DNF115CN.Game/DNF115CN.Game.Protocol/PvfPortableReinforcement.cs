using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfPortableReinforcement
{
	private readonly (PvfPortableAmplification.Step Weapon, PvfPortableAmplification.Step Other)[] steps;

	public PvfPortableReinforcement(JsonElement source)
	{
		JsonElement[] array = source.GetProperty("scripts").GetProperty("etc/upgrade.etc").GetProperty("tokens")
			.EnumerateArray()
			.ToArray();
		int num = Array.FindIndex(array, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[table type]");
		int num2 = Array.FindIndex(array, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[/table]");
		if (num < 0 || num2 <= num + 2 || array[num + 1][1].GetString() != "normal" || (num2 - num - 2) % 24 != 0)
		{
			throw new InvalidDataException("Unsupported CN reinforcement table shape");
		}
		steps = new(PvfPortableAmplification.Step, PvfPortableAmplification.Step)[(num2 - num - 2) / 24];
		for (int num3 = 0; num3 < steps.Length; num3++)
		{
			JsonElement[] row = array.AsSpan(num + 2 + num3 * 24, 24).ToArray();
			if (row.Any(delegate(JsonElement t)
			{
				int @int = t[0].GetInt32();
				bool flag = ((@int == 0 || @int == 2) ? true : false);
				return !flag;
			}) || row[14][1].GetInt32() <= 0 || row[15][1].GetInt32() <= 0)
			{
				throw new InvalidDataException("Invalid reinforcement row");
			}
			steps[num3] = (Weapon: Read(8, 10), Other: Read(9, 12));
			PvfPortableAmplification.Step Read(int rate, int penalty)
			{
				PvfPortableAmplification.Step step = new PvfPortableAmplification.Step(row[rate][1].GetInt32(), row[penalty][1].GetInt32(), row[penalty + 1][1].GetInt32());
				int failureWeight = step.FailureWeight;
				bool flag = ((failureWeight < 0 || failureWeight > 100000) ? true : false);
				bool flag2 = flag;
				if (!flag2)
				{
					int penalty2 = step.Penalty;
					bool flag3 = ((penalty2 < 1 || penalty2 > 3) ? true : false);
					flag2 = flag3;
				}
				if (flag2 || step.Decrease < 0)
				{
					throw new InvalidDataException("Invalid reinforcement outcome");
				}
				return step;
			}
		}
	}

	public PvfPortableAmplification.Step Require(PvfContentRecord source, byte level, bool weapon, bool protectedDestruction = false)
	{
		JsonElement[] array = PvfUpgradeTicket.Values(source, "[action type]");
		if (!Matches(source) || array.Length != ((array[0].GetString() == "[portable upgrade]") ? 3 : 4) || array[1].GetInt32() < 0 || array[2].GetInt32() < array[1].GetInt32() || level < array[1].GetInt32() || level > array[2].GetInt32() || level >= 31 || level >= steps.Length)
		{
			throw new InvalidDataException("Portable reinforcer level restriction");
		}
		PvfPortableAmplification.Step step = (weapon ? steps[level].Weapon : steps[level].Other);
		if (step.Penalty == 3 && !protectedDestruction)
		{
			throw new InvalidDataException("Unprotected destruction compensation is not implemented");
		}
		checked
		{
			if (array.Length == 4)
			{
				int @int = array[3].GetInt32();
				if ((@int < 0 || @int > 100000) ? true : false)
				{
					throw new InvalidDataException("Invalid reinforcer bonus");
				}
				step = step with
				{
					FailureWeight = 100000 - (int)Math.Min(100000L, unchecked(checked((100000L - unchecked((long)step.FailureWeight)) * (100000L + unchecked((long)@int))) / 100000))
				};
			}
			return step;
		}
	}

	public static bool Matches(PvfContentRecord source)
	{
		JsonElement[] array = PvfUpgradeTicket.Values(source, "[action type]");
		bool flag = array != null && array.Length > 0 && array[0].ValueKind == JsonValueKind.String;
		if (flag)
		{
			string text = array[0].GetString();
			bool flag2 = ((text == "[portable upgrade]" || text == "[new portable upgrade]") ? true : false);
			flag = flag2;
		}
		return flag;
	}

	public static PvfUpgradeTicket TargetRule(PvfContentRecord source, byte level)
	{
		return PvfPortableAmplification.TargetRule(source, level)with
		{
			Mode = 0
		};
	}
}
