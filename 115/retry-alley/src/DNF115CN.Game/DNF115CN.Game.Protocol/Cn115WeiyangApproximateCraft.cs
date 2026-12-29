using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WeiyangApproximateCraft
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
			VirtualOutcome = delegate(PvfWeiyangCompoundOutcomeCatalog _, IReadOnlyList<PvfWeiyangCompoundOutcomeCatalog.Odd> candidates, InventoryItemRecord a, InventoryItemRecord b)
			{
				HashSet<PvfWeiyangOddCatalog.Mount> colors = inventory.OddMounts(a.Item).Concat(inventory.OddMounts(b.Item)).ToHashSet();
				PvfWeiyangCompoundOutcomeCatalog.Odd[] array = candidates.Where((PvfWeiyangCompoundOutcomeCatalog.Odd o) => o.Mounts.All(colors.Contains)).ToArray();
				if (array.Length == 0)
				{
					throw new InvalidDataException("No current PVF virtual output for source colors");
				}
				PvfWeiyangCompoundOutcomeCatalog.Odd odd = array[random.Next(array.Length)];
				return (Item: odd.Item, Options: Inherited(odd, a, b, real: false));
			},
			SealingItem = delegate(InventoryItemRecord source, IReadOnlyList<PvfWeiyangCompoundOutcomeCatalog.Odd> candidates)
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
				int num4 = num3 / int2 / options.MagicPerAdditionalMonster - num / int2 / options.MagicPerAdditionalMonster;
				array3[137] = checked((byte)Math.Min(255, Math.Max(pvfWeiyangPopulation.CommonCount, array3[137]) + num4));
				BinaryPrimitives.WriteUInt16LittleEndian(array3.AsSpan(138), (ushort)num3);
				return array3;
			}
		}
		throw new InvalidDataException("Invalid jade fusion input");
	}

	private WeiyangOddCn115.Option[] Inherited(PvfWeiyangCompoundOutcomeCatalog.Odd output, InventoryItemRecord a, InventoryItemRecord b, bool real)
	{
		IReadOnlyDictionary<byte, PvfWeiyangOddCatalog.Rule> rules = (real ? odds.Real : odds.Virtual);
		WeiyangOddCn115.Option[] pool = (from o in WeiyangOddCn115.Read(a.State, real).Concat(WeiyangOddCn115.Read(b.State, real))
			where o.Id != 0 && rules.TryGetValue(o.Id, out PvfWeiyangOddCatalog.Rule value) && o.Value >= value.Minimum && o.Value <= value.Maximum
			select o).ToArray();
		return Enumerable.Range(0, output.Options).Select(delegate(int i)
		{
			WeiyangOddCn115.Option[] array = pool.Where((WeiyangOddCn115.Option o) => real || rules[o.Id].Color == output.Mounts[i]).ToArray();
			if (array.Length == 0)
			{
				throw new InvalidDataException("No valid inherited odd option for output color");
			}
			return array[random.Next(array.Length)];
		}).ToArray();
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
		if (material.Address.Space != 0 || !fusion.MaterialItems.Contains(material.Item))
		{
			throw new InvalidDataException("Fragment fusion requires a current PVF fragment");
		}
		byte[] values = source.State.AsSpan(128, 8).ToArray();
		HashSet<byte> extras = fusion.SingleAdditionalOptions.Concat(fusion.PartyAdditionalOptions).ToHashSet();
		int[] array = (from i in Enumerable.Range(0, 8)
			where values[i] != 0 && !extras.Contains(values[i])
			select i).ToArray();
		if (array.Length == 0)
		{
			throw new InvalidDataException("Compass has no normal property to reroll");
		}
		int slot = array[random.Next(array.Length)];
		HashSet<byte> others = values.Where((byte _, int i) => i != slot).ToHashSet();
		PvfWeiyangRewardCatalog.CompassGroup[] pool = floor.Compasses.Where((PvfWeiyangRewardCatalog.CompassGroup g) => g.RawWeight > 0 && !g.Choices.Any((PvfWeiyangRewardCatalog.CompassChoice c) => others.Contains(c.Option))).ToArray();
		PvfWeiyangRewardCatalog.CompassGroup compassGroup = Pick(pool, (PvfWeiyangRewardCatalog.CompassGroup g) => g.RawWeight);
		values[slot] = Pick(compassGroup.Choices, (PvfWeiyangRewardCatalog.CompassChoice c) => c.RawWeight).Option;
		return values;
	}

	private Cn115WeiyangCompassCompoundDecision CompoundCompasses(IReadOnlyList<InventoryItemRecord> sources, PvfWeiyangCatalog _)
	{
		(PvfWeiyangCatalog.Floor Floor, PvfWeiyangCatalog.Route Route) source = catalog.Routes[(int)sources[0].Item];
		PvfWeiyangCatalog.Dungeon dungeon = catalog.Dungeons[source.Route.Dungeon];
		IGrouping<int, (PvfWeiyangCatalog.Floor Floor, PvfWeiyangCatalog.Route Route)>[] pool = (from r in catalog.Routes.Values.Where<(PvfWeiyangCatalog.Floor Floor, PvfWeiyangCatalog.Route Route)>(delegate((PvfWeiyangCatalog.Floor Floor, PvfWeiyangCatalog.Route Route) r)
			{
				if (r.Floor.Number >= source.Floor.Number && r.Floor.Number <= Math.Min(18, source.Floor.Number + 2) && catalog.Dungeons[r.Route.Dungeon].PartyLimit == dungeon.PartyLimit && catalog.Dungeons[r.Route.Dungeon].Type == "miang devil palace")
				{
					PvfContentRecord pvfContentRecord = inventory.Stackable((uint)r.Route.Item);
					if ((object)pvfContentRecord != null)
					{
						return PvfUpgradeTicket.Values(pvfContentRecord, "[attach type]").Length == 0;
					}
				}
				return false;
			}).ToArray()
			group r by r.Floor.Number into g
			where options.CompassFloorWeights[g.Key - source.Floor.Number] > 0
			select g).ToArray();
		(PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route)[] array = (from r in Pick(pool, (IGrouping<int, (PvfWeiyangCatalog.Floor Floor, PvfWeiyangCatalog.Route Route)> g) => options.CompassFloorWeights[g.Key - source.Floor.Number])
			orderby r.Route.Item
			select r).ToArray();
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
		array2[9] = checked((byte)PvfWeiyangPopulation.Read(catalog.Scripts.GetProperty(catalog.Dungeons[tuple.Item2.Dungeon].Path).GetProperty("tokens")).CommonCount);
		return new Cn115WeiyangCompassCompoundDecision((uint)tuple.Item2.Item, array2, 1u, options.CompassGoldCost);
	}
}
