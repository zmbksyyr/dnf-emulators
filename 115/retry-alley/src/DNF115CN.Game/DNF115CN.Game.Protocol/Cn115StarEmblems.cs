using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115StarEmblems(SqliteInventoryStore store, PvfContentStore content, Cn115BootstrapOptions options)
{
	public sealed record Result(byte[] Response, byte[][] ChangedCores, bool Replayed);

	public static bool Allows(PvfContentRecord source, int group)
	{
		if (PvfStackableInventoryRules.Read(source).Type != "[avatar emblem]" || !source.Sections.TryGetProperty("[avatar emblem target type]", out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1)
		{
			return false;
		}
		HashSet<string> hashSet = (from v in value[0].EnumerateArray()
			select v.GetString()).ToHashSet();
		switch (group)
		{
		case 0:
			return hashSet.Contains("[A socket]");
		case 1:
			return hashSet.Contains("[B socket]");
		case 2:
			return hashSet.Contains("[C socket]");
		case 3:
			return hashSet.Contains("[D socket]");
		case 4:
			return hashSet.Overlaps(new string[4] { "[A socket]", "[B socket]", "[C socket]", "[D socket]" });
		case 5:
		case 6:
			return hashSet.Contains("[S socket]");
		default:
			return false;
		}
	}

	public Result Apply(CharacterRecord character, string key, byte[] identity)
	{
		StarEmblemCn115.Request request = StarEmblemCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return new Result(inventoryUseResult.Response, Array.Empty<byte[]>(), Replayed: true);
		}
		IReadOnlyList<InventoryItemRecord> before = store.List(character.AccountId, character.Id);
		StarEmblemRecord starEmblemRecord = store.StarEmblems(character.AccountId, character.Id).SingleOrDefault((StarEmblemRecord s) => s.Group == request.Group && s.Slot == request.Slot);
		if ((((int?)starEmblemRecord?.Item) ?? (-1)) != (int)request.Previous)
		{
			throw new InvalidDataException("Star position changed; refresh before retrying");
		}
		InventoryItemRecord inventoryItemRecord = null;
		List<InventoryItemRecord> list = before.ToList();
		if (request.BagSlot >= 0)
		{
			if (request.BagSlot < 289 || request.BagSlot > options.ShopEmblemLastSlot)
			{
				throw new InvalidDataException("Source is outside the emblem compartment");
			}
			inventoryItemRecord = before.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, (short)request.BagSlot));
			if ((object)inventoryItemRecord != null && inventoryItemRecord.Item == request.Item && inventoryItemRecord.State.Length == 212 && inventoryItemRecord.Sockets.Length == 0 && inventoryItemRecord.Auxiliary.Length == 0 && BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) == inventoryItemRecord.Item)
			{
				PvfContentRecord pvfContentRecord = content.FindStackable(inventoryItemRecord.Item);
				if ((object)pvfContentRecord != null && Allows(pvfContentRecord, request.Group))
				{
					PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(pvfContentRecord);
					if (Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, DateTimeOffset.UtcNow, options.LocalPermanentItems))
					{
						throw new InvalidDataException("Star emblem expired");
					}
					uint num = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
					if (num == 0)
					{
						throw new InvalidDataException("Empty emblem stack");
					}
					list.Remove(inventoryItemRecord);
					if (num > 1)
					{
						byte[] array = inventoryItemRecord.State.ToArray();
						BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num - 1);
						list.Add(inventoryItemRecord with
						{
							State = array
						});
					}
					goto IL_024e;
				}
			}
			throw new InvalidDataException("Star emblem ownership or color mismatch");
		}
		goto IL_024e;
		IL_024e:
		Cn115StackGrantPlanner.Plan plan = new Cn115StackGrantPlanner.Plan(Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>());
		if ((object)starEmblemRecord != null)
		{
			PvfStackableInventoryRules.Rule rule2 = PvfStackableInventoryRules.Read(content.FindStackable(starEmblemRecord.Item) ?? throw new InvalidDataException("Missing stored emblem PVF"));
			plan = Cn115StackGrantPlanner.Build(list, new global::_003C_003Ez__ReadOnlySingleElementList<Cn115StackGrantPlanner.Grant>(new Cn115StackGrantPlanner.Grant(starEmblemRecord.Item, 1u, 0, 289, options.ShopEmblemLastSlot, rule2.StackLimit ?? options.ShopDefaultStackLimit, starEmblemRecord.State, 0, -1))) ?? throw new InvalidDataException("Emblem compartment is full");
		}
		byte[] response = StarEmblemCn115.Success(request, Convert.FromHexString(options.StarEmblemTrailerHex));
		InventoryUseResult inventoryUseResult2 = store.ExchangeStarEmblem(character.AccountId, character.Id, key, identity, request.Group, request.Slot, starEmblemRecord, inventoryItemRecord, plan.NewItems, plan.Updates, response) ?? throw new InvalidDataException("Star inventory changed before commit");
		IReadOnlyList<InventoryItemRecord> after = store.List(character.AccountId, character.Id);
		byte[][] changedCores = (from a in (from i in before
				where i.Address.Space == 0
				select i.Address).Union(from i in after
				where i.Address.Space == 0
				select i.Address)
			orderby a.Slot
			where !Equal(before.SingleOrDefault((InventoryItemRecord i) => i.Address == a), after.SingleOrDefault((InventoryItemRecord i) => i.Address == a))
			select a).Select(delegate(ItemAddress a)
		{
			InventoryItemRecord? inventoryItemRecord2 = after.SingleOrDefault((InventoryItemRecord i) => i.Address == a);
			byte[] array2 = inventoryItemRecord2?.State.ToArray() ?? new byte[212];
			BinaryPrimitives.WriteInt16LittleEndian(array2, a.Slot);
			if ((object)inventoryItemRecord2 == null)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(2), uint.MaxValue);
			}
			return array2;
		}).ToArray();
		return new Result(inventoryUseResult2.Response, changedCores, inventoryUseResult2.Replayed);
	}

	private static bool Equal(InventoryItemRecord? a, InventoryItemRecord? b)
	{
		if ((object)a != null)
		{
			if ((object)b != null && a.Item == b.Item)
			{
				return ((ReadOnlySpan<byte>)a.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)b.State);
			}
			return false;
		}
		return (object)b == null;
	}
}
