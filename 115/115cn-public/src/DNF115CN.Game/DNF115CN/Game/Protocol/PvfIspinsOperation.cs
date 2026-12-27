using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public static class PvfIspinsOperation
{
	public static bool Succeeded(PvfLegionCatalog.Definition rule, LegionRun run)
	{
		bool flag = rule.Name != "Ispins" || run.Content != rule.Name || run.RulesHash != rule.RulesHash;
		if (!flag)
		{
			LegionRun.RunState state = run.State;
			bool flag2 = (uint)(state - 5) <= 3u;
			flag = !flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Ispins operation requires its defeated, owned rule set");
		}
		PvfLegionCatalog.Operation operation = rule.Operations[run.SelectedId];
		LegionRun.Offer offer = run.Offers.Single((LegionRun.Offer o) => o.Id == run.SelectedId);
		checked
		{
			switch (operation.Type)
			{
			case 6:
				if (offer.FixedValue > 0)
				{
					return run.ClearMilliseconds <= unchecked((long)offer.FixedValue) * 60000L;
				}
				break;
			case 3:
			case 8:
			case 11:
			case 13:
			case 22:
			case 23:
				return true;
			}
			throw new InvalidDataException("Unsupported Ispins operation semantics");
		}
	}

	public static int CoinLimit(PvfLegionCatalog.Definition rule, int operation, int dungeonDefault)
	{
		if (rule.Name != "Ispins" || dungeonDefault < 0 || !rule.Operations.TryGetValue(operation, out PvfLegionCatalog.Operation value))
		{
			throw new InvalidDataException("Invalid Ispins coin rule");
		}
		int[] coinRules = value.CoinRules;
		if (coinRules != null)
		{
			switch (coinRules.Length)
			{
			case 1:
			{
				int num = coinRules[0];
				if (num < 0)
				{
					break;
				}
				return num;
			}
			case 0:
				return dungeonDefault;
			}
		}
		throw new InvalidDataException("Unknown Ispins allow-coin layout");
	}

	public static int PotionLimit(PvfLegionCatalog.Definition rule, LegionRun run, int dungeonDefault)
	{
		if (rule.Name != "Ispins" || run.RulesHash != rule.RulesHash || dungeonDefault < 0)
		{
			throw new InvalidDataException("Invalid Ispins potion rule");
		}
		if (rule.Operations[run.SelectedId].Type != 13)
		{
			return dungeonDefault;
		}
		double value = run.Offers.Single((LegionRun.Offer o) => o.Id == run.SelectedId).Value;
		if (value < 0.0 || value != Math.Truncate(value) || value > (double)dungeonDefault)
		{
			throw new InvalidDataException("Invalid reduced potion allowance");
		}
		return checked((int)value);
	}
}
