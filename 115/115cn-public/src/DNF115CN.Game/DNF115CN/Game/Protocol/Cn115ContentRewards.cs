using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115ContentRewards(Cn115Inventory inventory, Cn115ShopInventory delivery, Func<uint, PvfContentRewardRecipe> recipe, PvfRewardOptionCatalog rewardOptions, PvfEquipmentOptions equipmentOptions, PvfOptionSystemsCatalog growth, uint equipmentQuality)
{
	public sealed record Request(uint Recipe, uint Count, string Kind);

	public sealed record Draw(string Kind, MailAttachment Item);

	public sealed record Prepared(uint Gold, Cn115StackGrantPlanner.Plan Inventory);

	public sealed record Delivery(Prepared Direct, MailAttachment[] Mail);

	private readonly ConcurrentDictionary<uint, bool> recipeEquipment = new ConcurrentDictionary<uint, bool>();

	public Cn115GmDropRules? GmDrops { get; set; }

	public PvfContentRewardPools? CarrierPools { get; set; }

	public Func<PvfContentRewardRecipe.Selection, Random, PvfContentRewardRecipe.Selection[]>? ExpandCarrier { get; set; }

	public Func<uint, byte> DungeonDifficulty { get; set; } = (uint _) => 0;

	public bool IsEquipment(uint item)
	{
		return (object)inventory.Rule(item) != null;
	}

	public int Rarity(uint item)
	{
		PvfContentRecord pvfContentRecord = inventory.Equipment(item);
		if ((object)pvfContentRecord == null)
		{
			return -1;
		}
		return checked((int)PvfNpcShopCatalog.Scalar(pvfContentRecord, "[rarity]"));
	}

	public Draw[] Resolve(IReadOnlyList<Request> requests, Random random, CharacterRecord? character = null)
	{
		if (requests.Count > 1024 || requests.Any((Request r) => string.IsNullOrWhiteSpace(r.Kind) || r.Kind.Length > 80))
		{
			throw new InvalidDataException("Invalid content reward requests");
		}
		List<Draw> list = new List<Draw>();
		foreach (Request request in requests)
		{
			list.AddRange(ResolveSelections(recipe(request.Recipe).Roll(request.Count, random), request.Kind, random, character));
			if (list.Count > 1024)
			{
				throw new InvalidDataException("Excessive content reward instances");
			}
		}
		return list.ToArray();
	}

	public Draw[] ResolveQuestRewards(IReadOnlyList<Request> requests, IReadOnlyList<InventoryItemRecord> stored, Random random, IReadOnlyDictionary<uint, uint>? itemLimits = null)
	{
		List<Draw> list = new List<Draw>();
		foreach (Request request in requests)
		{
			PvfContentRewardRecipe.Selection[] array = recipe(request.Recipe).Roll(request.Count, random);
			int num = 0;
			while (num < array.Length)
			{
				PvfContentRewardRecipe.Selection selected = array[num];
				PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(delivery.Stackable(selected.Item) ?? throw new InvalidDataException("Missing quest reward item"));
				if (request.Kind != "quest" || (object)selected.Equipment != null || rule.Type != "[quest]")
				{
					throw new InvalidDataException("Unsupported legion quest reward item");
				}
				uint valueOrDefault = rule.StackLimit ?? delivery.DefaultStackLimit;
				if (itemLimits != null)
				{
					valueOrDefault = Math.Min(valueOrDefault, itemLimits.GetValueOrDefault(selected.Item));
				}
				ulong num2 = stored.Where((InventoryItemRecord i) => i.Item == selected.Item).Aggregate(0uL, (ulong total, InventoryItemRecord i) => checked(total + BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6))));
				num2 += (ulong)list.Where((Draw i) => i.Item.Item == selected.Item).Sum((Draw i) => i.Item.Quantity);
				uint num3 = (uint)((num2 < valueOrDefault) ? Math.Min(selected.Count, valueOrDefault - num2) : 0u);
				if (num3 != 0)
				{
					byte[] array2 = new byte[212];
					BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(2), selected.Item);
					BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), num3);
					list.Add(new Draw("quest", new MailAttachment(selected.Item, num3, array2, Array.Empty<byte>(), Array.Empty<byte>())));
				}
				num++;
			}
		}
		return list.ToArray();
	}

	public Draw[] ResolveSelections(IReadOnlyList<PvfContentRewardRecipe.Selection> selections, string kind, Random random, CharacterRecord? character = null)
	{
		if (selections.Count > 65536 || string.IsNullOrWhiteSpace(kind) || kind.Length > 80 || selections.Any((PvfContentRewardRecipe.Selection s) => s.Item == 0 || s.Count == 0))
		{
			throw new InvalidDataException("Invalid content reward selections");
		}
		List<Draw> list = new List<Draw>();
		foreach (PvfContentRewardRecipe.Selection selection in selections)
		{
			PvfContentRewardRecipe.Selection[] array = CarrierPools?.Expand(selection, random, character) ?? ExpandCarrier?.Invoke(selection, random) ?? new PvfContentRewardRecipe.Selection[1] { selection };
			foreach (PvfContentRewardRecipe.Selection selected in array)
			{
				string text = delivery.Reject(selected.Item);
				if (text != null)
				{
					throw new InvalidDataException(text);
				}
				PvfEquipmentRules.Rule rule = inventory.Rule(selected.Item);
				if ((object)selected.Equipment != null && (object)rule == null)
				{
					throw new InvalidDataException("Equipment reward resolved an unsupported carrier");
				}
				if ((object)rule == null)
				{
					PvfContentRecord pvfContentRecord = delivery.Stackable(selected.Item);
					if ((object)pvfContentRecord != null && PvfStackableInventoryRules.Read(pvfContentRecord).Type == "[virtual]")
					{
						throw new InvalidDataException("Virtual reward needs its catalogued drop group");
					}
				}
				uint num2 = (((object)rule == null) ? 1u : selected.Count);
				if (num2 > 1024 || list.Count + num2 > 1024)
				{
					throw new InvalidDataException("Excessive content reward instances");
				}
				for (uint num3 = 0u; num3 < num2; num3++)
				{
					byte[] array2 = new byte[212];
					BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(2), selected.Item);
					if ((object)rule != null)
					{
						array2 = ((inventory.Shape(selected.Item) == TownEquipmentCn115.Shape.Avatar) ? inventory.NewAvatarState(selected.Item) : inventory.NewItemState(selected.Item, equipmentQuality, (byte[] basis) =>
						{
							PvfContentRewardRecipe.EquipmentContext equipment = selected.Equipment;
							return ((object)equipment == null) ? equipmentOptions.FillMissing(selected.Item, basis, random) : rewardOptions.Create(selected.Item, basis, rule.MinimumLevel, equipment, equipmentOptions, growth, random);
						}));
					}
					else
					{
						BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), selected.Count);
					}
					list.Add(new Draw(kind, new MailAttachment(selected.Item, ((object)rule != null) ? 1u : selected.Count, array2, Array.Empty<byte>(), Array.Empty<byte>())));
				}
			}
		}
		return list.ToArray();
	}

	public int AvatarLastSlot(long account, long character) => inventory.AvatarLastSlot(account, character);

    public Prepared? Allocate(IReadOnlyList<InventoryItemRecord> stored, IReadOnlyList<Draw> frozen, int? avatarLastSlot = null)
	{
		Validate(frozen);
		ulong num = 0uL;
		List<MailAttachment> list = new List<MailAttachment>();
		foreach (Draw item in frozen)
		{
			if (item.Item.Item == 1)
			{
				num = checked(num + item.Item.Quantity);
			}
			else
			{
				list.Add(item.Item);
			}
		}
		if (num > uint.MaxValue)
		{
			throw new InvalidDataException("Content gold reward overflow");
		}
		Cn115ShopInventory cn115ShopInventory = delivery;
		(uint Item, uint Quantity)[] rewards = list.Select((MailAttachment i) => (Item: i.Item, Quantity: i.Quantity)).ToArray();
		bool allowQuestItems = frozen.Any((Draw d) => d.Kind == "quest");
		Cn115StackGrantPlanner.Plan plan = cn115ShopInventory.Plan(stored, rewards, null, list, null, allowQuestItems, avatarLastSlot: avatarLastSlot);
		if ((object)plan != null)
		{
			return new Prepared((uint)num, plan);
		}
		return null;
	}

	public static void Validate(IReadOnlyList<Draw> draws)
	{
		if (draws.Count > 1024 || draws.Any((Draw d) =>
		{
			bool flag = string.IsNullOrWhiteSpace(d.Kind) || d.Kind.Length > 80;
			if (!flag)
			{
				uint item = d.Item.Item;
				bool flag2 = ((item == 0 || item == uint.MaxValue) ? true : false);
				flag = flag2;
			}
			return flag || d.Item.Quantity == 0 || d.Item.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(d.Item.State.AsSpan(2)) != d.Item.Item;
		}))
		{
			throw new InvalidDataException("Invalid frozen content reward instances");
		}
	}

	public Delivery? AllocateWithMail(IReadOnlyList<InventoryItemRecord> stored, IReadOnlyList<Draw> frozen, int? avatarLastSlot = null)
	{
		Validate(frozen);
		List<Draw> list = new List<Draw>();
		List<MailAttachment> list2 = new List<MailAttachment>();
		Prepared prepared = Allocate(stored, Array.Empty<Draw>(), avatarLastSlot: avatarLastSlot);
		foreach (Draw item in frozen)
		{
			List<Draw> list3 = list;
			int num = 0;
			Draw[] array = new Draw[1 + list3.Count];
			Span<Draw> span = CollectionsMarshal.AsSpan(list3);
			span.CopyTo(new Span<Draw>(array).Slice(num, span.Length));
			num += span.Length;
			array[num] = item;
			Prepared prepared2 = Allocate(stored, new _003C_003Ez__ReadOnlyArray<Draw>(array), avatarLastSlot: avatarLastSlot);
			if ((object)prepared2 != null)
			{
				list.Add(item);
				prepared = prepared2;
				continue;
			}
			if (item.Kind == "quest" || item.Item.Item == 1 || SqliteAccountMaterialStore.Contains(item.Item.Item))
			{
				return null;
			}
			list2.Add(item.Item);
		}
		if ((object)prepared != null && list2.Count <= 100)
		{
			return new Delivery(prepared, list2.ToArray());
		}
		return null;
	}

	public static LegionRewardCn115.Item Compact(Draw draw, ushort highlight = 0)
	{
		return LegionRewardCn115.FromInstance(draw.Item.Item, draw.Item.Quantity, draw.Item.State, highlight);
	}

	public bool RecipeHasEquipment(uint id)
	{
		return recipeEquipment.GetOrAdd(id, (uint item) => recipe(item).Groups.Any((PvfContentRewardRecipe.Group group) => group.Candidates.Any((PvfContentRewardRecipe.Candidate row) => row.Item > 0 && (IsEquipment((uint)row.Item) || (CarrierPools?.Candidates(new PvfContentRewardRecipe.Selection((uint)row.Item, row.Count, group.Equipment)).Any((PvfContentRewardRecipe.Selection s) => IsEquipment(s.Item)) ?? false)))));
	}

	public DungeonDropProfile? AfterGroundSlot(DungeonDropProfile? profile, uint carrier)
	{
		if ((object)profile == null || !profile.Custom)
		{
			return profile;
		}
		bool flag = RecipeHasEquipment(carrier);
		return profile with
		{
			Ground = profile.Ground with
			{
				Equipment = ((flag && profile.Ground.Equipment.HasValue) ? new decimal?(100) : profile.Ground.Equipment),
				Material = ((!flag && profile.Ground.Material.HasValue) ? new decimal?(100) : profile.Ground.Material)
			}
		};
	}

	public Draw[] Resolve(IReadOnlyList<Request> requests, Random random, uint dungeon, byte difficulty, bool cards = true, CharacterRecord? character = null)
	{
		return ResolveConfigured(requests, random, GmDrops?.Snapshot.Profile(dungeon, difficulty), cards, character: character);
	}

	public Draw[] ResolveConfigured(IReadOnlyList<Request> requests, Random random, DungeonDropProfile? profile, bool cards = true, bool replaceMaterials = true, CharacterRecord? character = null)
	{
		if (requests.Count == 0)
		{
			return Array.Empty<Draw>();
		}
		if ((object)profile == null || !profile.Custom)
		{
			return Resolve(requests, random, character);
		}
		if (requests.Count > 1024 || requests.Any((Request r) => string.IsNullOrWhiteSpace(r.Kind) || r.Kind.Length > 80))
		{
			throw new InvalidDataException("Invalid content reward requests");
		}
		List<Draw> list = new List<Draw>();
		foreach (Request request in requests)
		{
			PvfContentRewardRecipe.Selection[] selections = recipe(request.Recipe).Roll(request.Count, random, (PvfContentRewardRecipe.Group group, Random rng) => SelectConfigured(group, profile, cards, rng)).SelectMany((PvfContentRewardRecipe.Selection s) => CarrierPools?.ExpandConfigured(s, random, profile, cards, Rarity) ?? ExpandCarrier?.Invoke(s, random) ?? new PvfContentRewardRecipe.Selection[1] { s }).ToArray();
			list.AddRange(ResolveSelections(selections, request.Kind, random, character));
		}
		Draw[] obj = (replaceMaterials ? ReplaceMaterials(list, profile, cards, random, requests[0].Kind) : list.ToArray());
		Validate(obj);
		return obj;
	}

	private PvfContentRewardRecipe.Candidate? SelectConfigured(PvfContentRewardRecipe.Group group, DungeonDropProfile profile, bool cards, Random random)
	{
		DropPercentages rates = (cards ? profile.Cards : profile.Ground);
		Dictionary<int, decimal> dictionary = (cards ? profile.CardEquipmentItems : profile.GroundEquipmentItems);
		PvfContentRewardRecipe.Candidate[] array = group.Candidates.Where((PvfContentRewardRecipe.Candidate r) => r.Weight > 0).ToArray();
		decimal? equipment = rates.Equipment;
		if (equipment.HasValue)
		{
			decimal valueOrDefault = equipment.GetValueOrDefault();
			if (array.Any(Equipment))
			{
				bool hit = Cn115GmDropRules.Wins(valueOrDefault, random);
				array = array.Where((PvfContentRewardRecipe.Candidate r) => Equipment(r) == hit).ToArray();
			}
		}
		uint num = PvfMonsterDrops.Choose(array.Select((PvfContentRewardRecipe.Candidate r, int i) => new long[2]
		{
			i + 1,
			r.Weight
		}).ToArray(), random);
		if (num == 0)
		{
			return null;
		}
		PvfContentRewardRecipe.Candidate candidate = array[num - 1];
		if (candidate.Item > 0 && IsEquipment((uint)candidate.Item) && (dictionary != null || Enumerable.Range(0, 9).Any((int r) => rates.Quality(r).HasValue)))
		{
			uint item = Cn115GmDropRules.Choose((from r in array
				where r.Item > 0 && IsEquipment((uint)r.Item)
				select new long[2] { r.Item, r.Weight }).ToArray(), Rarity, rates.Quality, dictionary, random);
			if (item == 0)
			{
				return null;
			}
			PvfContentRewardRecipe.Candidate[] array2 = array.Where((PvfContentRewardRecipe.Candidate r) => r.Item == item).ToArray();
			uint num2 = PvfMonsterDrops.Choose(array2.Select((PvfContentRewardRecipe.Candidate r, int i) => new long[2]
			{
				i + 1,
				r.Weight
			}).ToArray(), random);
			candidate = array2[num2 - 1];
		}
		if (candidate.Item > 1 && !Equipment(candidate))
		{
			equipment = rates.Material;
			if (equipment.HasValue)
			{
				decimal valueOrDefault2 = equipment.GetValueOrDefault();
				if (!Cn115GmDropRules.Wins(valueOrDefault2, random))
				{
					return null;
				}
			}
		}
		return candidate;
		bool Equipment(PvfContentRewardRecipe.Candidate row)
		{
			if (row.Item > 0)
			{
				if (!IsEquipment((uint)row.Item))
				{
					if ((object)group.Equipment != null)
					{
						return CarrierPools?.Candidates(new PvfContentRewardRecipe.Selection((uint)row.Item, 1u, group.Equipment)).Any((PvfContentRewardRecipe.Selection s) => IsEquipment(s.Item)) ?? false;
					}
					return false;
				}
				return true;
			}
			return false;
		}
	}

	public Draw[] ReplaceMaterials(IReadOnlyList<Draw> native, DungeonDropProfile? profile, bool cards, Random random, string? kind = null, bool applyTrigger = true)
	{
		if ((object)profile == null || !profile.Custom)
		{
			return native.ToArray();
		}
		WisdomMaterialRule[] array = (cards ? profile.SpecialClearMaterials : profile.SpecialGroundMaterials);
		if (array == null)
		{
			return native.ToArray();
		}
		List<Draw> list = native.Where((Draw d) => d.Item.Item == 1 || IsEquipment(d.Item.Item)).ToList();
		decimal? num = (cards ? profile.Cards.Material : profile.Ground.Material);
		if (!applyTrigger || !num.HasValue || Cn115GmDropRules.Wins(num.Value, random))
		{
			list.AddRange(ResolveSelections((from r in Cn115GmDropRules.Materials(array, random)
				group r by r.Item into g
				select new PvfContentRewardRecipe.Selection(g.Key, checked((uint)g.Sum((PvfContentRewardRecipe.Selection r) => r.Count)), null)).ToArray(), kind ?? (cards ? "gm-clear-material" : "gm-ground-material"), random));
		}
		Validate(list);
		return list.ToArray();
	}

	internal string MistAuctionRecipeFingerprint(uint id)
	{
		PvfContentRewardRecipe pvfContentRewardRecipe = recipe(id);
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { pvfContentRewardRecipe.Id, pvfContentRewardRecipe.SourcePath, pvfContentRewardRecipe.Groups }))).ToLowerInvariant();
	}

	internal string MistAuctionItemFingerprint(uint item)
	{
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(inventory.Equipment(item) ?? delivery.Stackable(item) ?? throw new InvalidDataException("Missing Mist auction item source")))).ToLowerInvariant();
	}
}
