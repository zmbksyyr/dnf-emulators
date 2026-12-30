using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSpecialGroundDrops
{
	public sealed record Slot(string Type, string Monster, int Group, int[] Rates, int WeaponRate, int SpecialKey);

	public sealed record Special(uint Monster, int Group, int Rate, int Count);

	public sealed record Candidate(uint Item, int Weight, bool Weapon);

	public sealed record Group(bool Equipment, Candidate[] Candidates);

	public sealed record Drop(uint Item, uint Count, bool Equipment);

	public const string Path = "etc/dungeondropinfo.cos";

	private readonly Func<uint, bool> named;

	public uint Dungeon { get; }

	public string Channel { get; }

	public int Basis { get; }

	public IReadOnlyList<Slot> Slots { get; }

	public IReadOnlyDictionary<int, Special[]> Specials { get; }

	public IReadOnlyDictionary<uint, int> MonsterGroups { get; }

	public IReadOnlyDictionary<int, Group> Groups { get; }

	public PvfSpecialGroundDrops(uint dungeon, Func<string, IReadOnlyList<PvfToken>> read, Func<uint, bool> isWeapon, Func<uint, bool> isNamed, string channel = "dgn_normal")
	{
		PvfSpecialGroundDrops pvfSpecialGroundDrops = this;
		if ((!(channel == "dgn_normal") && !(channel == "dgn_hell")) || 1 == 0)
		{
			throw Bad("drop channel");
		}
		Dungeon = dungeon;
		named = isNamed;
		Channel = channel;
		IReadOnlyList<PvfToken> tokens = read("etc/dungeondropinfo.cos");
		Basis = PvfSpecialFields.Integer(tokens, "basic rate");
		if (Basis <= 0)
		{
			throw Bad("probability basis");
		}
		IReadOnlyList<PvfToken> tokens2 = PvfSpecialFields.Blocks(tokens, "dungeon").Single((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Integers(b, "index").Contains(checked((int)dungeon)));
		List<Slot> list = new List<Slot>();
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(tokens2, "monster drop rate info").Single(), "drop rate"))
		{
			foreach (IReadOnlyList<PvfToken> item2 in PvfSpecialFields.Blocks(item, "rate info"))
			{
				if (PvfSpecialFields.Text(item2, "dungeon type") != channel)
				{
					continue;
				}
				string type = PvfSpecialFields.Text(item, "type");
				int num = PvfSpecialFields.Integer(item2, "drop group");
				int num2 = PvfSpecialFields.Integer(item2, "drop weapon rate");
				int valueOrDefault = PvfSpecialFields.OptionalInteger(item, "stackable special drop info unique key").GetValueOrDefault();
				IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(item2, "rate list");
				if (readOnlyList.Count == 0 || readOnlyList.Count % 6 != 0 || num < 0 || valueOrDefault < 0 || num2 < 0 || num2 > Basis)
				{
					throw Bad("drop slot");
				}
				foreach (PvfToken[] item3 in readOnlyList.Chunk(6))
				{
					bool flag;
					switch (item3[0].Text)
					{
					case "normal":
					case "named":
					case "boss":
						flag = true;
						break;
					default:
						flag = false;
						break;
					}
					if (!flag || item3.Skip(1).Any((PvfToken t) => !t.IsInteger || t.Bits < 0 || t.Bits > pvfSpecialGroundDrops.Basis))
					{
						throw Bad("monster rates");
					}
					list.Add(new Slot(type, item3[0].Text, num, (from t in item3.Skip(1)
						select t.Bits).ToArray(), num2, valueOrDefault));
				}
			}
		}
		Slots = list.ToArray();
		int[] array = PvfSpecialFields.Integers(tokens2, "special drop info");
		if (array.Length % 2 != 0 || array.Any((int n) => n <= 0))
		{
			throw Bad("special monster groups");
		}
		Dictionary<uint, int> dictionary2 = new Dictionary<uint, int>();
		foreach (int[] item3 in array.Chunk(2))
		{
			uint key = checked((uint)item3[0]);
			int value = item3[1];
			if (dictionary2.TryGetValue(key, out int value2))
			{
				if (value2 != value)
				{
					throw Bad("conflicting special monster groups for monster " + key);
				}
				continue;
			}
			dictionary2.Add(key, value);
		}
		MonsterGroups = dictionary2;
		Specials = PvfSpecialFields.Blocks(tokens2, "stackable special drop info").ToDictionary((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Integer(b, "id"), delegate(IReadOnlyList<PvfToken> b)
		{
			int[] array2 = PvfSpecialFields.Integers(b, "values");
			if (array2.Length == 0 || array2.Length % 4 != 0)
			{
				throw Bad("special monster columns");
			}
			Special[] array3 = (from r in array2.Chunk(4)
				select new Special(checked((uint)r[0]), r[1], r[2], r[3])).ToArray();
			if (array3.Any(delegate(Special r)
			{
				bool flag2 = r.Monster == 0 || r.Group <= 0 || r.Rate < 0 || r.Rate > pvfSpecialGroundDrops.Basis;
				if (!flag2)
				{
					int count = r.Count;
					bool flag3 = ((count < 1 || count > 1024) ? true : false);
					flag2 = flag3;
				}
				return flag2;
			}) || array3.Select((Special r) => r.Monster).Distinct().Count() != array3.Length)
			{
				throw Bad("special monster values");
			}
			return array3;
		});
		if (Slots.Count == 0 || Slots.Any((Slot s) => s.SpecialKey != 0 && !pvfSpecialGroundDrops.Specials.ContainsKey(s.SpecialKey)))
		{
			throw Bad("special links");
		}
		HashSet<int> hashSet = (from s in Slots
			where s.SpecialKey == 0 && s.Type != "special" && s.Rates.Any((int r) => r > 0)
			select s.Group).Concat(from s in Specials.Values.SelectMany((Special[] s) => s)
			select s.Group).Concat(MonsterGroups.Values).Distinct()
			.ToHashSet();
		ILookup<int, IReadOnlyList<PvfToken>> lookup = PvfSpecialFields.Blocks(read("etc/dungeondroptablebygroup.etc"), "table").ToLookup((IReadOnlyList<PvfToken> t) => PvfSpecialFields.Integer(t, "group"));
		Dictionary<int, Group> dictionary = new Dictionary<int, Group>();
		foreach (int item4 in hashSet)
		{
			PvfSection[] source = lookup[item4].SelectMany((IReadOnlyList<PvfToken> t) => PvfTokens.Sections(t, quotedLabels: false)).ToArray();
			bool equipment = source.Any((PvfSection s) => s.Name == "smart drop item");
			List<Candidate> list2 = new List<Candidate>();
			foreach (PvfSection item5 in source.Where((PvfSection s) => s.Name == (equipment ? "smart drop item" : "drop item")))
			{
				if (item5.Values.Count % 2 != 0 || item5.Values.Any((PvfToken t) => !t.IsInteger))
				{
					throw Bad("weighted pool " + item4);
				}
				foreach (int[] item6 in item5.Integers.Chunk(2))
				{
					if (item6[0] < -1 || item6[1] < 0)
					{
						throw Bad("candidate " + item4);
					}
					if (item6[1] > 0)
					{
						list2.Add(new Candidate((item6[0] > 0) ? checked((uint)item6[0]) : 0u, item6[1], equipment && item6[0] > 0 && isWeapon((uint)item6[0])));
					}
				}
			}
			if (list2.Count == 0)
			{
				throw Bad("missing pool " + item4);
			}
			dictionary.Add(item4, new Group(equipment, list2.ToArray()));
		}
		Groups = dictionary;
	}

	public Drop[] Roll(uint monster, byte rank, byte difficulty, Random random, DungeonDropProfile? profile = null, Func<uint, int>? rarity = null, Func<uint, bool>? equipmentCarrier = null)
	{
		if (difficulty > 4 || rank > 3)
		{
			throw Bad("monster context");
		}
		string kind = ((rank == 3) ? "boss" : ((rank == 2 || named(monster)) ? "named" : "normal"));
		List<Drop> list = new List<Drop>();
		foreach (Slot item in Slots.Where((Slot s) => s.Monster == kind))
		{
			int value = item.Group;
			int num = item.Rates[difficulty];
			int num2 = 1;
			if (item.Type == "special" && !MonsterGroups.TryGetValue(monster, out value))
			{
				continue;
			}
			if (item.SpecialKey != 0)
			{
				Special special = Specials[item.SpecialKey].SingleOrDefault((Special s) => s.Monster == monster);
				if ((object)special == null)
				{
					continue;
				}
				int num3 = special.Group;
				int rate = special.Rate;
				num2 = special.Count;
				num = rate;
				value = num3;
			}
			if (!Groups.TryGetValue(value, out Group value2))
			{
				continue;
			}
			bool flag = value2.Equipment || value2.Candidates.Any((Candidate c) => c.Item != 0 && (equipmentCarrier?.Invoke(c.Item) ?? false));
			decimal? num4 = (((object)profile == null || !profile.Custom) ? ((decimal?)null) : (flag ? profile.Ground.Equipment : profile.Ground.Material));
			bool num5;
			if (num4.HasValue)
			{
				decimal valueOrDefault = num4.GetValueOrDefault();
				num5 = !Cn115GmDropRules.Wins(valueOrDefault, random);
			}
			else
			{
				if (num == 0)
				{
					continue;
				}
				num5 = random.Next(Basis) >= num;
			}
			if (num5)
			{
				continue;
			}
			Candidate[] source = value2.Candidates;
			if (value2.Equipment && item.Type != "special")
			{
				bool weapon = random.Next(Basis) < item.WeaponRate;
				source = source.Where((Candidate c) => c.Weapon == weapon).ToArray();
			}
			long num6 = ((IEnumerable<Candidate>)source).Sum((Func<Candidate, long>)((Candidate c) => c.Weight));
			if (num6 == 0L)
			{
				continue;
			}
			if (value2.Equipment && (object)profile != null && profile.Custom && rarity != null)
			{
				uint num7 = Cn115GmDropRules.Choose(source.Select((Candidate c) => new long[2] { c.Item, c.Weight }).ToArray(), rarity, profile.Ground.Quality, profile.GroundEquipmentItems, random);
				if (num7 != 0)
				{
					list.Add(new Drop(num7, checked((uint)num2), Equipment: true));
				}
			}
			else
			{
				long ticket = random.NextInt64(num6);
				Candidate candidate = source.First((Candidate c) => (ticket -= c.Weight) < 0);
				if (candidate.Item != 0)
				{
					list.Add(new Drop(candidate.Item, checked((uint)num2), value2.Equipment));
				}
			}
		}
		return list.ToArray();
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid special ground drops: " + detail);
	}
}
