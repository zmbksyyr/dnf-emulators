using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class DazzlementStash
{
	public sealed record Roll(int Material, PvfDazzlementCatalog.Reward[] Items, int NextDungeon);

	public sealed record Floor(int Dungeon, uint Seed, int Material, int NextDungeon, Cn115ContentRewards.Draw[] Items)
	{
		public Cn115DazzlementGmRewards? GmRewards { get; init; }
	}

	public sealed record Checkpoint(SpecialDungeonOwner Owner, string Period, string RulesHash, Floor[] Floors, bool MaterialClaimed, int[] Selected);

	private readonly PvfDazzlementCatalog rules;

	private readonly List<Floor> floors = new List<Floor>();

	private readonly int[] selected = new int[4] { -1, -1, -1, -1 };

	public SpecialDungeonOwner Owner { get; }

	public string Period { get; }

	public int Cleared => floors.Count;

	public int OpenSlots => rules.OpenSlots(Cleared);

	public int NextDungeon
	{
		get
		{
			if (Cleared != 0)
			{
				List<Floor> list = floors;
				return list[list.Count - 1].NextDungeon;
			}
			return rules.BaseDungeon;
		}
	}

	public int Material => floors.Sum((Floor f) => f.Material);

	public bool MaterialClaimed { get; private set; }

	public int[] Selected => selected.ToArray();

	public Cn115ContentRewards.Draw[] Items => Copy(floors.SelectMany((Floor f) => f.Items).ToArray());

	public bool Pending
	{
		get
		{
			if (MaterialClaimed || Material <= 0)
			{
				if (selected.Skip(1).Take(rules.OpenSlots(Cleared)).Any((int i) => i < 0))
				{
					return Items.Length > selected.Count((int i) => i >= 0);
				}
				return false;
			}
			return true;
		}
	}

	public DazzlementStash(PvfDazzlementCatalog rules, SpecialDungeonOwner owner, string period)
	{
		this.rules = rules;
		Owner = owner;
		Period = period;
		if (owner.Account < 0 || owner.Character <= 0 || !DateOnly.TryParseExact(period, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result) || result.DayOfWeek != DayOfWeek.Thursday)
		{
			throw Bad("owner/week");
		}
	}

	public static string Day(DateTimeOffset now)
	{
		return now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6.0).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	public static string Week(DateTimeOffset now)
	{
		DateOnly dateOnly = DateOnly.ParseExact(Day(now), "yyyy-MM-dd", CultureInfo.InvariantCulture);
		return dateOnly.AddDays(-((int)(dateOnly.DayOfWeek - 4 + 7) % 7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	public static Roll Draw(PvfDazzlementCatalog rules, int dungeon, uint seed, Cn115DazzlementGmRewards? gm = null)
	{
		Random random = new Random((int)seed);
		PvfDazzlementCatalog.Pool pool = rules.Pools[rules.Variants[dungeon].Type];
		int material = Choose<int[]>(rules.MaterialCounts, (int[] r) => r[1])[0];
		if ((object)gm != null)
		{
			gm = gm.Copy(rules, dungeon);
			List<PvfDazzlementCatalog.Reward> list = (from _ in Enumerable.Range(0, pool.Count)
				select gm.Choose(rules, pool, random)).OfType<PvfDazzlementCatalog.Reward>().ToList();
			int dungeon2 = Choose<PvfDazzlementCatalog.Variant>(rules.Variants.Values.OrderBy((PvfDazzlementCatalog.Variant v) => v.Dungeon), (PvfDazzlementCatalog.Variant v) => v.Weight).Dungeon;
			Cn115GmMaterialRules materials = gm.Materials;
			if ((object)materials != null)
			{
				PvfContentRewardRecipe.Selection[] source = materials.Roll(seed, "dazzlement");
				material = checked((int)source.Where((PvfContentRewardRecipe.Selection r) => r.Item == rules.Material).Sum((PvfContentRewardRecipe.Selection r) => r.Count));
				list = list.Where((PvfDazzlementCatalog.Reward r) => rules.EquipmentRarities.ContainsKey(r.Item)).ToList();
				list.AddRange(from r in source
					where r.Item != rules.Material
					select new PvfDazzlementCatalog.Reward((int)r.Item, 1, (int)r.Count));
			}
			return new Roll(material, list.ToArray(), dungeon2);
		}
		PvfDazzlementCatalog.Reward[] items = (from _ in Enumerable.Range(0, pool.Count)
			select Choose<PvfDazzlementCatalog.Reward>(pool.Items, (PvfDazzlementCatalog.Reward r) => r.Weight)).ToArray();
		return new Roll(material, items, Choose<PvfDazzlementCatalog.Variant>(rules.Variants.Values.OrderBy((PvfDazzlementCatalog.Variant v) => v.Dungeon), (PvfDazzlementCatalog.Variant v) => v.Weight).Dungeon);
		T Choose<T>(IEnumerable<T> source2, Func<T, int> weight)
		{
			T[] array = source2.ToArray();
			int num = random.Next(array.Sum(weight));
			T[] array2 = array;
			foreach (T val in array2)
			{
				num -= weight(val);
				if (num < 0)
				{
					return val;
				}
			}
			throw Bad("weighted group");
		}
	}

	public bool Deposit(int before, int dungeon, uint seed, Cn115ContentRewards.Draw[] items, Cn115DazzlementGmRewards? gm = null)
	{
		if (before != Cleared || Cleared >= rules.MaxLayer || dungeon != NextDungeon || MaterialClaimed || selected.Any((int i) => i >= 0))
		{
			return false;
		}
		Roll roll = Draw(rules, dungeon, seed, gm);
		ValidateItems(roll.Items, items);
		floors.Add(new Floor(dungeon, seed, roll.Material, (before + 1 != rules.MaxLayer) ? roll.NextDungeon : 0, Copy(items))
		{
			GmRewards = gm?.Copy(rules, dungeon)
		});
		return true;
	}

	public Cn115ContentRewards.Draw[]? Claim(IReadOnlyList<DazzlementCn115.Choice> choices, DateTimeOffset now)
	{
		if (choices.Count != 4 || choices[0].Index != -1 || choices[0].Item != rules.Material || Cleared == 0 || (Cleared < rules.MaxLayer && string.CompareOrdinal(Period, Week(now)) >= 0))
		{
			return null;
		}
		Cn115ContentRewards.Draw[] items = Items;
		int[] array = selected.ToArray();
		List<Cn115ContentRewards.Draw> list = new List<Cn115ContentRewards.Draw>();
		if (!MaterialClaimed && Material > 0)
		{
			byte[] array2 = new byte[212];
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(2), (uint)rules.Material);
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), (uint)Material);
			list.Add(new Cn115ContentRewards.Draw("dazzlement-material", new MailAttachment((uint)rules.Material, (uint)Material, array2, Array.Empty<byte>(), Array.Empty<byte>())));
		}
		for (int i = 1; i < 4; i++)
		{
			DazzlementCn115.Choice choice = choices[i];
			int num = selected[i];
			if (choice.Index == -1 && (choice.Item == 0 || (num >= 0 && choice.Item == items[num].Item.Item)))
			{
				continue;
			}
			if (choice.Index < 0 || choice.Index >= items.Length || choice.Item != items[choice.Index].Item.Item)
			{
				return null;
			}
			if (num != choice.Index)
			{
				if (num >= 0 || i > rules.OpenSlots(Cleared) || array.Contains(choice.Index))
				{
					return null;
				}
				array[i] = choice.Index;
				list.Add(items[choice.Index]);
			}
		}
		array.CopyTo(selected, 0);
		MaterialClaimed = true;
		return Copy(list.ToArray());
	}

	public byte[] Info(DateTimeOffset now, byte reservedState = 0, uint reservedValue = 0u)
	{
		Cn115ContentRewards.Draw[] items = Items;
		DazzlementCn115.Slot[] slots = (from i in Enumerable.Range(0, 4)
			select (i != 0) ? new DazzlementCn115.Slot(selected[i] >= 0, i <= rules.OpenSlots(Cleared), (selected[i] >= 0) ? items[selected[i]].Item.Item : 0u, (selected[i] >= 0) ? items[selected[i]].Item.Quantity : 0u) : new DazzlementCn115.Slot(MaterialClaimed || Material == 0, Cleared > 0, (uint)rules.Material, (uint)Material)).ToArray();
		return DazzlementCn115.Info(checked((uint)Cleared), string.CompareOrdinal(Period, Week(now)) < 0, slots, items.Select((Cn115ContentRewards.Draw d, int i) => (!selected.Contains(i)) ? new DazzlementCn115.Item(d.Item.Item, d.Item.Quantity) : new DazzlementCn115.Item(0u, 0u)).ToArray(), reservedState, reservedValue);
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Owner, Period, rules.Fingerprint, JsonSerializer.Deserialize<Floor[]>(JsonSerializer.Serialize(floors)), MaterialClaimed, Selected);
	}

	public static DazzlementStash Restore(PvfDazzlementCatalog rules, Checkpoint saved)
	{
		DazzlementStash stash = new DazzlementStash(rules, saved.Owner, saved.Period);
		if (saved.RulesHash != rules.Fingerprint || saved.Floors.Length > rules.MaxLayer || saved.Selected.Length != 4 || saved.Selected[0] != -1)
		{
			throw Bad("checkpoint");
		}
		Floor[] array = saved.Floors;
		foreach (Floor floor in array)
		{
			Roll roll = Draw(rules, floor.Dungeon, floor.Seed, floor.GmRewards);
			if (floor.Material != roll.Material || floor.NextDungeon != ((stash.Cleared + 1 != rules.MaxLayer) ? roll.NextDungeon : 0) || !stash.Deposit(stash.Cleared, floor.Dungeon, floor.Seed, floor.Items, floor.GmRewards))
			{
				throw Bad("floor sequence");
			}
		}
		int[] array2 = saved.Selected.Where((int num) => num >= 0).ToArray();
		if (saved.Selected.Any((int num) => num < -1 || num >= stash.Items.Length) || array2.Distinct().Count() != array2.Length || saved.Selected.Skip(rules.OpenSlots(stash.Cleared) + 1).Any((int num) => num >= 0) || (stash.Cleared == 0 && saved.MaterialClaimed) || (array2.Length != 0 && !saved.MaterialClaimed))
		{
			throw Bad("claimed slots");
		}
		stash.MaterialClaimed = saved.MaterialClaimed;
		saved.Selected.CopyTo(stash.selected, 0);
		return stash;
	}

	private static void ValidateItems(PvfDazzlementCatalog.Reward[] rows, Cn115ContentRewards.Draw[] items)
	{
		Cn115ContentRewards.Validate(items);
		if (items.Length != rows.Length || !items.Zip(rows).All(((Cn115ContentRewards.Draw First, PvfDazzlementCatalog.Reward Second) p) => p.First.Item.Item == p.Second.Item && p.First.Item.Quantity == p.Second.Count))
		{
			throw Bad("frozen outcome");
		}
	}

	private static Cn115ContentRewards.Draw[] Copy(Cn115ContentRewards.Draw[] items)
	{
		return JsonSerializer.Deserialize<Cn115ContentRewards.Draw[]>(JsonSerializer.Serialize(items));
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid Dazzlement stash " + field);
	}
}
