using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WeiyangApproximateLoot
{
	private readonly PvfWeiyangCatalog catalog;

	private readonly PvfWeiyangRewardCatalog rewards;

	private readonly PvfWeiyangCompoundOutcomeCatalog outputs;

	private readonly PvfWeiyangCompassCatalog compass;

	private readonly Cn115WeiyangLootOptions options;

	private readonly byte[] tail;

	private readonly Random random;

	public Cn115WeiyangApproximateLoot(PvfWeiyangCatalog catalog, PvfWeiyangRewardCatalog rewards, PvfWeiyangCompoundOutcomeCatalog outputs, Cn115WeiyangLootOptions options, Random? random = null)
	{
		this.catalog = catalog;
		this.rewards = rewards;
		this.outputs = outputs;
		this.options = options;
		this.random = random ?? Random.Shared;
		compass = new PvfWeiyangCompassCatalog(catalog.Rule("miangdevilpalaceinstancebuff.etc").GetProperty("tokens"));
		bool flag = options.Policy != "approximate-v1";
		if (!flag)
		{
			int weightDenominator = options.WeightDenominator;
			flag = ((weightDenominator < 10000 || weightDenominator > 1000000000) ? true : false);
		}
		bool flag2 = flag;
		if (!flag2)
		{
			int weightDenominator = options.SealedChancePerMillion;
			flag2 = ((weightDenominator < 0 || weightDenominator > 1000000) ? true : false);
		}
		if (flag2 || options.Quality > 999999999 || options.BossMaterials == null || options.BossMaterials.Length > 32)
		{
			throw new InvalidDataException("Invalid approximate Weiyang loot configuration");
		}
		tail = Convert.FromHexString(options.CompassTailHex);
		if (tail.Length != 8)
		{
			throw new InvalidDataException("Approximate compass tail must contain eight bytes");
		}
		Cn115WeiyangLootOptions.Material[] bossMaterials = options.BossMaterials;
		foreach (Cn115WeiyangLootOptions.Material material in bossMaterials)
		{
			flag2 = material.Item == 0 || material.FirstFloor < 1 || material.LastFloor > 18 || material.FirstFloor > material.LastFloor;
			if (!flag2)
			{
				bool flag3;
				switch (material.TicketKind)
				{
				case "any":
				case "single":
				case "party":
				case "trial":
				case "damaged":
					flag3 = true;
					break;
				default:
					flag3 = false;
					break;
				}
				flag2 = !flag3;
			}
			flag = flag2;
			if (!flag)
			{
				int chancePerMillion = material.ChancePerMillion;
				bool flag3 = ((chancePerMillion < 0 || chancePerMillion > 1000000) ? true : false);
				flag = flag3;
			}
			if (flag || material.MinimumCount < 1 || material.MaximumCount > 100 || material.MinimumCount > material.MaximumCount)
			{
				throw new InvalidDataException("Invalid approximate Weiyang boss material rule");
			}
		}
		foreach (PvfWeiyangRewardCatalog.Floor floor in rewards.Floors.Values)
		{
			int weightDenominator = catalog.Floors[floor.Number].OptionCount;
			if ((weightDenominator < 0 || weightDenominator > 8) ? true : false)
			{
				throw new InvalidDataException("Compass option count exceeds its wire layout");
			}
			long num = options.BossMaterials.Where((Cn115WeiyangLootOptions.Material r) => floor.Number >= r.FirstFloor && floor.Number <= r.LastFloor).Sum((Cn115WeiyangLootOptions.Material r) => ((long)r.ChancePerMillion * (long)((!(r.TicketKind == "party")) ? 1 : 5) + 999999) / 1000000);
			foreach (PvfWeiyangRewardCatalog.DropGroup[] value in floor.Drops.Values)
			{
				if (num + value.Sum((PvfWeiyangRewardCatalog.DropGroup g) => (((IEnumerable<PvfWeiyangRewardCatalog.Drop>)g.Entries).Sum((Func<PvfWeiyangRewardCatalog.Drop, long>)((PvfWeiyangRewardCatalog.Drop e) => e.RawWeight)) * 5 + options.WeightDenominator - 1) / options.WeightDenominator) > 255)
				{
					throw new InvalidDataException("Approximate Weiyang loot can exceed the ground packet budget");
				}
			}
		}
	}

	public Cn115WeiyangLoot Create(Cn115Inventory inventory, Func<WeiyangRunInfo, byte[], PvfWeiyangRewardCatalog.DropGroup[]?>? treasureGroups = null)
	{
		Cn115WeiyangLootOptions.Material[] bossMaterials = options.BossMaterials;
		foreach (Cn115WeiyangLootOptions.Material material in bossMaterials)
		{
			string type = PvfStackableInventoryRules.Read(inventory.Stackable(material.Item) ?? throw new InvalidDataException("Configured Weiyang material is absent from current PVF")).Type;
			if ((!(type == "[material]") && !(type == "[booster]")) || 1 == 0)
			{
				throw new InvalidDataException("Configured Weiyang extra must be a material or booster");
			}
		}
		return new Cn115WeiyangLoot(catalog, rewards, outputs, inventory, new Cn115WeiyangInstances(inventory, inventory.WeiyangOdds))
		{
			Draws = Draw,
			ExtraMaterials = Materials,
			TreasureGroups = treasureGroups
		};
	}

	public string TicketKind(WeiyangRunInfo run)
	{
		(PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route) tuple = catalog.Routes[checked((int)run.Compass.Item)];
		if (tuple.Item1.Number != run.Floor)
		{
			throw new InvalidDataException("Weiyang loot floor differs from its consumed compass");
		}
		PvfWeiyangCatalog.Dungeon dungeon = catalog.Dungeons[tuple.Item2.Dungeon];
		return dungeon.Type switch
		{
			"miang devil palace damaged" => "damaged", 
			"miang devil palace special" => "trial", 
			"miang devil palace" => (dungeon.PartyLimit == 1) ? "single" : "party", 
			_ => throw new InvalidDataException("Unsupported Weiyang loot ticket type"), 
		};
	}

	public static int RollCount(long weight, int denominator, Random random)
	{
		if (weight < 0 || denominator <= 0)
		{
			throw new ArgumentOutOfRangeException("weight");
		}
		checked
		{
			return (int)unchecked(weight / denominator) + (unchecked(weight % denominator > 0 && random.NextInt64(denominator) < weight % denominator) ? 1 : 0);
		}
	}

	private T Pick<T>(IReadOnlyList<T> rows, Func<T, int> weight)
	{
		long num = ((IEnumerable<T>)rows).Sum((Func<T, long>)((T x) => weight(x)));
		if (num <= 0)
		{
			throw new InvalidDataException("Empty positive PVF reward pool");
		}
		long num2 = random.NextInt64(num);
		foreach (T row in rows)
		{
			if ((num2 -= weight(row)) < 0)
			{
				return row;
			}
		}
		throw new InvalidDataException("Invalid PVF reward weights");
	}

	private long Boost(WeiyangRunInfo run, string effect, long weight)
	{
		int num = (options.ApplyAdditionalDropEffects ? (from e in compass.Effects(run.Compass.State)
			where e.Kind == effect
			select e).Sum((PvfWeiyangCompassCatalog.Effect e) => e.Value) : 0);
		if ((num < 0 || num > 400) ? true : false)
		{
			throw new InvalidDataException("Unsupported approximate additional-drop effect");
		}
		return checked(weight * (100 + num)) / 100;
	}

	public IReadOnlyList<Cn115WeiyangLoot.Selection> Draw(WeiyangRunInfo run, string actor, PvfWeiyangRewardCatalog.DropGroup[] groups)
	{
		string text = TicketKind(run);
		List<Cn115WeiyangLoot.Selection> list = new List<Cn115WeiyangLoot.Selection>();
		for (int i = 0; i < groups.Length; i++)
		{
			PvfWeiyangRewardCatalog.DropGroup dropGroup = groups[i];
			if (dropGroup.Kind == "[group single play]" && text != "single")
			{
				continue;
			}
			(PvfWeiyangRewardCatalog.Drop, int)[] array = (from x in dropGroup.Entries.Select((PvfWeiyangRewardCatalog.Drop row, int index) => (row: row, index: index))
				where x.row.RawWeight > 0
				select x).ToArray();
			if (array.Length == 0)
			{
				continue;
			}
			bool flag = array.All(((PvfWeiyangRewardCatalog.Drop row, int index) x) => outputs.Real.Concat(outputs.Virtual).Any((PvfWeiyangCompoundOutcomeCatalog.Odd o) => o.Item == x.row.Item));
			long weight = ((IEnumerable<(PvfWeiyangRewardCatalog.Drop, int)>)array).Sum((Func<(PvfWeiyangRewardCatalog.Drop, int), long>)(((PvfWeiyangRewardCatalog.Drop row, int index) x) => x.row.RawWeight));
			int num = ((actor == "[treasure]") ? 1 : RollCount(Boost(run, flag ? "OddAdditionalDrop" : "CompassAdditionalDrop", weight), options.WeightDenominator, random));
			if (((text == "trial" && actor == "[boss]") & flag) && options.TrialBossGuaranteesJades)
			{
				num = Math.Max(1, num);
			}
			for (int num2 = 0; num2 < num; num2++)
			{
				(PvfWeiyangRewardCatalog.Drop, int) tuple = Pick(array, ((PvfWeiyangRewardCatalog.Drop row, int index) x) => x.row.RawWeight);
				uint item = tuple.Item1.Item;
				PvfWeiyangCompoundOutcomeCatalog.Odd[] array2 = (from o in outputs.Real.Concat(outputs.Virtual)
					where o.Item == item
					select o).ToArray();
				(PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route) value;
				if (array2.Length != 0)
				{
					PvfWeiyangCompoundOutcomeCatalog.Odd odd = array2.FirstOrDefault((PvfWeiyangCompoundOutcomeCatalog.Odd o) => o.Trade == "trade");
					string seal = ((random.Next(1000000) < options.SealedChancePerMillion) ? "seal" : "unseal");
					if ((object)odd == null)
					{
						odd = array2.Single((PvfWeiyangCompoundOutcomeCatalog.Odd o) => o.Trade == seal);
					}
					PvfWeiyangCompoundOutcomeCatalog.Odd odd2 = odd;
					bool flag2 = outputs.Real.Contains(odd2);
					List<WeiyangOddCn115.Option> list2 = new List<WeiyangOddCn115.Option>();
					for (int num3 = 0; num3 < odd2.Options; num3++)
					{
						string text2 = ((!flag2) ? (odd2.Mounts[num3] switch
						{
							PvfWeiyangOddCatalog.Mount.Red => "[virtual red]", 
							PvfWeiyangOddCatalog.Mount.Blue => "[virtual blue]", 
							PvfWeiyangOddCatalog.Mount.Green => "[virtual green]", 
							_ => throw new InvalidDataException("Invalid jade color"), 
						}) : "[real]");
						string key = text2;
						PvfWeiyangRewardCatalog.OddBand oddBand = Pick(rewards.Floors[run.Floor].Odds[key].Bands, (PvfWeiyangRewardCatalog.OddBand b) => b.RawWeight);
						list2.Add(new WeiyangOddCn115.Option(oddBand.Option, random.Next(oddBand.Minimum, oddBand.Maximum + 1)));
					}
					list.Add(new Cn115WeiyangLoot.Selection(i, tuple.Item2, options.Quality, odd2.Trade, list2.ToArray()));
				}
				else if (catalog.Routes.TryGetValue(checked((int)item), out value))
				{
					list.Add(new Cn115WeiyangLoot.Selection(i, tuple.Item2, 0u, null, null, NewCompass(value.Item1.Number)));
				}
				else
				{
					list.Add(new Cn115WeiyangLoot.Selection(i, tuple.Item2, 0u));
				}
			}
		}
		return list;
	}

	private byte[] NewCompass(int floor)
	{
		List<PvfWeiyangRewardCatalog.CompassGroup> list = rewards.Floors[floor].Compasses.Where((PvfWeiyangRewardCatalog.CompassGroup g) => g.RawWeight > 0 && g.Choices.Any((PvfWeiyangRewardCatalog.CompassChoice c) => c.RawWeight > 0)).ToList();
		int optionCount = catalog.Floors[floor].OptionCount;
		if (list.Count < optionCount)
		{
			throw new InvalidDataException("Insufficient distinct compass effect groups");
		}
		byte[] array = new byte[16];
		tail.CopyTo(array, 8);
		for (int num = 0; num < optionCount; num++)
		{
			PvfWeiyangRewardCatalog.CompassGroup compassGroup = Pick(list, (PvfWeiyangRewardCatalog.CompassGroup g) => g.RawWeight);
			list.Remove(compassGroup);
			array[num] = Pick(compassGroup.Choices, (PvfWeiyangRewardCatalog.CompassChoice c) => c.RawWeight).Option;
		}
		return array;
	}

	public IReadOnlyList<(uint Item, uint Count)> Materials(WeiyangRunInfo run, string actor)
	{
		if (actor != "[boss]")
		{
			return Array.Empty<(uint, uint)>();
		}
		string text = TicketKind(run);
		List<(uint, uint)> list = new List<(uint, uint)>();
		Cn115WeiyangLootOptions.Material[] bossMaterials = options.BossMaterials;
		foreach (Cn115WeiyangLootOptions.Material material in bossMaterials)
		{
			if (run.Floor >= material.FirstFloor && run.Floor <= material.LastFloor && (!(material.TicketKind != "any") || !(material.TicketKind != text)))
			{
				int num = RollCount((material.TicketKind == "party") ? Boost(run, "PartyCompassAdditionalDrop", material.ChancePerMillion) : material.ChancePerMillion, 1000000, random);
				for (int j = 0; j < num; j++)
				{
					list.Add((material.Item, checked((uint)random.Next(material.MinimumCount, material.MaximumCount + 1))));
				}
			}
		}
		return list;
	}
}
