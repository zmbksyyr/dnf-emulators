using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115WeiyangApproximateCraft
{
	private readonly Cn115Inventory inventory;

	private readonly PvfWeiyangCatalog catalog;

	private readonly PvfWeiyangRewardCatalog rewards;

	private readonly PvfWeiyangOddCatalog odds;

	private readonly PvfWeiyangCompoundOutcomeCatalog outcomes;

	private readonly Cn115WeiyangCraftOptions options;

	private readonly Random random;

	private readonly byte[] tail;

	public Cn115WeiyangApproximateCraft(Cn115Inventory inventory, PvfWeiyangCatalog catalog, Cn115WeiyangCraftOptions options, Random? random = null)
	{
		this.inventory = inventory;
		this.catalog = catalog;
		this.options = options;
		this.random = random ?? Random.Shared;
		rewards = new PvfWeiyangRewardCatalog(catalog);
		odds = new PvfWeiyangOddCatalog(catalog.Rule("odddata.etc").GetProperty("tokens"));
		outcomes = new PvfWeiyangCompoundOutcomeCatalog(catalog);
		if (!(options.Policy != "approximate-v1"))
		{
			int[] compassFloorWeights = options.CompassFloorWeights;
			if (compassFloorWeights != null && compassFloorWeights.Length == 3 && !options.CompassFloorWeights.Any((int w) => w < 0) && ((IEnumerable<int>)options.CompassFloorWeights).Sum((Func<int, long>)((int w) => w)) > 0 && options.MagicPerAdditionalMonster >= 1)
			{
				tail = Convert.FromHexString(options.CompassTailHex);
				if (tail.Length != 8)
				{
					throw new InvalidDataException("Invalid approximate compass template");
				}
				return;
			}
		}
		throw new InvalidDataException("Invalid approximate crafting policy");
	}

	public Cn115WeiyangCraftDecisions Create()
	{
		return new Cn115WeiyangCraftDecisions
		{
			RealOptions = (PvfWeiyangCompoundOutcomeCatalog.Odd output, InventoryItemRecord a, InventoryItemRecord b) => Inherited(output, a, b, real: true),
			VirtualOutcome = ChooseVirtualOutcome,
			SealingItem = (InventoryItemRecord source, IReadOnlyList<PvfWeiyangCompoundOutcomeCatalog.Odd> candidates) =>
			{
				uint rarity = PvfNpcShopCatalog.Scalar(inventory.Equipment(source.Item), "[rarity]");
				PvfWeiyangCompoundOutcomeCatalog.Odd[] array = (from o in candidates
					where PvfNpcShopCatalog.Scalar(inventory.Equipment(o.Item), "[rarity]") == rarity
					orderby o.Item != source.Item, o.Item
					select o).ToArray();
				if (array.Length == 0)
				{
					throw new InvalidDataException("No equivalent current PVF sealing output");
				}
				return array[0].Item;
			},
			CompassOptions = RerollFragment,
			JadeCompass = FuseJade,
			CompassCompound = CompoundCompasses
		};
	}

	private byte[] FuseJade(InventoryItemRecord source, InventoryItemRecord jade)
	{
		bool flag = source.State.Length != 212 || jade.State.Length != 212 || jade.Address.Space != 47;
		if (!flag)
		{
			short slot = jade.Address.Slot;
			bool flag2 = ((slot < 100 || slot >= 200) ? true : false);
			flag = flag2;
		}
		if (!flag)
		{
			PvfWeiyangOddCatalog.Mount[] array = inventory.OddMounts(jade.Item);
			if (array != null && array.Length > 0 && !array.Contains(PvfWeiyangOddCatalog.Mount.Real, null) && catalog.Routes.TryGetValue(checked((int)source.Item), out (PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route) value))
			{
				PvfWeiyangPopulation pvfWeiyangPopulation = PvfWeiyangPopulation.Read(catalog.Scripts.GetProperty(catalog.Dungeons[value.Item2.Dungeon].Path).GetProperty("tokens"));
				if (pvfWeiyangPopulation.CommonCount == 0)
				{
					throw new InvalidDataException("This compass has no ordinary monster population");
				}
				WeiyangOddCn115.Option[] array2 = (from o in WeiyangOddCn115.Read(jade.State, real: false)
					where o.Id != 0
					select o).ToArray();
				PvfWeiyangCompoundOutcomeCatalog.Odd layout = outcomes.Virtual.FirstOrDefault((PvfWeiyangCompoundOutcomeCatalog.Odd o) => o.Item == jade.Item) ?? throw new InvalidDataException("Missing current PVF jade layout");
				if (array2.Length != layout.Options || array2.Where((WeiyangOddCn115.Option o, int i) => !odds.Virtual.TryGetValue(o.Id, out PvfWeiyangOddCatalog.Rule value2) || value2.Color != layout.Mounts[i] || o.Value < value2.Minimum || o.Value > value2.Maximum).Any())
				{
					throw new InvalidDataException("Invalid jade fusion options");
				}
				int @int = value.Item1.UnverifiedUpgradeHeader[0].GetInt32();
				int int2 = value.Item1.UnverifiedUpgradeHeader[1].GetInt32();
				if (@int <= 0 || int2 <= 0 || (long)@int * (long)int2 > 65535)
				{
					throw new InvalidDataException("Invalid current PVF fusion limit");
				}
				int num = BinaryPrimitives.ReadUInt16LittleEndian(source.State.AsSpan(138));
				int num2 = odds.Power(jade.State);
				if (num2 <= 0 || num >= @int * int2)
				{
					throw new InvalidDataException("Compass magic is already full or jade has no power");
				}
				int num3 = Math.Min(@int * int2, checked(num + num2));
				byte[] array3 = source.State.ToArray();
				BinaryPrimitives.WriteUInt16LittleEndian(array3.AsSpan(138), (ushort)num3);
				array3[137] = checked((byte)pvfWeiyangPopulation.CommonCountFor(array3, value.Item1));
				return array3;
			}
		}
		throw new InvalidDataException("Invalid jade fusion input");
	}

	private T Pick<T>(IReadOnlyList<T> pool, Func<T, int> weight)
	{
		long num = ((IEnumerable<T>)pool).Sum((Func<T, long>)((T x) => weight(x)));
		if (num <= 0)
		{
			throw new InvalidDataException("Empty positive craft pool");
		}
		long num2 = random.NextInt64(num);
		foreach (T item in pool)
		{
			if ((num2 -= weight(item)) < 0)
			{
				return item;
			}
		}
		throw new InvalidDataException("Invalid craft pool");
	}

	private byte[] RerollFragment(InventoryItemRecord source, InventoryItemRecord material, PvfWeiyangRewardCatalog.Floor floor, PvfWeiyangFusionCatalog fusion)
	{
		return RollFragmentOptions(source, material, floor, fusion);
	}

	private Cn115WeiyangCompassCompoundDecision CompoundCompasses(IReadOnlyList<InventoryItemRecord> sources, PvfWeiyangCatalog _)
	{
		(PvfWeiyangCatalog.Floor Floor, PvfWeiyangCatalog.Route Route) source = catalog.Routes[(int)sources[0].Item];
		PvfWeiyangCatalog.Dungeon dungeon = catalog.Dungeons[source.Route.Dungeon];
		int tradableCount = sources.Count(s =>
		{
			PvfContentRecord? def = inventory.Stackable(s.Item);
			return def != null && PvfUpgradeTicket.Values(def, "[attach type]").Length == 0;
		});
		bool produceTradable = tradableCount == sources.Count || (tradableCount > 0 && random.Next(sources.Count) < tradableCount);
		IGrouping<int, (PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route)>[] pool = FilterPool(strictTrade: true);
		if (pool.Length == 0)
		{
			pool = FilterPool(strictTrade: false);
		}
		(PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route)[] array = Pick(pool, (IGrouping<int, (PvfWeiyangCatalog.Floor Floor, PvfWeiyangCatalog.Route Route)> g) => options.CompassFloorWeights[g.Key - source.Floor.Number]).OrderBy(((PvfWeiyangCatalog.Floor Floor, PvfWeiyangCatalog.Route Route) r) => r.Route.Item).ToArray();
		(PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route) tuple = array[random.Next(array.Length)];
		List<PvfWeiyangRewardCatalog.CompassGroup> list = rewards.Floors[tuple.Item1.Number].Compasses.Where((PvfWeiyangRewardCatalog.CompassGroup g) => g.RawWeight > 0).ToList();
		byte[] array2 = new byte[16];
		for (int num = 0; num < tuple.Item1.OptionCount; num++)
		{
			PvfWeiyangRewardCatalog.CompassGroup compassGroup = Pick(list, (PvfWeiyangRewardCatalog.CompassGroup g) => g.RawWeight);
			array2[num] = Pick(compassGroup.Choices, (PvfWeiyangRewardCatalog.CompassChoice c) => c.RawWeight).Option;
			list.Remove(compassGroup);
		}
		tail.CopyTo(array2, 8);
		InitializeCompoundPopulation(tuple.Item2.Item, array2);
		uint goldCost = options.CompassGoldCost != 0 ? options.CompassGoldCost : checked((uint)(tuple.Item1.Number * 10000));
		return new Cn115WeiyangCompassCompoundDecision((uint)tuple.Item2.Item, array2, 1u, goldCost);

		IGrouping<int, (PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route)>[] FilterPool(bool strictTrade) =>
			(from r in catalog.Routes.Values.Where(((PvfWeiyangCatalog.Floor Floor, PvfWeiyangCatalog.Route Route) r) =>
				{
					if (r.Floor.Number >= source.Floor.Number && r.Floor.Number <= Math.Min(18, source.Floor.Number + 2) && catalog.Dungeons[r.Route.Dungeon].PartyLimit == dungeon.PartyLimit && catalog.Dungeons[r.Route.Dungeon].Type == "miang devil palace")
					{
						PvfContentRecord? pvfContentRecord = inventory.Stackable((uint)r.Route.Item);
						if ((object)pvfContentRecord != null)
						{
							return strictTrade
								? MatchesTrade(pvfContentRecord)
								: PvfUpgradeTicket.Values(pvfContentRecord, "[attach type]").Length != 0;
						}
					}
					return false;
				}).ToArray()
				group r by r.Floor.Number into g
				where options.CompassFloorWeights[g.Key - source.Floor.Number] > 0
				select g).ToArray();

		bool MatchesTrade(PvfContentRecord def)
		{
			JsonElement[] attach = PvfUpgradeTicket.Values(def, "[attach type]");
			return produceTradable ? attach.Length == 0 : attach.Length != 0;
		}
	}
}
