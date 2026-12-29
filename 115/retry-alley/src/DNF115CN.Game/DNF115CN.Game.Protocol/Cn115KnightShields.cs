using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115KnightShields(SqliteInventoryStore items, SqliteCharacterStore characters, Cn115Inventory inventory, PvfKnightShieldCatalog catalog, Cn115BootstrapOptions options)
{
	private static readonly ItemAddress[] scope = Enumerable.Range(0, 5).Select(Address).ToArray();

	public static ItemAddress Address(int slot)
	{
		if (slot != 0)
		{
			return new ItemAddress(33, checked((short)slot));
		}
		return new ItemAddress(3, 24);
	}

	public static bool Handles(CharacterRecord character, ItemMoveCn115.Request move)
	{
		if (!KnightShieldsCn115.IsSelection(move.Bag) && !KnightShieldsCn115.IsSelection(move.OtherBag))
		{
			if (character.Job == 12)
			{
				if (!(new ItemAddress(move.Bag, move.Slot) == Address(0)))
				{
					return new ItemAddress(move.OtherBag, move.OtherSlot) == Address(0);
				}
				return true;
			}
			return false;
		}
		return true;
	}

	private InventoryItemRecord[] Rows(CharacterRecord character)
	{
		return (from i in items.List(character.AccountId, character.Id)
			where scope.Contains(i.Address)
			select i).ToArray();
	}

	private static uint[] State(IReadOnlyList<InventoryItemRecord> rows)
	{
		return scope.Select((ItemAddress a) => rows.SingleOrDefault((InventoryItemRecord i) => i.Address == a)?.Item ?? 0).ToArray();
	}

	public uint[] Current(CharacterRecord character)
	{
		return State(Rows(character));
	}

	private InventoryUseResult Save(CharacterRecord character, string key, byte[] identity, InventoryItemRecord[] before, uint[] next, byte[] response)
	{
		HashSet<uint> completed = characters.CompletedQuests(character.AccountId, character.Id).ToHashSet();
		if (character.Job != 12 || next.Length != 5 || next.Where((uint i) => i != 0).Distinct().Count() != next.Count((uint i) => i != 0) || next.Any((uint i) => i != 0 && !catalog.Allows(i, character, completed)) || before.Select((InventoryItemRecord i) => i.Item).Distinct().Count() != before.Length || before.Any(delegate(InventoryItemRecord i)
		{
			if (catalog.Items.ContainsKey(i.Item) && i.State.Length == 212 && i.Sockets.Length == 0 && i.Auxiliary.Length == 0)
			{
				byte[] fusion = i.Fusion;
				if (fusion != null)
				{
					return fusion.Length > 0;
				}
				return false;
			}
			return true;
		}))
		{
			throw new InvalidDataException("Shield selection violates current job, unlock or inventory rules");
		}
		CashShopDelivery[] after = (from p in next.Select((uint item, int slot) => (item: item, slot: slot))
			where p.item != 0
			select p).Select(delegate((uint item, int slot) p)
		{
			InventoryItemRecord inventoryItemRecord = before.SingleOrDefault((InventoryItemRecord i) => i.Item == p.item);
			return ((object)inventoryItemRecord != null) ? new CashShopDelivery(p.item, Address(p.slot), inventoryItemRecord.State, inventoryItemRecord.Sockets, inventoryItemRecord.Auxiliary)
			{
				Instance = inventoryItemRecord.Instance,
				Fusion = inventoryItemRecord.Fusion
			} : new CashShopDelivery(p.item, Address(p.slot), inventory.NewItemState(p.item, 46242u), Array.Empty<byte>(), Array.Empty<byte>());
		}).ToArray();
		return items.SelectEquipmentOnce(character, key, identity, scope, before, after, response) ?? throw new InvalidDataException("Shield selection changed concurrently");
	}

	public InventoryUseResult Favorites(CharacterRecord character, string key, byte[] body)
	{
		uint[] array = KnightShieldsCn115.Parse(body);
		InventoryUseResult inventoryUseResult = items.FindUse(character.AccountId, character.Id, key, body);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		InventoryItemRecord[] array2 = Rows(character);
		if (array[0] != State(array2)[0])
		{
			throw new InvalidDataException("C649 cannot change the active shield");
		}
		return Save(character, key, body, array2, array, KnightShieldsCn115.State(array, success: true, options.KnightShieldSuccessOpaqueByte));
	}

	public InventoryUseResult Move(CharacterRecord character, string key, ItemMoveCn115.Request request, byte[] response)
	{
		byte[] array = ItemMoveCn115.BuildRequest(request);
		InventoryUseResult inventoryUseResult = items.FindUse(character.AccountId, character.Id, key, array);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		if (request.Count != 0 || request.AppearanceFlag != 0)
		{
			throw new InvalidDataException("Unsupported native shield move");
		}
		InventoryItemRecord[] array2 = Rows(character);
		uint[] next = State(array2);
		if (request.Bag == 34 && request.OtherBag == 33 && request.OtherSlot == 0 && request.Item != 0 && Saved(request.OtherItem, 0))
		{
			int num = Array.IndexOf(next, request.Item, 1);
			if (num > 0)
			{
				next[num] = next[0];
			}
			next[0] = request.Item;
		}
		else
		{
			if (request.Bag == 33 && request.OtherBag == 33)
			{
				short slot = request.Slot;
				if (slot >= 0 && slot < 5)
				{
					slot = request.OtherSlot;
					if (slot >= 0 && slot < 5 && request.Slot != request.OtherSlot && (request.Slot == 0 || request.OtherSlot == 0) && next[request.Slot] != 0 && Saved(request.Item, request.Slot) && Saved(request.OtherItem, request.OtherSlot))
					{
						ref uint reference = ref next[request.Slot];
						ref uint reference2 = ref next[request.OtherSlot];
						uint num2 = next[request.OtherSlot];
						uint num3 = next[request.Slot];
						reference = num2;
						reference2 = num3;
						goto IL_01fc;
					}
				}
			}
			if (request.Bag != 33 || request.Slot != 0 || request.OtherBag != 34 || !Saved(request.Item, 0))
			{
				throw new InvalidDataException("Not a current shield selection direction or stale shield identity");
			}
			next[0] = 0u;
		}
		goto IL_01fc;
		IL_01fc:
		return Save(character, key, array, array2, next, response);
		bool Saved(uint claimed, int num4)
		{
			if (claimed != 0)
			{
				return claimed == next[num4];
			}
			return true;
		}
	}

	public async Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		if (character.Job == 12 && connection.Session.AccountId == character.AccountId && connection.Session.SelectedCharacterId == character.Id)
		{
			byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 567, Cn115PacketCipher.Transform(cn115KeyMaterial, 567, KnightShieldsCn115.State(Current(character), success: false, 0), encrypt: true)), "CN115 saved five shield selections", ct);
			}
		}
	}
}
