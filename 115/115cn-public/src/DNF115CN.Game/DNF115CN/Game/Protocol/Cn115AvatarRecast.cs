using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AvatarRecast(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, PvfAvatarRecastCatalog catalog, Func<int, int, int>? random = null, uint rareRecastGoldCost = 5000000u)
{
	public const int LocalCloneChancePerTenThousand = 500;

	public InventoryUseResult Execute(CharacterRecord character, string key, byte[] identity)
	{
		AvatarRecastCn115.Request request = AvatarRecastCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		string text = inventory.JobToken(character) ?? throw new InvalidDataException("Missing current character job");
		if (!catalog.Jobs.TryGetValue(text, out IReadOnlyDictionary<string, PvfAvatarRecastCatalog.Part> value))
		{
			throw new InvalidDataException("No recast rules for this job");
		}
		IReadOnlyList<InventoryItemRecord> source = store.List(character.AccountId, character.Id);
		IReadOnlyDictionary<long, long> readOnlyDictionary = store.AppearanceLinks(character.AccountId, character.Id);
		List<InventoryItemRecord> list = new List<InventoryItemRecord>();
		PvfAvatarRecastCatalog.Part part = null;
		AvatarRecastCn115.Source[] sources = request.Sources;
		JsonElement[] array = default;
		foreach (AvatarRecastCn115.Source input in sources)
		{
			InventoryItemRecord inventoryItemRecord = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(1, checked((short)input.Slot)));
			PvfAvatarRecastCatalog.Part value2;
			int num3;
			if ((object)inventoryItemRecord != null && inventoryItemRecord.Item == input.Item && inventoryItemRecord.State.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) == inventoryItemRecord.Item && !Cn110InventorySortLocks.Locked(inventoryItemRecord.State) && inventoryItemRecord.State[109] == 0 && Cn110EquipmentWave2.EmptyAvatarAttachments(inventoryItemRecord))
			{
				byte[] fusion = inventoryItemRecord.Fusion;
				if ((fusion == null || fusion.Length <= 0) && !readOnlyDictionary.ContainsKey(inventoryItemRecord.Instance) && !readOnlyDictionary.Values.Contains(inventoryItemRecord.Instance))
				{
					PvfContentRecord pvfContentRecord = inventory.Equipment(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing recast source PVF");
					PvfEquipmentRules.Rule rule = inventory.Rule(inventoryItemRecord.Item) ?? throw new InvalidDataException("Invalid recast source type");
					int num2;
					if (value.TryGetValue(rule.Type, out value2) && ((object)part == null || !(part.Type != value2.Type)) && PvfEquipmentRules.MeetsBaseRequirements(rule, character.Level, text, value2.Type) && PvfAvatarRecastCatalog.Number(pvfContentRecord, "[grade]") == ((request.Mode == 0) ? 2 : value2.Grade) && !pvfContentRecord.Sections.TryGetProperty("[impossible disjoint]", out var _) && !PvfUpgradeTicket.Values(pvfContentRecord, "[impossible contents]").Any((JsonElement v) =>
					{
						bool flag5 = v.ValueKind == JsonValueKind.String;
						if (flag5)
						{
							string text2 = v.GetString();
							bool flag6 = ((text2 == "disjoint" || text2 == "[disjoint]") ? true : false);
							flag5 = flag6;
						}
						return flag5;
					}))
					{
						array = PvfUpgradeTicket.Values(pvfContentRecord, "[attach type]");
						num2 = ((array == null || array.Length != 1) ? 1 : 0);
					}
					else
					{
						num2 = 1;
					}
					bool flag = (byte)num2 != 0;
					if (!flag)
					{
						bool isClearAvatar = PvfUpgradeTicket.Values(pvfContentRecord, "[item category]")
							.Any((JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() == "clear avatar");
						string? attachType = array[0].GetString();
						bool allowedAttach = (attachType is "[free]" or "[avatar trade]") && !(request.Mode == 1 && isClearAvatar);
						flag = !allowedAttach;
					}
					if (!flag)
					{
						Cn115ShopInventory.SlotRange slotRange = delivery.Destination(inventoryItemRecord.Item, inventory.AvatarLastSlot(character));
						if ((object)slotRange != null && slotRange.Space == 1 && input.Slot >= slotRange.First)
						{
							num3 = ((input.Slot > slotRange.Last) ? 1 : 0);
							goto IL_035a;
						}
					}
					num3 = 1;
					goto IL_035a;
				}
			}
			throw new InvalidDataException("Missing, changed, embedded or appearance-linked recast avatar");
			IL_035a:
			bool flag3 = (byte)num3 != 0;
			if (!flag3)
			{
				bool flag2 = !inventory.ItemsNeverExpire;
				if (flag2)
				{
					uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(56));
					bool flag4 = ((num4 == 0 || num4 == uint.MaxValue) ? true : false);
					flag2 = !flag4;
				}
				flag3 = flag2;
			}
			if (flag3)
			{
				throw new InvalidDataException("Recast requires permanent tradable avatars of the same part and current job/grade");
			}
			part = value2;
			list.Add(inventoryItemRecord);
		}
		if ((object)part == null || !catalog.Allows(part, request.Option))
		{
			throw new InvalidDataException("Invalid recast ability selection");
		}
		if (request.Mode == 1 && part.Alternatives.Length == 0)
		{
			throw new InvalidDataException("Rare avatar recast requires alternative appearance targets");
		}
		uint goldCost = request.Mode == 1 ? rareRecastGoldCost : 0u;
		uint currentGold = checked((uint)store.Gold(character.AccountId, character.Id));
		if (currentGold < goldCost)
		{
			throw new InvalidDataException("Insufficient gold for rare avatar recast");
		}
		uint num5 = part.CloneItem;
		if (part.Alternatives.Length != 0 && Draw(10000) >= 500)
		{
			int roll = Draw(part.Alternatives.Sum((PvfAvatarRecastCatalog.Target t) => t.Weight));
			num5 = part.Alternatives.First((PvfAvatarRecastCatalog.Target t) =>
			{
				if (roll < t.Weight)
				{
					return true;
				}
				roll -= t.Weight;
				return false;
			}).Item;
		}
		HashSet<long> consumed = list.Select((InventoryItemRecord s) => s.Instance).ToHashSet();
		checked
		{
			Cn115StackGrantPlanner.Plan plan = delivery.Plan(source.Where((InventoryItemRecord i) => !consumed.Contains(i.Instance)).ToArray(), new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((num5, 1u)), new Dictionary<uint, byte> { [num5] = (byte)request.Option }, avatarLastSlot: inventory.AvatarLastSlot(character)) ?? throw new InvalidDataException("Full avatar bag");
			if (plan.NewItems.Length != 1 || plan.Updates.Length != 0 || plan.NewItems[0].Address.Space != 1)
			{
				throw new InvalidDataException("Recast did not plan one avatar");
			}
			return store.DisjointOnce(character.AccountId, character.Id, key, identity, list, plan.NewItems, plan.Updates, currentGold, new byte[1] { 1 }, null, null, requireUnreferencedSources: true, (IReadOnlyList<InventoryItemRecord> inserted) =>
			{
				InventoryItemRecord inventoryItemRecord2 = inserted.Single();
				return AvatarRecastCn115.Success(request, (ushort)inventoryItemRecord2.Address.Slot, inventoryItemRecord2.Item, (uint)inventoryItemRecord2.Instance);
			}, goldCost: goldCost) ?? throw new InvalidDataException("Avatar recast source or inventory changed before commit");
		}
		int Draw(int maximum)
		{
			int num6 = (random ?? new Func<int, int, int>(RandomNumberGenerator.GetInt32))(0, maximum);
			if (num6 < 0 || num6 >= maximum)
			{
				throw new InvalidDataException("Invalid avatar recast draw");
			}
			return num6;
		}
	}
}
