using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EquipmentQuality(
	SqliteInventoryStore store,
	PvfContentStore equipment,
	PvfContentStore stackables,
	Cn115BootstrapOptions? options = null,
	Cn115Storage? storage = null,
	Func<int, int>? draw = null,
	TimeProvider? clock = null)
{
	public sealed record Outcome(
		InventoryUseResult Use,
		ItemAddress TargetAddress,
		ItemAddress? ConsumedBagAddress,
		bool UsedVault,
		uint BoxItem,
		uint OldSeed,
		uint NewSeed,
		byte[] TargetState,
		byte[]? BoxState,
		ushort BoxSlot,
		uint BoxRemaining);

	private readonly TimeProvider time = clock ?? TimeProvider.System;

	public PvfBoostUpTrainingItemRestrictions? TrainingRestrictions { get; set; }

	public Cn115Inventory? Inventory { get; set; }

	public Outcome Reset(CharacterRecord character, string key, byte[] identity)
	{
		EquipmentQualityCn115.Request request = EquipmentQualityCn115.Parse(identity);
		InventoryUseResult? replayed = store.FindUse(character.AccountId, character.Id, key, identity);
		if (replayed != null)
		{
			return Replay(character, request, replayed);
		}

		bool permanentItems = options?.LocalPermanentItems ?? false;
		DateTimeOffset now = time.GetUtcNow();
		IReadOnlyList<InventoryItemRecord> owned = store.List(character.AccountId, character.Id);
		InventoryItemRecord target = FindTarget(owned, request)
			?? throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInvalidTarget, $"Missing quality-reset target ({request.TargetSpace},{request.TargetSlot}) item={request.TargetItem}");

		if (target.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(2)) != target.Item)
		{
			throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInvalidTarget, "Invalid target equipment snapshot");
		}
		if (target.State[13] != 0 ||
			target.State[109] != 0 ||
			target.State[19] > 4 ||
			Cn110InventorySortLocks.Locked(target.State) ||
			Cn115ItemExpiration.IsExpired(target.State, null, now, permanentItems))
		{
			throw new EquipmentQualityException(EquipmentQualityCn115.ErrorLockedOrSealed, "Target equipment is sealed, locked, unpurified or expired");
		}
		PvfContentRecord targetScript = equipment.FindEquipment(target.Item)
			?? throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInvalidTarget, "Target is not equipment");
		if (!PvfKaleidoBoxRules.IsEligibleTarget(targetScript))
		{
			throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInvalidTarget, "Target equipment type cannot adjust quality");
		}

		string? jobToken = Inventory?.JobToken(character);
		(InventoryItemRecord BoxRecord, PvfContentRecord BoxScript, PvfKaleidoBoxRules.BoxRule BoxRule, bool FromVault) selected =
			SelectBox(character, owned, target, targetScript, request, jobToken, now, permanentItems);

		uint currentCount = BinaryPrimitives.ReadUInt32LittleEndian(selected.BoxRecord.State.AsSpan(6));
		if (currentCount == 0)
		{
			throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInsufficientMaterial, "Kaleido box stack is empty");
		}

		uint oldSeed = EquipmentQualityCn115.ReadSeed(target.State);
		uint newSeed = EquipmentQualityCn115.RollSeed(selected.BoxRule.MinPercent, selected.BoxRule.MaxPercent, oldSeed, draw);
		byte[] nextState = EquipmentQualityCn115.ApplySeed(target.State, newSeed);

		ushort responseSlot = selected.FromVault ? ushort.MaxValue : checked((ushort)selected.BoxRecord.Address.Slot);
		uint remaining = currentCount - 1u;
		byte[] response = EquipmentQualityCn115.Success(responseSlot, remaining, EquipmentQualityCn115.ResultKeepWindow);
		byte[] boxState = selected.BoxRecord.State.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(boxState.AsSpan(6), remaining);

		PvfConsumableRules.Rule boxConsumable = PvfConsumableRules.Read(selected.BoxScript, permanentItems);
		InventoryUseCooldown? cooldown = null;
		if (boxConsumable.CooldownMilliseconds > 0)
		{
			long nowMs = now.ToUnixTimeMilliseconds();
			string cooldownKey = boxConsumable.CooldownGroup.HasValue ? $"group:{boxConsumable.CooldownGroup.Value}" : $"item:{selected.BoxRecord.Item}";
			cooldown = new InventoryUseCooldown(cooldownKey, nowMs, checked(nowMs + boxConsumable.CooldownMilliseconds));
		}

		IReadOnlyList<EquipmentMaterialConsumption> bagConsumptions = selected.FromVault
			? Array.Empty<EquipmentMaterialConsumption>()
			: [new EquipmentMaterialConsumption(selected.BoxRecord, 1u)];
		IReadOnlyList<EquipmentMaterialConsumption>? vaultConsumptions = selected.FromVault
			? [new EquipmentMaterialConsumption(selected.BoxRecord, 1u)]
			: null;

		InventoryUseResult committed = store.EnhanceOnce(
			character.AccountId,
			character.Id,
			key,
			identity,
			target,
			nextState,
			bagConsumptions,
			checked((uint)store.Gold(character.AccountId, character.Id)),
			0u,
			Array.Empty<EquipmentSharedConsumption>(),
			response,
			cooldown: cooldown,
			vaultMaterials: vaultConsumptions,
			vaultInitialCapacity: options?.SelectionStorageCapacity ?? 24)
			?? throw new EquipmentQualityException(EquipmentQualityCn115.ErrorGeneral, "Equipment or kaleido box changed before commit");
		// Another handler may have committed between FindUse and EnhanceOnce.
		if (committed.Replayed) return Replay(character, request, committed);

		return new Outcome(
			committed,
			target.Address,
			selected.FromVault ? null : selected.BoxRecord.Address,
			selected.FromVault,
			selected.BoxRecord.Item,
			oldSeed,
			newSeed,
			nextState,
			remaining == 0 ? null : boxState,
			responseSlot,
			remaining);
	}

	private Outcome Replay(CharacterRecord character, EquipmentQualityCn115.Request request, InventoryUseResult use)
	{
		// Both the old 16-byte and current 9-byte S81 store the actual source at offset 1.
		// Request mode is only a search preference: either mode can fall back to the other source.
		if (use.Response.Length is not (9 or 16) || use.Response[0] != 1)
			throw new InvalidDataException("Invalid stored quality receipt");
		ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(use.Response.AsSpan(1));
		bool vault = slot == ushort.MaxValue;
		ItemAddress? bagAddress = vault ? null : new ItemAddress(0, checked((short)slot));
		var current = store.List(character.AccountId, character.Id);
		var requested = new ItemAddress(request.TargetSpace, request.TargetSlot);
		var target = FindTarget(current, request) ?? current.FirstOrDefault(i => i.Address == requested);
		var box = bagAddress.HasValue ? current.FirstOrDefault(i => i.Address == bagAddress.Value) : null;
		return new Outcome(use, target?.Address ?? requested, bagAddress, vault, request.BoxItem, 0, 0,
			target?.State ?? new byte[212], box?.State, slot, BinaryPrimitives.ReadUInt32LittleEndian(use.Response.AsSpan(3)));
	}

	private static InventoryItemRecord? FindTarget(IReadOnlyList<InventoryItemRecord> owned, EquipmentQualityCn115.Request request)
	{
		InventoryItemRecord? exact = owned.SingleOrDefault((InventoryItemRecord i) =>
			i.Address == new ItemAddress(request.TargetSpace, request.TargetSlot) && i.Item == request.TargetItem);
		if (exact != null)
		{
			return exact;
		}
		if (request.TargetSpace == 0)
		{
			return owned.FirstOrDefault((InventoryItemRecord i) =>
				i.Address.Space is 3 or 7 && i.Address.Slot == request.TargetSlot && i.Item == request.TargetItem);
		}
		return null;
	}

	private (InventoryItemRecord BoxRecord, PvfContentRecord BoxScript, PvfKaleidoBoxRules.BoxRule BoxRule, bool FromVault) SelectBox(
		CharacterRecord character,
		IReadOnlyList<InventoryItemRecord> owned,
		InventoryItemRecord target,
		PvfContentRecord targetScript,
		EquipmentQualityCn115.Request request,
		string? jobToken,
		DateTimeOffset now,
		bool permanentItems)
	{
		if (request.Mode == 0)
		{
			InventoryItemRecord? bagBox = owned.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, request.BoxSlot));
			if (bagBox != null)
			{
				var validated = ValidateBoxCandidate(bagBox, target, targetScript, character, jobToken, now, permanentItems, request.BoxItem, fromVault: false, throwOnMismatch: true)!.Value;
				return (bagBox, validated.Script, validated.Rule, false);
			}
			if (request.UseVault == 0)
			{
				throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInsufficientMaterial, $"Missing kaleido box in bag slot {request.BoxSlot}");
			}
		}

		// Mode == 1 (vault / auto-find) or Mode == 0 with UseVault fallback:
		// Search personal vault (spaces 2, 49) -> account vault (space 12) -> bag (space 0).
		List<(InventoryItemRecord Item, bool FromVault)> candidates = new();
		StorageSnapshot? vault = storage?.Read(character.AccountId, character.Id);
		if (vault != null)
		{
			foreach (InventoryItemRecord item in vault.Items
				.OrderBy(i => i.Address.Space switch { 2 => 1, 49 => 2, 12 => 3, _ => 4 })
				.ThenBy(i => i.Address.Slot))
			{
				int capacity = item.Address.Space switch
				{
					2 => vault.FirstCapacity,
					49 => vault.SecondCapacity,
					12 => vault.AccountCapacity,
					_ => 0
				};
				if (item.Address.Slot >= 0 && item.Address.Slot < capacity)
				{
					candidates.Add((item, true));
				}
			}
		}
		foreach (InventoryItemRecord item in owned.Where(i => i.Address.Space == 0 && i.Address.Slot > 0).OrderBy(i => i.Address.Slot))
		{
			candidates.Add((item, false));
		}

		// Prefer requested BoxItem if specified; otherwise prefer standard kaleido boxes (15 -> 897 -> [kaleido]).
		IEnumerable<(InventoryItemRecord Item, bool FromVault)> ordered = request.BoxItem != 0
			? candidates.Where(c => c.Item.Item == request.BoxItem)
			: candidates.OrderBy(c => c.Item.Item switch { 15u => 0, 897u => 1, _ => 2 }).ThenBy(c => c.FromVault ? 0 : 1);

		EquipmentQualityException? lastRuleFailure = null;
		foreach (var (candidate, fromVault) in ordered)
		{
			try
			{
				var validated = ValidateBoxCandidate(candidate, target, targetScript, character, jobToken, now, permanentItems, request.BoxItem, fromVault, throwOnMismatch: false);
				if (validated != null && (request.BoxItem != 0 || validated.Value.Rule.IsStandard))
				{
					return (candidate, validated.Value.Script, validated.Value.Rule, fromVault);
				}
			}
			catch (EquipmentQualityException ex)
			{
				lastRuleFailure = ex;
			}
		}
		throw lastRuleFailure ?? new EquipmentQualityException(EquipmentQualityCn115.ErrorInsufficientMaterial, "No usable kaleido box found in inventory or vault");
	}

	private (PvfContentRecord Script, PvfKaleidoBoxRules.BoxRule Rule)? ValidateBoxCandidate(
		InventoryItemRecord candidate,
		InventoryItemRecord target,
		PvfContentRecord targetScript,
		CharacterRecord character,
		string? jobToken,
		DateTimeOffset now,
		bool permanentItems,
		uint requiredBoxItem,
		bool fromVault,
		bool throwOnMismatch)
	{
		if ((!fromVault && candidate.Instance == target.Instance) ||
			candidate.Address == target.Address ||
			candidate.State.Length != 212 ||
			candidate.Sockets.Length != 0 ||
			candidate.Auxiliary.Length != 0 ||
			candidate.Fusion is { Length: > 0 } ||
			BinaryPrimitives.ReadUInt32LittleEndian(candidate.State.AsSpan(2)) != candidate.Item ||
			BinaryPrimitives.ReadUInt32LittleEndian(candidate.State.AsSpan(6)) == 0)
		{
			if (throwOnMismatch)
			{
				throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInsufficientMaterial, "Invalid or empty kaleido box item");
			}
			return null;
		}
		if (requiredBoxItem != 0 && candidate.Item != requiredBoxItem)
		{
			if (throwOnMismatch)
			{
				throw new EquipmentQualityException(EquipmentQualityCn115.ErrorGeneral, "Kaleido box item mismatch");
			}
			return null;
		}
		PvfContentRecord? script = stackables.FindStackable(candidate.Item);
		if (script == null)
		{
			if (throwOnMismatch)
			{
				throw new EquipmentQualityException(EquipmentQualityCn115.ErrorGeneral, "Kaleido box definition missing");
			}
			return null;
		}
		PvfStackableInventoryRules.Rule stackRule = PvfStackableInventoryRules.Read(script);
		if (Cn115ItemExpiration.IsExpired(candidate.State, stackRule.ExpirationLocal, now, permanentItems))
		{
			if (throwOnMismatch)
			{
				throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInsufficientMaterial, "Kaleido box is expired");
			}
			return null;
		}
		PvfKaleidoBoxRules.BoxRule? boxRule = PvfKaleidoBoxRules.TryReadBox(script);
		if (boxRule == null)
		{
			if (throwOnMismatch)
			{
				throw new EquipmentQualityException(EquipmentQualityCn115.ErrorGeneral, $"Item {candidate.Item} is not a kaleido box");
			}
			return null;
		}
		PvfKaleidoBoxRules.RequireAllowed(script, boxRule, targetScript, character, jobToken, permanentItems);
		return (script, boxRule);
	}
}
