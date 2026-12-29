using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfTayberrsCatalog
{
	public sealed record ItemRow(int Item, int Weight, int Count);

	public sealed record EntryMaterial(int Item, int Count, int Flag);

	public sealed record Variant(int Dungeon, int Mode, int Difficulty, int Level, int Fame, int PartyLimit, int Fatigue, int UnlockQuest, bool DeadNoReward, ItemRow[] Cards, ItemRow[] Independent, int EquipmentChance, ItemRow[] Equipment)
	{
		public EntryMaterial[] EntryMaterials { get; init; } = Array.Empty<EntryMaterial>();

		public int? CharacterCoinLimit { get; init; }

		public int? CharacterCoinLimitTime { get; init; }
	}

	public sealed record PaidProfile(int MinimumLevel, int MaximumLevel, int Chance, int Group);

	public const string ModesPath = "etc/dungeonetc/singlemodedungeoninfo.etc";

	public const string RewardPath = "etc/itemdropinfo_clearreward.etc";

	public FrozenDictionary<int, Variant> Variants { get; }

	public int World { get; }

	public int RewardType { get; }

	public int CanonicalDungeon => Variants.Values.Single((Variant v) => v.Mode == 0).Dungeon;

	public int Daily { get; }

	public int Weekly { get; }

	public int ResetDay { get; }

	public PvfSingleDungeonCatalog.Group Guide { get; }

	public ItemRow[] PaidItems { get; }

	public PaidProfile[] PaidProfiles { get; }

	public FrozenDictionary<int, int> PaidCosts { get; }

	public string Fingerprint { get; }

	public string[] SourcePaths { get; }

	public PvfTayberrsCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<int, string?> dungeonPath)
	{
		PvfTayberrsCatalog pvfTayberrsCatalog = this;
		SortedDictionary<string, IReadOnlyList<PvfToken>> inputs = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(Read("etc/dungeonetc/singlemodedungeoninfo.etc"), "set single mode").Single((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Integers(b, "check popup dungeon index").Any(IsTayberrs));
		int[] ids = PvfSpecialFields.Integers(tokens, "check popup dungeon index").Concat(PvfSpecialFields.Integers(tokens, "dungeon index")).ToArray();
		if (ids.Length != 3 || ids.Distinct().Count() != 3 || ids.Any((int d) => !IsTayberrs(d)))
		{
			throw Bad("mode directory");
		}
		World = PvfSpecialFields.Integer(tokens, "worldmap index");
		string path = PvfTokens.List(Read("list/worldmap.lst"))[World];
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Blocks(Read(path), "dungeon").Single((IReadOnlyList<PvfToken> b) => ids.All((int id) => b.Any((PvfToken t) => t.IsInteger && t.Bits == id)));
		Dictionary<int, int> quests = new Dictionary<int, int>();
		int num = 0;
		while (num < readOnlyList.Count)
		{
			if (!readOnlyList[num].IsInteger)
			{
				throw Bad("world-map dungeon");
			}
			int bits = readOnlyList[num++].Bits;
			string text = ((num < readOnlyList.Count && readOnlyList[num].Kind == 3) ? readOnlyList[num++].Label : null);
			if (num >= readOnlyList.Count || !readOnlyList[num].IsInteger)
			{
				throw Bad("world-map condition");
			}
			int bits2 = readOnlyList[num++].Bits;
			if (ids.Contains(bits) && (text != "is clear quest" || bits2 <= 0 || !quests.TryAdd(bits, bits2)))
			{
				throw Bad("unlock quest");
			}
		}
		IReadOnlyList<PvfToken> tokens2 = Read("etc/dungeonetc/dungeonincountinfo.etc");
		int[] array = PvfSpecialFields.Integers(tokens2, "dungeon incount info");
		bool flag = false;
		int num2 = 0;
		while (num2 < array.Length)
		{
			if (array.Length - num2 < 6)
			{
				throw Bad("quota header");
			}
			int num3 = array[num2++];
			int num4 = array[num2++];
			if (num4 <= 0 || num4 > array.Length - num2 - 3)
			{
				throw Bad("quota extent");
			}
			int[] source = array.AsSpan(num2, num4).ToArray();
			num2 += num4;
			int num5 = array[num2++];
			int num6 = array[num2++];
			int num7 = array[num2++];
			if (source.Any(((IEnumerable<int>)ids).Contains<int>))
			{
				if (flag || num3 != 0 || num6 != 0 || !source.Order().SequenceEqual(ids.Order()) || num5 <= 0 || num7 <= 0 || PvfSpecialFields.Integers(tokens2, "sub incount on clear dungeon").Any(((IEnumerable<int>)ids).Contains<int>))
				{
					throw Bad("shared entry quota");
				}
				Daily = num5;
				Weekly = num7;
				flag = true;
			}
		}
		if (!flag)
		{
			throw Bad("missing shared quota");
		}
		IEnumerable<int[]> source2 = PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(tokens2, "dungeon incount reset info").Single(), "reset info").Select(delegate(IReadOnlyList<PvfToken> b)
		{
			if (b.Count != 2 || !b.All((PvfToken t) => t.IsInteger))
			{
				throw Bad("quota reset");
			}
			return b.Select((PvfToken t) => t.Bits).ToArray();
		});
		ResetDay = source2.Single((int[] r) => r[0] == 1)[1];
		Guide = new PvfSingleDungeonCatalog(tokens2).Find(ids[2]) ?? throw Bad("guide binding");
		int resetDay = ResetDay;
		if (((resetDay < 0 || resetDay > 6) ? true : false) || ids.Take(2).Any(((IEnumerable<int>)Guide.Dungeons).Contains<int>))
		{
			throw Bad("guide/reset identity");
		}
		IReadOnlyList<PvfToken> tokens3 = Read("etc/itemdropinfo_clearreward.etc");
		IReadOnlyList<PvfToken>[] cards = (from b in PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(tokens3, "dungeon_index specific reward rate").Single(), "dungeon type")
			where b.Count > 1 && b[1].IsInteger && ids.Contains(b[1].Bits)
			select b).ToArray();
		RewardType = cards.Select((IReadOnlyList<PvfToken> b) => b[0].Bits).Distinct().Single();
		IReadOnlyList<PvfToken> special = PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(tokens3, "special dungeon clear reward").Single(), "dungeon type").Single((IReadOnlyList<PvfToken> b) => b[0].IsInteger && b[0].Bits == pvfTayberrsCatalog.RewardType);
		Dictionary<int, int> fame = PvfSpecialFields.Blocks(Read("etc/dungeonetc/antievilinfo.etc"), "specific info").Where(delegate(IReadOnlyList<PvfToken> b)
		{
			int? num8 = PvfSpecialFields.OptionalInteger(b, "dungeon index");
			if (num8.HasValue)
			{
				int valueOrDefault = num8.GetValueOrDefault();
				return ids.Contains(valueOrDefault);
			}
			return false;
		}).ToDictionary((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Integer(b, "dungeon index"), delegate(IReadOnlyList<PvfToken> b)
		{
			IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(b, "difficult");
			if (readOnlyList2.Count != 2 || !(readOnlyList2[0].Text == "all") || !readOnlyList2[1].IsInteger || readOnlyList2[1].Bits < 0)
			{
				throw Bad("fame rule");
			}
			return readOnlyList2[1].Bits;
		});
		Variants = ids.Select(delegate(int id, int index)
		{
			IReadOnlyList<PvfToken> readOnlyList2 = Read(dungeonPath(id));
			IReadOnlyList<PvfToken> tokens4 = PvfSpecialFields.Blocks(special, "dungeon index").Single((IReadOnlyList<PvfToken> b) => b[0].Bits == id);
			PvfToken[] array4 = cards.Single((IReadOnlyList<PvfToken> b) => b[1].Bits == id).Skip(1).ToArray();
			if (array4.Length % 5 != 0 || array4.Any((PvfToken t) => !t.IsInteger))
			{
				throw Bad("card carrier extent");
			}
			ItemRow[] cards2 = array4.Chunk(5).Select(delegate(PvfToken[] r)
			{
				if (r[0].Bits != id || r[1].Bits != 0)
				{
					throw Bad("card carrier kind");
				}
				return new ItemRow(r[2].Bits, r[3].Bits, r[4].Bits);
			}).ToArray();
			int[] equipment = PvfSpecialFields.Integers(tokens4, "special clear reward item list");
			bool flag2 = equipment.Length < 4 || equipment.Length % 2 != 0;
			int num8;
			bool flag3;
			if (!flag2)
			{
				num8 = equipment[0];
				flag3 = ((num8 < 0 || num8 > 1000000) ? true : false);
				flag2 = flag3;
			}
			if (flag2 || equipment[1] <= 0)
			{
				throw Bad("equipment trigger");
			}
			int[] array5 = PvfSpecialFields.Integers(readOnlyList2, "required item");
			if (array5.Length % 3 != 0 || array5.Chunk(3).Any((int[] r) => r[0] <= 0 || r[1] <= 0 || r[2] != 1))
			{
				throw Bad("entry materials");
			}
			Variant variant = new Variant(id, index, PvfSpecialFields.Integer(readOnlyList2, "designate dungeon difficulty"), PvfSpecialFields.Integer(readOnlyList2, "minimum required level"), fame[id], PvfSpecialFields.OptionalInteger(readOnlyList2, "limit party count") ?? 4, PvfSpecialFields.Integer(readOnlyList2, "use fatigue only start dungeon"), quests[id], readOnlyList2.Any((PvfToken t) => t.Kind == 3 && t.Label == "charac die no reward"), cards2, Rows(tokens4, "clear reward").Concat(Rows(tokens4, "special clear reward")).ToArray(), equipment[0], (from r in equipment[2..].Chunk(2)
				select new ItemRow(r[0], r[1], equipment[1])).ToArray())
			{
				EntryMaterials = (from r in array5.Chunk(3)
					select new EntryMaterial(r[0], r[1], r[2])).ToArray(),
				CharacterCoinLimit = PvfSpecialFields.OptionalInteger(readOnlyList2, "character coin limit"),
				CharacterCoinLimitTime = PvfSpecialFields.OptionalInteger(readOnlyList2, "char coin limit time")
			};
			num8 = variant.Difficulty;
			flag2 = ((num8 < 0 || num8 > 4) ? true : false);
			flag3 = flag2;
			if (!flag3)
			{
				int level = variant.Level;
				bool flag4 = ((level < 1 || level > 255) ? true : false);
				flag3 = flag4;
			}
			bool flag5 = flag3;
			if (!flag5)
			{
				int level = variant.PartyLimit;
				bool flag4 = ((level < 1 || level > 4) ? true : false);
				flag5 = flag4;
			}
			if (flag5 || variant.Fatigue <= 0 || variant.Cards.Length == 0 || variant.Equipment.Length == 0 || variant.Cards.Concat(variant.Equipment).Any((ItemRow r) => !Valid(r) || r.Weight == 0) || variant.Independent.Any((ItemRow r) => !Valid(r) || r.Weight > 1000000))
			{
				throw Bad("variant rules");
			}
			return variant;
		}).ToFrozenDictionary((Variant v) => v.Dungeon);
		IReadOnlyList<PvfToken> paid = PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(tokens3, "specific goldcard group").Single(), "reward group").Single((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Integers(b, "reward dungeon type list").Contains(pvfTayberrsCatalog.RewardType));
		if (!paid[0].IsInteger || paid[0].Bits <= 0)
		{
			throw Bad("paid group identity");
		}
		PaidItems = Rows(paid, "reward item list");
		if (PaidItems.Length == 0 || PaidItems.Any((ItemRow r) => !Valid(r) || r.Weight == 0))
		{
			throw Bad("paid choices");
		}
		IReadOnlyList<PvfToken> prob = PvfSpecialFields.Field(tokens3, "drop prob");
		int count = Enumerable.Range(0, prob.Count).Single((int i) => prob[i].Text == "tayberrs goldcard") + 1;
		int[] array2 = (from t in prob.Skip(count).TakeWhile((PvfToken t) => t.IsInteger)
			select t.Bits).ToArray();
		if (array2.Length == 0 || array2.Length % 4 != 0)
		{
			throw Bad("paid profile extent");
		}
		PaidProfiles = (from r in array2.Chunk(4)
			select new PaidProfile(r[0], r[1], r[2], r[3])).ToArray();
		if (PaidProfiles.Any(delegate(PaidProfile p)
		{
			bool flag2 = p.MinimumLevel <= 0 || p.MaximumLevel < p.MinimumLevel;
			if (!flag2)
			{
				int chance = p.Chance;
				bool flag3 = ((chance < 0 || chance > 10000) ? true : false);
				flag2 = flag3;
			}
			return flag2 || (p.Chance > 0 && p.Group != paid[0].Bits);
		}) || PaidProfiles.Zip(PaidProfiles.Skip(1)).Any(((PaidProfile First, PaidProfile Second) p) => p.First.MaximumLevel >= p.Second.MinimumLevel))
		{
			throw Bad("paid profiles");
		}
		int[] array3 = PvfSpecialFields.Integers(tokens3, "gold card cost table");
		if (array3.Length == 0 || array3.Length % 2 != 0 || array3.Any((int n) => n < 0))
		{
			throw Bad("paid costs");
		}
		PaidCosts = array3.Chunk(2).ToFrozenDictionary((int[] r) => r[0], (int[] r) => r[1]);
		SourcePaths = inputs.Keys.ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Enumerable.Select(inputs, (KeyValuePair<string, IReadOnlyList<PvfToken>> p) => new
		{
			Key = p.Key,
			tokens = p.Value.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text })
		})))).ToLowerInvariant();
		bool IsTayberrs(int id)
		{
			string text2 = dungeonPath(id);
			if (text2 != null)
			{
				IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(read(text2), "warriors dungeon");
				if (readOnlyList2 != null && readOnlyList2.Count == 1)
				{
					return readOnlyList2[0].Text == "Tayberrs";
				}
			}
			return false;
		}
		IReadOnlyList<PvfToken> Read(string text2)
		{
			if (!inputs.TryGetValue(text2, out IReadOnlyList<PvfToken> value))
			{
				return inputs[text2] = read(text2);
			}
			return value;
		}
	}

	public ItemRow ChooseCard(int dungeon, Random random)
	{
		return Choose(Variants[dungeon].Cards, random);
	}

	public ItemRow[] RollIndependent(int dungeon, Random random, DungeonDropProfile? profile = null, Func<uint, int>? rarity = null)
	{
		Variant variant = Variants[dungeon];
		if ((object)profile == null || !profile.Custom)
		{
			List<ItemRow> list = variant.Independent.Where((ItemRow r) => random.Next(1000000) < r.Weight).ToList();
			if (random.Next(1000000) < variant.EquipmentChance)
			{
				list.Add(Choose(variant.Equipment, random));
			}
			return list.ToArray();
		}
		List<ItemRow> list2 = variant.Independent.Where(delegate(ItemRow r)
		{
			decimal? material = profile.Cards.Material;
			if (!material.HasValue)
			{
				return random.Next(1000000) < r.Weight;
			}
			decimal valueOrDefault2 = material.GetValueOrDefault();
			return Cn115GmDropRules.Wins(valueOrDefault2, random);
		}).ToList();
		decimal? equipment = profile.Cards.Equipment;
		bool num;
		if (equipment.HasValue)
		{
			decimal valueOrDefault = equipment.GetValueOrDefault();
			num = Cn115GmDropRules.Wins(valueOrDefault, random);
		}
		else
		{
			num = random.Next(1000000) < variant.EquipmentChance;
		}
		if (num)
		{
			uint item = Cn115GmDropRules.Choose(variant.Equipment.Select((ItemRow r) => new long[2] { r.Item, r.Weight }).ToArray(), rarity ?? ((Func<uint, int>)((uint _) => 4)), profile.Cards.Quality, profile.CardEquipmentItems, random);
			if (item != 0)
			{
				list2.Add(Choose(variant.Equipment.Where((ItemRow r) => r.Item == item).ToArray(), random));
			}
		}
		return list2.ToArray();
	}

	public int PaidCost(int level)
	{
		if (!PaidCosts.TryGetValue(level, out var value))
		{
			throw Bad("missing paid level");
		}
		return value;
	}

	public ItemRow? RollPaid(int level, Random random, decimal? chance = null)
	{
		PaidProfile paidProfile = PaidProfiles.SingleOrDefault((PaidProfile p) => level >= p.MinimumLevel && level <= p.MaximumLevel) ?? throw Bad("missing paid profile");
		bool num;
		if (chance.HasValue)
		{
			decimal valueOrDefault = chance.GetValueOrDefault();
			num = Cn115GmDropRules.Wins(valueOrDefault, random);
		}
		else
		{
			num = random.Next(10000) < paidProfile.Chance;
		}
		if (!num)
		{
			return null;
		}
		return Choose(PaidItems, random);
	}

	private static ItemRow Choose(ItemRow[] rows, Random random)
	{
		long roll = random.NextInt64(((IEnumerable<ItemRow>)rows).Sum((Func<ItemRow, long>)((ItemRow r) => r.Weight)));
		return rows.First((ItemRow r) => (roll -= r.Weight) < 0);
	}

	private static ItemRow[] Rows(IReadOnlyList<PvfToken> tokens, string field)
	{
		int[] array = PvfSpecialFields.Integers(tokens, field);
		if (array.Length % 3 != 0)
		{
			throw Bad(field);
		}
		return (from r in array.Chunk(3)
			select new ItemRow(r[0], r[1], r[2])).ToArray();
	}

	private static bool Valid(ItemRow row)
	{
		if (row.Item > 0 && row.Count > 0)
		{
			return row.Weight >= 0;
		}
		return false;
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid current Tayberrs " + detail);
	}
}
