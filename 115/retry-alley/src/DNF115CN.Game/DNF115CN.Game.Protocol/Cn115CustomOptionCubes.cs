using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115CustomOptionCubes(SqliteInventoryStore store, PvfContentStore stackables, Cn115Inventory inventory, PvfEquipmentOptions catalog, TimeProvider? time = null)
{
	private static readonly HashSet<string> CubeMetadata = new HashSet<string> { "[action type]", "[action usable place]", "[icon marks]", "[guide name]", "[bidding start price]", "[using link index]", "[need material]", "[purchase limit]", "[item category]", "[item drop effect]" };

	public InventoryItemRecord? Target(CharacterRecord character, CustomOptionCubeCn115.Request r)
	{
		return store.List(character.AccountId, character.Id).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(r.Space, r.Slot));
	}

	public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity)
	{
		byte[] stableIdentity = identity.AsSpan().ToArray();
		return UseDecoded(character, key, stableIdentity, CustomOptionCubeCn115.Parse(stableIdentity), null).Receipt;
	}

	internal (InventoryUseResult Receipt, InventoryItemRecord? CommittedTarget) UseSelected(CharacterRecord character,
		string key, byte[] identity, CustomOptionCubeCn115.Request request, Action ensureCurrent)
		=> UseDecoded(character, key, identity.AsSpan().ToArray(), request, ensureCurrent);

	private (InventoryUseResult Receipt, InventoryItemRecord? CommittedTarget) UseDecoded(CharacterRecord character,
		string key, byte[] identity, CustomOptionCubeCn115.Request r, Action? ensureCurrent)
	{
		ensureCurrent?.Invoke();
		InventoryUseResult? saved = store.FindUse(character.AccountId, character.Id, key, identity);
		ensureCurrent?.Invoke();
		if (saved != null)
			return (saved, null);
		IReadOnlyList<InventoryItemRecord> source = store.List(character.AccountId, character.Id);
		InventoryItemRecord inventoryItemRecord = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, r.SourceSlot)) ?? throw new InvalidDataException("Missing owned custom-option cube");
		InventoryItemRecord inventoryItemRecord2 = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(r.Space, r.Slot)) ?? throw new InvalidDataException("Missing owned custom equipment");
		inventory.TrainingRestrictions?.RequireAllowed(inventoryItemRecord2, "restrict change option");
		PvfContentRecord pvfContentRecord = stackables.FindStackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing cube PVF");
		if (!pvfContentRecord.Sections.TryGetProperty("[action type]", out var value) || value.GetArrayLength() != 1)
		{
			throw new InvalidDataException("Missing custom cube action rule");
		}
		JsonElement jsonElement = value[0];
		bool flag = r.Action == 340;
		int arrayLength = jsonElement.GetArrayLength();
		bool flag2 = ((arrayLength < 2 || arrayLength > 3) ? true : false);
		if (flag2 || jsonElement[0].GetString() != (flag ? "[new random option change cube]" : "[new random option lottery]") || jsonElement[1].GetInt32() != 1 || (flag && jsonElement.GetArrayLength() != 2))
		{
			throw new InvalidDataException("Item is not a custom-equipment lottery cube");
		}
		int num = ((jsonElement.GetArrayLength() == 3) ? jsonElement[2].GetInt32() : 0);
		flag2 = ((num < 0 || num > 3) ? true : false);
		if (flag2 || BitOperations.PopCount(r.Locks) != num || r.Action != (uint)(flag ? 340 : ((num == 0) ? 320 : 321)))
		{
			throw new InvalidDataException("Locked option count does not match this cube's PVF");
		}
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(pvfContentRecord, inventory.ItemsNeverExpire);
		TimeProvider clock = time ?? TimeProvider.System;
		DateTimeOffset utcNow = clock.GetUtcNow();
		DateTimeOffset? lockedAt = null;
		void RequireEligibleDeadline(DateTimeOffset now)
		{
			if (Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, now, inventory.ItemsNeverExpire)
				|| Cn115ItemExpiration.IsExpired(inventoryItemRecord2.State, null, now, inventory.ItemsNeverExpire))
				throw new InvalidDataException("Custom option cube or target expired");
		}
		void ValidateNewUse()
		{
			// The first call uses the same post-lock clock sample as cooldown; the last rechecks at commit.
			DateTimeOffset now = lockedAt ?? clock.GetUtcNow();
			lockedAt = null;
			RequireEligibleDeadline(now);
		}
		if (inventoryItemRecord.Instance == inventoryItemRecord2.Instance || inventoryItemRecord.State.Length != 212 || inventoryItemRecord2.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item || inventoryItemRecord.Sockets.Length != 0 || inventoryItemRecord.Auxiliary.Length != 0 || inventoryItemRecord2.Sockets.Length != 0 || inventoryItemRecord2.Auxiliary.Length != 0 || rule.Type != "[town and dungeon]" || rule.UnhandledSections.Any(delegate(string s)
		{
			bool flag3 = !CubeMetadata.Contains(s) && s != "[possible job and grow type]";
			if (flag3)
			{
				bool flag4 = inventory.ItemsNeverExpire;
				if (flag4)
				{
					bool flag5 = ((s == "[weekly delete item]" || s == "[able expire by em]") ? true : false);
					flag4 = flag5;
				}
				flag3 = !flag4;
			}
			return flag3;
		}) || rule.Package.Length != 0 || (object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null || character.Level < rule.MinimumLevel || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains<string>(inventory.JobToken(character))) || !JobAllows(pvfContentRecord, character) || !catalog.IsCustom(inventoryItemRecord2.Item) || !inventory.CanPlace(character, inventoryItemRecord2, inventoryItemRecord2.Address))
		{
			throw new InvalidDataException("Cube or custom equipment is not eligible");
		}
		RequireEligibleDeadline(utcNow);
		if (BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6)) == 0)
		{
			throw new InvalidDataException("Empty custom cube stack");
		}
		byte[] replacement = (flag ? catalog.Replace(inventoryItemRecord2.Item, inventoryItemRecord2.State, r.OptionIndex, r.OptionId) : catalog.Reroll(inventoryItemRecord2.Item, inventoryItemRecord2.State, r.Locks));
		checked
		{
			object obj;
			if (rule.CooldownMilliseconds != 0)
			{
				int? cooldownGroup = rule.CooldownGroup;
				object key2;
				if (cooldownGroup.HasValue)
				{
					int valueOrDefault = cooldownGroup.GetValueOrDefault();
					key2 = $"group:{valueOrDefault}";
				}
				else
				{
					key2 = $"item:{inventoryItemRecord.Item}";
				}
				obj = new InventoryUseCooldown((string)key2, utcNow.ToUnixTimeMilliseconds(), utcNow.ToUnixTimeMilliseconds() + rule.CooldownMilliseconds)
				{
					CurrentUnixMilliseconds = () => (lockedAt = clock.GetUtcNow()).Value.ToUnixTimeMilliseconds()
				};
			}
			else
			{
				obj = null;
			}
			InventoryUseCooldown inventoryUseCooldown = (InventoryUseCooldown)obj;
			SqliteInventoryStore sqliteInventoryStore = store;
			long accountId = character.AccountId;
			long id = character.Id;
			global::_003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption> materials = new global::_003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption>(new EquipmentMaterialConsumption(inventoryItemRecord, 1u));
			uint expectedGold = (uint)store.Gold(character.AccountId, character.Id);
			EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
			byte[] response = EtcItemCn115.Result(CustomOptionCubeCn115.Envelope(r), 0);
			InventoryUseCooldown cooldown = inventoryUseCooldown;
			ensureCurrent?.Invoke();
			InventoryUseResult written = sqliteInventoryStore.EnhanceOnceValidated(ValidateNewUse,
				accountId, id, key, identity, inventoryItemRecord2, replacement, materials, expectedGold, 0u, shared, response,
				cooldown: cooldown, ensureCurrentSelection: ensureCurrent)
				?? throw new InvalidDataException("Cube is on cooldown or inventory changed before commit");
			return (written, written.Replayed ? null : inventoryItemRecord2 with { State = replacement });
		}
	}

	private bool JobAllows(PvfContentRecord script, CharacterRecord character)
	{
		if (!script.Sections.TryGetProperty("[possible job and grow type]", out var value))
		{
			return true;
		}
		if (value.GetArrayLength() != 1 || value[0].GetArrayLength() % 2 != 0)
		{
			throw new InvalidDataException("Malformed cube profession restriction");
		}
		JsonElement jsonElement = value[0];
		string text = inventory.JobToken(character);
		for (int i = 0; i < jsonElement.GetArrayLength(); i += 2)
		{
			if (jsonElement[i].GetString() == text && jsonElement[i + 1].GetInt32() == character.Growth)
			{
				return true;
			}
		}
		return false;
	}
}
