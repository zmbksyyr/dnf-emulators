using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115NpcPurchase
{
	public sealed record Payment(uint Gold, PurchaseMaterials? Materials, IReadOnlyList<InventoryItemRecord> Remaining)
	{
		public CashPurchaseLimit? Limit { get; set; }
	}

	public static IReadOnlyDictionary<uint, uint>? MaterialCosts(PvfContentRecord item, uint count, bool purchaseLimitHandled = false)
	{
		if (count == 0)
		{
			throw new InvalidDataException("Empty NPC purchase");
		}
		JsonElement value = item.Sections;
		if (value.EnumerateObject().Any((JsonProperty p) => p.Name.Contains("buy limit", StringComparison.Ordinal) || (p.Name.Contains("purchase limit", StringComparison.Ordinal) && (!purchaseLimitHandled || !(p.Name == "[purchase limit]"))) || p.Name == "[purchase material]"))
		{
			throw new InvalidDataException("Unresolved NPC purchase restrictions");
		}
		if (!item.Sections.TryGetProperty("[need material]", out value))
		{
			return null;
		}
		uint[] array = PvfNpcShopCatalog.FindRootIntegers(item, "[need material]");
		if (array == null || array.Length == 0 || array.Length % 2 != 0)
		{
			throw new InvalidDataException("Ambiguous NPC material price");
		}
		Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
		for (int num = 0; num < array.Length; num += 2)
		{
			uint num2 = array[num];
			uint num3 = array[num + 1];
			bool flag = ((num2 == 0 || num2 == uint.MaxValue) ? true : false);
			if (flag || num2 == item.Id || num3 == 0 || dictionary.ContainsKey(num2))
			{
				throw new InvalidDataException("Invalid NPC material price");
			}
			dictionary.Add(num2, checked(num3 * count));
		}
		return dictionary;
	}

	public static Payment Plan(PvfContentRecord item, uint count, IReadOnlyList<InventoryItemRecord> owned, IReadOnlyDictionary<uint, uint> balances, Cn115ShopInventory delivery, bool neverExpire, string? purchaseDay = null, IReadOnlyDictionary<uint, uint>? offerCosts = null, string? purchaseWeek = null, NpcCarryCalendar? calendar = null)
	{
		CashPurchaseLimit cashPurchaseLimit = DailyLimit(item, count, purchaseDay, purchaseWeek, calendar);
		IReadOnlyDictionary<uint, uint> readOnlyDictionary = MaterialCosts(item, count, (object)cashPurchaseLimit != null);
		IReadOnlyDictionary<uint, uint> readOnlyDictionary2 = offerCosts ?? readOnlyDictionary;
		if (readOnlyDictionary2 != null && (readOnlyDictionary2.Count == 0 || readOnlyDictionary2.Any((KeyValuePair<uint, uint> p) =>
		{
			uint key = p.Key;
			bool flag = ((key == 0 || key == uint.MaxValue) ? true : false);
			return flag || p.Key == item.Id || p.Value == 0;
		})))
		{
			throw new InvalidDataException("Invalid NPC offer material price");
		}
		if (readOnlyDictionary2 == null)
		{
			return new Payment(checked(PvfNpcShopCatalog.Price(item, (object)cashPurchaseLimit != null) * count), null, owned)
			{
				Limit = cashPurchaseLimit
			};
		}
		List<InventoryConsumption> list = new List<InventoryConsumption>();
		List<EquipmentSharedConsumption> list2 = new List<EquipmentSharedConsumption>();
		foreach (KeyValuePair<uint, uint> item2 in readOnlyDictionary2)
		{
			var (id, num3) = item2;
			if (SqliteAccountMaterialStore.Contains(id))
			{
				uint valueOrDefault = balances.GetValueOrDefault(id);
				if (num3 > valueOrDefault || valueOrDefault > int.MaxValue)
				{
					throw new InvalidDataException("Insufficient shared NPC materials");
				}
				list2.Add(new EquipmentSharedConsumption(id, valueOrDefault, num3));
				continue;
			}
			PvfContentRecord source = delivery.Stackable(id) ?? throw new InvalidDataException("Missing NPC material definition");
			PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(source);
			uint num4 = num3;
			foreach (InventoryItemRecord item3 in from r in owned
				where r.Item == id && Cn115MaterialInventory.CanConsume(r, rule)
				orderby r.Address.Slot
				select r)
			{
				if (item3.State.Length != 212 || item3.Sockets.Length != 0 || item3.Auxiliary.Length != 0 || BinaryPrimitives.ReadUInt32LittleEndian(item3.State.AsSpan(2)) != id || Cn115ItemExpiration.IsExpired(item3.State, rule.ExpirationLocal, DateTimeOffset.UtcNow, neverExpire))
				{
					continue;
				}
				uint num5 = BinaryPrimitives.ReadUInt32LittleEndian(item3.State.AsSpan(6));
				uint num6 = Math.Min(num5, num4);
				if (num6 != 0)
				{
					byte[] array = null;
					if (num6 < num5)
					{
						array = item3.State.ToArray();
						BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num5 - num6);
					}
					list.Add(new InventoryConsumption(item3, array));
					num4 -= num6;
					if (num4 == 0)
					{
						break;
					}
				}
			}
			if (num4 == 0)
			{
				continue;
			}
			throw new InvalidDataException("Insufficient carried NPC materials");
		}
		Dictionary<long, InventoryConsumption> changes = list.ToDictionary((InventoryConsumption c) => c.Before.Instance);
		InventoryItemRecord[] remaining = (from r in owned
			where !changes.TryGetValue(r.Instance, out var value) || value.Remaining != null
			select (!changes.TryGetValue(r.Instance, out var value)) ? r : r with
			{
				State = value.Remaining
			}).ToArray();
		return new Payment(0u, new PurchaseMaterials(list, list2), remaining)
		{
			Limit = cashPurchaseLimit
		};
	}

	public static CashPurchaseLimit? DailyLimit(PvfContentRecord item, uint count, string? day, string? week = null, NpcCarryCalendar? calendar = null)
	{
		if (item.Sections.TryGetProperty("[purchase carry over]", out _) && !item.Sections.TryGetProperty("[purchase limit]", out _))
			throw new InvalidDataException("NPC carry-over requires a validated calendar");
		if (!item.Sections.TryGetProperty("[purchase limit]", out var field))
			return null;
		if (field.ValueKind != JsonValueKind.Array || field.GetArrayLength() != 1 ||
		    field[0].ValueKind != JsonValueKind.Array || field[0].GetArrayLength() != 3)
			throw new InvalidDataException("Unsupported NPC purchase-limit shape");
		var row = field[0];
		if (row[0].ValueKind != JsonValueKind.String || row[1].ValueKind != JsonValueKind.String ||
		    row[2].ValueKind != JsonValueKind.Number || !row[2].TryGetInt32(out int maximum) || maximum <= 0 || count == 0)
			throw new InvalidDataException("Invalid NPC purchase limit");
		string? scope = row[0].GetString();
		if (scope is not ("character" or "account" or "integration"))
			throw new InvalidDataException("Unknown NPC purchase-limit scope");
		bool validDay = DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date);
		string window = row[1].GetString() switch
		{
			"daily" when validDay => "daily:" + day,
			"weekly" when DateOnly.TryParseExact(week, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
				=> "weekly:" + week,
			"monthly" when validDay => "monthly:" + date.ToString("yyyy-MM", CultureInfo.InvariantCulture),
			"accumulate" => "accumulate",
			_ => throw new InvalidDataException("Unsupported NPC purchase period or calendar")
		};
		return Cn110NpcCarry.Apply(item, new CashPurchaseLimit(scope != "character", (scope == "integration" ? "npc:integration:" : "npc:") + window, maximum, count), calendar);
	}
}
