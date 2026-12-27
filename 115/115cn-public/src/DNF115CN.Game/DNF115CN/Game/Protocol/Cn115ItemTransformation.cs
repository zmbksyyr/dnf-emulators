#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ItemTransformation(
	SqliteInventoryStore store,
	Cn115Inventory inventory,
	Cn115ShopInventory delivery,
	Func<int, int>? random = null,
	TimeProvider? clock = null)
{
	public sealed class FailureException(ushort errorCode, string message) : IOException(message)
	{
		public ushort ErrorCode { get; } = errorCode;
	}

	public sealed record Outcome(
		InventoryUseResult Use,
		uint TicketItemId,
		ItemAddress TargetAddress,
		uint TargetItemId,
		uint OutputItemId,
		uint OutputCount,
		uint BonusItemId,
		bool InPlace,
		bool RequiresRefresh);

	private readonly Func<int, int> rollRandom = random ?? RandomNumberGenerator.GetInt32;

	private readonly TimeProvider time = clock ?? TimeProvider.System;

	public Outcome Transform(CharacterRecord character, string key, byte[] identity)
	{
		ItemTransformationCn115.Request request = ItemTransformationCn115.Parse(identity);
		ItemAddress targetAddress = new ItemAddress(request.TargetSpace, checked((short)request.TargetSlot));
		InventoryUseResult? existing = store.FindUse(character.AccountId, character.Id, key, identity);
		if (existing != null)
		{
			return FromStandardReplay(existing, targetAddress, request.TargetItemId);
		}
		return ExecuteCore(
			character,
			key,
			identity,
			targetAddress,
			expectedTargetItemId: request.TargetItemId,
			ticketSlot: checked((short)request.TicketSlot),
			selectedOutputIndex: request.SelectedOutputIndex,
			chosenItemId: null,
			isChoiceProtocol: false);
	}

	public Outcome TransformChoice(CharacterRecord character, string key, byte[] identity)
	{
		ItemTransformationCn115.ChoiceRequest request = ItemTransformationCn115.ParseChoice(identity);
		ItemAddress targetAddress = new ItemAddress(request.TargetSpace, checked((short)request.TargetSlot));
		InventoryUseResult? existing = store.FindUse(character.AccountId, character.Id, key, identity);
		if (existing != null)
		{
			return FromChoiceReplay(existing, targetAddress, request.ChosenItemId);
		}
		return ExecuteCore(
			character,
			key,
			identity,
			targetAddress,
			expectedTargetItemId: null,
			ticketSlot: checked((short)request.TicketSlot),
			selectedOutputIndex: ItemTransformationCn115.NoSelectionIndex,
			chosenItemId: request.ChosenItemId,
			isChoiceProtocol: true);
	}

	private Outcome ExecuteCore(
		CharacterRecord character,
		string key,
		byte[] identity,
		ItemAddress targetAddress,
		uint? expectedTargetItemId,
		short ticketSlot,
		byte selectedOutputIndex,
		uint? chosenItemId,
		bool isChoiceProtocol)
	{
		DateTimeOffset now = time.GetUtcNow();
		IReadOnlyList<InventoryItemRecord> charItems = store.List(character.AccountId, character.Id);
		IReadOnlyList<InventoryItemRecord> materialItems = inventory.MaterialItems(character);

		ItemAddress ticketAddress = new ItemAddress(0, ticketSlot);
		InventoryItemRecord ticket = charItems.SingleOrDefault((InventoryItemRecord i) => i.Address == ticketAddress)
			?? throw new InvalidDataException($"Missing transformation ticket at slot {ticketSlot}");
		if (ticket.State.Length != 212
			|| BinaryPrimitives.ReadUInt32LittleEndian(ticket.State.AsSpan(2)) != ticket.Item
			|| ticket.Sockets.Length != 0
			|| ticket.Auxiliary.Length != 0
			|| (ticket.Fusion != null && ticket.Fusion.Length > 0))
		{
			throw new InvalidDataException("Invalid transformation ticket state or metadata");
		}
		uint ticketCount = BinaryPrimitives.ReadUInt32LittleEndian(ticket.State.AsSpan(6));
		if (ticketCount == 0)
		{
			throw new InvalidDataException("Transformation ticket stack is empty");
		}

		PvfContentRecord ticketScript = delivery.Stackable(ticket.Item)
			?? throw new InvalidDataException($"Missing transformation ticket PVF item={ticket.Item}");
		PvfItemTransformationRule.Rule rule = PvfItemTransformationRule.Read(ticketScript, inventory.ItemsNeverExpire);
		if (character.Level < rule.MinimumLevel)
		{
			throw new InvalidDataException("Character level below transformation ticket requirement");
		}
		if (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]"))
		{
			string? jobToken = inventory.JobToken(character);
			if (jobToken == null || !rule.Jobs.Contains(jobToken))
			{
				throw new InvalidDataException("Character job cannot use this transformation ticket");
			}
		}
		if (Cn115ItemExpiration.IsExpired(ticket.State, rule.ExpirationLocal, now, inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Transformation ticket has expired");
		}
		if (!rule.AllowsTownUse())
		{
			throw new InvalidDataException("Transformation ticket cannot be used in town");
		}

		InventoryItemRecord target = charItems.SingleOrDefault((InventoryItemRecord i) => i.Address == targetAddress)
			?? throw new InvalidDataException($"Missing transformation target at ({targetAddress.Space},{targetAddress.Slot})");
		if (target.Instance == ticket.Instance)
		{
			throw new InvalidDataException("Transformation ticket cannot target itself");
		}
		if (expectedTargetItemId.HasValue && target.Item != expectedTargetItemId.Value)
		{
			throw new InvalidDataException($"Transformation target item mismatch expected={expectedTargetItemId.Value} actual={target.Item}");
		}
		if (target.State.Length != 212
			|| BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(2)) != target.Item
			|| target.State[109] != 0
			|| Cn110InventorySortLocks.Locked(target.State))
		{
			throw new InvalidDataException("Transformation target is locked or has invalid state");
		}

		PvfEquipmentRules.Rule? targetEquipRule = inventory.Rule(target.Item);
		bool targetIsEquip = targetEquipRule != null;
		if (targetIsEquip)
		{
			if (Cn115ItemExpiration.IsExpired(target.State, null, now, inventory.ItemsNeverExpire))
			{
				throw new InvalidDataException("Transformation target equipment has expired");
			}
			if (rule.HasRestriction("[default]"))
			{
				if (target.Fusion != null && target.Fusion.Length > 0)
				{
					throw new InvalidDataException("Fused equipment cannot be used with this transformation book");
				}
				EquipmentEnhancementCn115.State enh = EquipmentEnhancementCn115.Read(target.State);
				byte forge = EquipmentForgingCn115.Read(target.State);
				if (enh.Reinforcement != 0 || enh.AmplifyType != 0 || enh.Card != 0 || forge != 0)
				{
					throw new InvalidDataException("Enhanced or enchanted equipment cannot be used with this transformation book");
				}
			}
		}
		else
		{
			PvfContentRecord targetScript = delivery.Stackable(target.Item)
				?? throw new InvalidDataException($"Missing transformation target stackable PVF item={target.Item}");
			PvfStackableInventoryRules.Rule targetStackRule = PvfStackableInventoryRules.Read(targetScript);
			if (target.Sockets.Length != 0
				|| target.Auxiliary.Length != 0
				|| (target.Fusion != null && target.Fusion.Length > 0)
				|| BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(6)) == 0
				|| Cn115ItemExpiration.IsExpired(target.State, targetStackRule.ExpirationLocal, now, inventory.ItemsNeverExpire))
			{
				throw new InvalidDataException("Transformation target stackable is empty, expired or has invalid metadata");
			}
		}

		(uint outputItemId, uint outputCount, uint bonusItemId) = ResolveOutput(
			rule,
			target.Item,
			selectedOutputIndex,
			chosenItemId,
			isChoiceProtocol);

		PvfEquipmentRules.Rule? outputEquipRule = inventory.Rule(outputItemId);
		bool outputIsEquip = outputEquipRule != null;

		uint goldBefore = checked((uint)store.Gold(character.AccountId, character.Id));
		uint goldCost = 0;
		Dictionary<uint, uint> extraMaterialCosts = new Dictionary<uint, uint>();
		checked
		{
			foreach (PvfItemTransformationRule.MaterialCost cost in rule.UseMaterials)
			{
				if (cost.Count == 0)
				{
					continue;
				}
				if (cost.ItemId == 0)
				{
					goldCost += cost.Count;
				}
				else
				{
					extraMaterialCosts[cost.ItemId] = extraMaterialCosts.GetValueOrDefault(cost.ItemId) + cost.Count;
				}
			}
		}
		if (goldCost > goldBefore)
		{
			throw new InvalidDataException($"Insufficient gold for transformation required={goldCost} available={goldBefore}");
		}

		InventoryUseCooldown? cooldown = null;
		if (rule.CooldownMilliseconds > 0)
		{
			long nowMs = now.ToUnixTimeMilliseconds();
			string cooldownKey = rule.CooldownGroup.HasValue
				? $"group:{rule.CooldownGroup.Value}"
				: $"item:{ticket.Item}";
			cooldown = new InventoryUseCooldown(cooldownKey, nowMs, checked(nowMs + rule.CooldownMilliseconds));
		}

		bool canTransformInPlace = targetIsEquip
			&& outputIsEquip
			&& outputCount == 1
			&& bonusItemId == 0
			&& inventory.Shape(target.Item) == inventory.Shape(outputItemId);

		if (canTransformInPlace)
		{
			return CommitInPlace(
				character,
				key,
				identity,
				rule,
				ticket,
				target,
				outputItemId,
				materialItems,
				goldBefore,
				goldCost,
				extraMaterialCosts,
				cooldown,
				now,
				isChoiceProtocol);
		}

		return CommitDeliverNew(
			character,
			key,
			identity,
			rule,
			ticket,
			target,
			targetIsEquip,
			outputItemId,
			outputCount,
			bonusItemId,
			charItems,
			materialItems,
			goldBefore,
			goldCost,
			extraMaterialCosts,
			cooldown,
			now,
			isChoiceProtocol);
	}

	private (uint OutputItemId, uint OutputCount, uint BonusItemId) ResolveOutput(
		PvfItemTransformationRule.Rule rule,
		uint targetItemId,
		byte selectedOutputIndex,
		uint? chosenItemId,
		bool isChoiceProtocol)
	{
		if (isChoiceProtocol)
		{
			uint chosen = chosenItemId ?? throw new InvalidDataException("Missing chosen output item");
			if (rule.Kind == PvfItemTransformationRule.TransformationKind.Choice)
			{
				if (!rule.ChoiceInputs.Contains(targetItemId))
				{
					throw new InvalidDataException($"Target item={targetItemId} is not eligible for choice ticket={rule.TicketItemId}");
				}
				if (!rule.ChoiceOutputs.Contains(chosen))
				{
					throw new InvalidDataException($"Chosen item={chosen} is not allowed by choice ticket={rule.TicketItemId}");
				}
			}
			else if (rule.Kind == PvfItemTransformationRule.TransformationKind.Selection)
			{
				PvfItemTransformationRule.Group group = rule.FindGroupForInput(targetItemId)
					?? throw new InvalidDataException($"Target item={targetItemId} is not eligible for selection ticket={rule.TicketItemId}");
				if (!group.SelectionOutputs.Contains(chosen))
				{
					throw new InvalidDataException($"Chosen item={chosen} is not in selection outputs for ticket={rule.TicketItemId}");
				}
			}
			else
			{
				throw new InvalidDataException($"Ticket={rule.TicketItemId} does not support C1962 choice transformation");
			}
			string? reject = delivery.Reject(chosen);
			if (reject != null)
			{
				throw new InvalidDataException($"Transformation output item={chosen} is not deliverable: {reject}");
			}
			return (chosen, 1u, 0u);
		}

		if (rule.Kind == PvfItemTransformationRule.TransformationKind.Choice)
		{
			throw new InvalidDataException($"Choice ticket={rule.TicketItemId} requires C1962");
		}

		PvfItemTransformationRule.Group matchedGroup = rule.FindGroupForInput(targetItemId)
			?? throw new InvalidDataException($"Target item={targetItemId} is not eligible for ticket={rule.TicketItemId}");

		uint outputItemId;
		uint outputCount = 1u;
		uint bonusItemId = 0u;

		switch (rule.Kind)
		{
		case PvfItemTransformationRule.TransformationKind.Selection:
		{
			if (selectedOutputIndex == ItemTransformationCn115.NoSelectionIndex
				|| selectedOutputIndex >= matchedGroup.SelectionOutputs.Count)
			{
				throw new InvalidDataException($"Invalid selection output index={selectedOutputIndex} for ticket={rule.TicketItemId}");
			}
			outputItemId = matchedGroup.SelectionOutputs[selectedOutputIndex];
			string? reject = delivery.Reject(outputItemId);
			if (reject != null)
			{
				throw new InvalidDataException($"Selection output item={outputItemId} is not deliverable: {reject}");
			}
			break;
		}
		case PvfItemTransformationRule.TransformationKind.DifferentMapping:
		{
			if (!matchedGroup.DifferentOutputs.TryGetValue(targetItemId, out outputItemId))
			{
				throw new InvalidDataException($"Target item={targetItemId} has no different-output mapping in ticket={rule.TicketItemId}");
			}
			string? reject = delivery.Reject(outputItemId);
			if (reject != null)
			{
				throw new InvalidDataException($"Mapped output item={outputItemId} is not deliverable: {reject}");
			}
			break;
		}
		case PvfItemTransformationRule.TransformationKind.Random:
		{
			IEnumerable<PvfItemTransformationRule.OutputEntry> candidates = matchedGroup.WeightedOutputs
				.Where((PvfItemTransformationRule.OutputEntry e) => e.ItemId != 0 && e.Count > 0 && e.Weight > 0 && delivery.Reject(e.ItemId) == null);
			if (rule.ExceptInputItem)
			{
				candidates = candidates.Where((PvfItemTransformationRule.OutputEntry e) => e.ItemId != targetItemId);
			}
			PvfItemTransformationRule.OutputEntry[] pool = candidates.ToArray();
			if (pool.Length == 0)
			{
				throw new InvalidDataException($"Ticket={rule.TicketItemId} has no deliverable outputs for target={targetItemId}");
			}
			PvfItemTransformationRule.OutputEntry rolled = PickWeighted(pool);
			outputItemId = rolled.ItemId;
			outputCount = rolled.Count;

			if (rule.Hidden != null && delivery.Reject(rule.Hidden.ItemId) == null)
			{
				int roll = rollRandom(1000000);
				if (roll < 0 || roll >= 1000000)
				{
					throw new InvalidDataException("Invalid transformation hidden-item roll");
				}
				if (roll < rule.Hidden.Rate)
				{
					bonusItemId = rule.Hidden.ItemId;
				}
			}
			break;
		}
		default:
			throw new InvalidDataException("Unsupported item transformation mode");
		}

		return (outputItemId, outputCount, bonusItemId);
	}

	private Outcome CommitInPlace(
		CharacterRecord character,
		string key,
		byte[] identity,
		PvfItemTransformationRule.Rule rule,
		InventoryItemRecord ticket,
		InventoryItemRecord target,
		uint outputItemId,
		IReadOnlyList<InventoryItemRecord> materialItems,
		uint goldBefore,
		uint goldCost,
		Dictionary<uint, uint> extraMaterialCosts,
		InventoryUseCooldown? cooldown,
		DateTimeOffset now,
		bool isChoiceProtocol)
	{
		TownEquipmentCn115.Shape shape = inventory.Shape(outputItemId);
		byte[] nextState;
		byte[]? replacementFusion = null;
		byte[]? replacementAuxiliary = null;
		bool recreateCreatureRow = false;

		switch (shape)
		{
		case TownEquipmentCn115.Shape.Avatar:
		{
			bool outputIsClone = inventory.IsClone(outputItemId);
			IReadOnlyDictionary<long, long> links = store.AppearanceLinks(character.AccountId, character.Id);
			if ((outputIsClone && links.Values.Contains(target.Instance))
				|| (!outputIsClone && links.ContainsKey(target.Instance)))
			{
				throw new InvalidDataException("Avatar is linked as an active clone appearance");
			}
			ushort rawOption = BinaryPrimitives.ReadUInt16LittleEndian(target.State.AsSpan(11));
			byte resolvedOption;
			if (rawOption <= byte.MaxValue)
			{
				try
				{
					inventory.NewAvatarState(outputItemId, (byte)rawOption);
					resolvedOption = (byte)rawOption;
				}
				catch (InvalidDataException)
				{
					byte[] fallback = inventory.NewAvatarState(outputItemId, null);
					resolvedOption = checked((byte)BinaryPrimitives.ReadUInt16LittleEndian(fallback.AsSpan(11)));
				}
			}
			else
			{
				byte[] fallback = inventory.NewAvatarState(outputItemId, null);
				resolvedOption = checked((byte)BinaryPrimitives.ReadUInt16LittleEndian(fallback.AsSpan(11)));
			}

			nextState = target.State.ToArray();
			BinaryPrimitives.WriteInt16LittleEndian(nextState, target.Address.Slot);
			BinaryPrimitives.WriteUInt32LittleEndian(nextState.AsSpan(2), outputItemId);
			BinaryPrimitives.WriteUInt16LittleEndian(nextState.AsSpan(11), resolvedOption);
			Cn115ItemExpiration.Clear(nextState);
			if (outputIsClone && target.Auxiliary.Length != 0)
			{
				replacementAuxiliary = Array.Empty<byte>();
			}
			InventoryItemRecord candidate = target with
			{
				Item = outputItemId,
				State = nextState,
				Auxiliary = replacementAuxiliary ?? target.Auxiliary
			};
			if (!inventory.CanPlace(character, candidate, target.Address))
			{
				throw new InvalidDataException("Transformed avatar cannot occupy the current slot");
			}
			break;
		}
		case TownEquipmentCn115.Shape.Creature:
		{
			if (target.Fusion != null && target.Fusion.Length > 0)
			{
				throw new InvalidDataException("Creature cannot carry fusion state");
			}
			uint quality = BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(6));
			EquipmentEnhancementCn115.State oldEnh = EquipmentEnhancementCn115.Read(target.State);
			nextState = inventory.NewItemState(outputItemId, quality);
			BinaryPrimitives.WriteInt16LittleEndian(nextState, target.Address.Slot);
			// Preserve creature bead/enchant (Card/CardLevel) across evolution and skill-change tickets.
			if (oldEnh.Card != 0 || oldEnh.CardLevel != 0)
			{
				EquipmentEnhancementCn115.State baseEnh = EquipmentEnhancementCn115.Read(nextState);
				nextState = EquipmentEnhancementCn115.Apply(nextState, baseEnh with
				{
					Card = oldEnh.Card,
					CardLevel = oldEnh.CardLevel
				});
			}
			nextState[13] = target.State[13];
			InventoryItemRecord candidate = new InventoryItemRecord(
				0,
				outputItemId,
				target.Address,
				nextState,
				Array.Empty<byte>(),
				Array.Empty<byte>());
			if (!inventory.CanPlace(character, candidate, target.Address))
			{
				throw new InvalidDataException("Transformed creature cannot occupy the current slot");
			}
			// SqliteCreatureStore.Ensure enforces item_creature.item_id == character_item.item_id per instance_id.
			// When the template ID changes, replace with a fresh row in the exact same slot to mint a new instance_id.
			recreateCreatureRow = outputItemId != target.Item;
			break;
		}
		default:
		{
			uint quality = BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(6));
			nextState = inventory.NewItemState(outputItemId, quality);
			BinaryPrimitives.WriteInt16LittleEndian(nextState, target.Address.Slot);

			EquipmentEnhancementCn115.State oldEnh = EquipmentEnhancementCn115.Read(target.State);
			byte oldForge = EquipmentForgingCn115.Read(target.State);
			nextState = EquipmentForgingCn115.Apply(EquipmentEnhancementCn115.Apply(nextState, oldEnh), oldForge);
			if (target.State[60] <= 2)
			{
				target.State.AsSpan(60, 9).CopyTo(nextState.AsSpan(60));
			}
			target.State.AsSpan(121, 2).CopyTo(nextState.AsSpan(121));
			target.State.AsSpan(175, 10).CopyTo(nextState.AsSpan(175));
			nextState[13] = target.State[13];

			InventoryItemRecord? attachedStone = Cn115EquipmentFusion.Attached(target);
			if (attachedStone != null)
			{
				Cn115EquipmentFusion.RequireCompatible(inventory, target with { Item = outputItemId, State = nextState }, attachedStone);
				nextState = EquipmentFusionCn115.WithStone(nextState, attachedStone.Item);
				replacementFusion = target.Fusion;
			}
			InventoryItemRecord candidate = target with
			{
				Item = outputItemId,
				State = nextState,
				Fusion = replacementFusion ?? target.Fusion
			};
			if (!inventory.CanPlace(character, candidate, target.Address))
			{
				throw new InvalidDataException("Transformed equipment cannot occupy the current slot");
			}
			break;
		}
		}

		(List<EquipmentMaterialConsumption> materials, List<EquipmentSharedConsumption> shared) =
			CollectInPlaceMaterialCosts(character, rule, ticket, target, materialItems, extraMaterialCosts, now);

		byte[] response = isChoiceProtocol
			? ItemTransformationCn115.ChoiceSuccess(target.Address.Space, checked((ushort)target.Address.Slot))
			: ItemTransformationCn115.SuccessInPlace(target.Address.Space, checked((ushort)target.Address.Slot), tradeFlag: 0);

		InventoryUseResult committed;
		if (recreateCreatureRow)
		{
			CashShopDelivery recreated = new CashShopDelivery(
				outputItemId,
				target.Address,
				nextState,
				Array.Empty<byte>(),
				Array.Empty<byte>());
			committed = store.EnhanceOnce(
				character.AccountId,
				character.Id,
				key,
				identity,
				target: target,
				replacement: null,
				materials: materials,
				expectedGold: goldBefore,
				goldCost: goldCost,
				shared: shared,
				response: response,
				replacementItem: null,
				cooldown: cooldown,
				deliveries: [recreated])
				?? throw new InvalidDataException("Creature, ticket or cooldown changed before commit");
		}
		else
		{
			committed = store.EnhanceOnce(
				character.AccountId,
				character.Id,
				key,
				identity,
				target: target,
				replacement: nextState,
				materials: materials,
				expectedGold: goldBefore,
				goldCost: goldCost,
				shared: shared,
				response: response,
				replacementItem: outputItemId,
				cooldown: cooldown,
				replacementFusion: replacementFusion,
				replacementAuxiliary: replacementAuxiliary)
				?? throw new InvalidDataException("Equipment, ticket or cooldown changed before commit");
		}

		bool requiresRefresh = target.Address.Space is 1 or 3 or 7;
		return new Outcome(
			committed,
			ticket.Item,
			target.Address,
			target.Item,
			outputItemId,
			1u,
			0u,
			InPlace: true,
			RequiresRefresh: requiresRefresh);
	}

	private Outcome CommitDeliverNew(
		CharacterRecord character,
		string key,
		byte[] identity,
		PvfItemTransformationRule.Rule rule,
		InventoryItemRecord ticket,
		InventoryItemRecord target,
		bool targetIsEquip,
		uint outputItemId,
		uint outputCount,
		uint bonusItemId,
		IReadOnlyList<InventoryItemRecord> charItems,
		IReadOnlyList<InventoryItemRecord> materialItems,
		uint goldBefore,
		uint goldCost,
		Dictionary<uint, uint> extraMaterialCosts,
		InventoryUseCooldown? cooldown,
		DateTimeOffset now,
		bool isChoiceProtocol)
	{
		if (targetIsEquip && target.Fusion != null && target.Fusion.Length > 0)
		{
			throw new InvalidDataException("Fused equipment cannot be converted into another item category");
		}
		if (targetIsEquip && inventory.Shape(target.Item) == TownEquipmentCn115.Shape.Avatar)
		{
			IReadOnlyDictionary<long, long> links = store.AppearanceLinks(character.AccountId, character.Id);
			if (links.ContainsKey(target.Instance) || links.Values.Contains(target.Instance))
			{
				throw new InvalidDataException("Avatar is linked as an active clone appearance");
			}
		}

		Dictionary<(byte SpaceGroup, long Instance), (InventoryItemRecord Before, byte[]? After)> mutations =
			new Dictionary<(byte SpaceGroup, long Instance), (InventoryItemRecord Before, byte[]? After)>();

		// 1. Ticket consumption (skip for [unlimited waste]).
		if (rule.ConsumeTicket)
		{
			uint ticketCount = BinaryPrimitives.ReadUInt32LittleEndian(ticket.State.AsSpan(6));
			byte[]? ticketAfter = null;
			if (ticketCount > 1)
			{
				ticketAfter = ticket.State.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(ticketAfter.AsSpan(6), ticketCount - 1);
			}
			mutations.Add(RowKey(ticket), (ticket, ticketAfter));
		}

		// 2. Target consumption (destroy equipment or decrement stackable by 1).
		if (targetIsEquip)
		{
			mutations.Add(RowKey(target), (target, null));
		}
		else
		{
			uint targetCount = BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(6));
			byte[]? targetAfter = null;
			if (targetCount > 1)
			{
				targetAfter = target.State.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(targetAfter.AsSpan(6), targetCount - 1);
			}
			mutations.Add(RowKey(target), (target, targetAfter));
		}

		// 3. Extra [need material items] (shared + bag/account-common stackables).
		List<EquipmentSharedConsumption> sharedConsumptions = new List<EquipmentSharedConsumption>();
		IReadOnlyDictionary<uint, uint>? sharedBalance = extraMaterialCosts.Keys.Any(SqliteAccountMaterialStore.Contains)
			? store.SharedMaterials(character.AccountId)
			: null;

		foreach (KeyValuePair<uint, uint> cost in extraMaterialCosts)
		{
			uint matItemId = cost.Key;
			uint matCount = cost.Value;
			if (matCount == 0)
			{
				continue;
			}
			if (SqliteAccountMaterialStore.Contains(matItemId))
			{
				uint have = sharedBalance?.GetValueOrDefault(matItemId) ?? 0u;
				if (have < matCount)
				{
					throw new InvalidDataException($"Insufficient shared transformation material item={matItemId} required={matCount} available={have}");
				}
				sharedConsumptions.Add(new EquipmentSharedConsumption(matItemId, have, matCount));
				continue;
			}
			PvfContentRecord matScript = delivery.Stackable(matItemId)
				?? throw new InvalidDataException($"Missing transformation material PVF item={matItemId}");
			PvfStackableInventoryRules.Rule matRule = PvfStackableInventoryRules.Read(matScript);
			uint remainingNeeded = matCount;
			foreach (InventoryItemRecord candidate in from i in materialItems
				where i.Item == matItemId && Cn115MaterialInventory.CanConsume(i, matRule)
				orderby i.Address.Space == 0 ? 0 : 1, i.Address.Slot
				select i)
			{
				if (candidate.State.Length != 212
					|| candidate.Sockets.Length != 0
					|| candidate.Auxiliary.Length != 0
					|| (candidate.Fusion != null && candidate.Fusion.Length > 0)
					|| BinaryPrimitives.ReadUInt32LittleEndian(candidate.State.AsSpan(2)) != matItemId
					|| Cn115ItemExpiration.IsExpired(candidate.State, matRule.ExpirationLocal, now, inventory.ItemsNeverExpire))
				{
					continue;
				}
				(byte SpaceGroup, long Instance) candidateKey = RowKey(candidate);
				byte[] currentState;
				InventoryItemRecord originalRow;
				if (mutations.TryGetValue(candidateKey, out (InventoryItemRecord Before, byte[]? After) prior))
				{
					if (prior.After == null)
					{
						continue;
					}
					originalRow = prior.Before;
					currentState = prior.After;
				}
				else
				{
					originalRow = candidate;
					currentState = candidate.State;
				}
				uint available = BinaryPrimitives.ReadUInt32LittleEndian(currentState.AsSpan(6));
				if (available == 0)
				{
					continue;
				}
				uint take = Math.Min(remainingNeeded, available);
				byte[]? nextAfter = null;
				if (available > take)
				{
					nextAfter = currentState.ToArray();
					BinaryPrimitives.WriteUInt32LittleEndian(nextAfter.AsSpan(6), available - take);
				}
				mutations[candidateKey] = (originalRow, nextAfter);
				remainingNeeded -= take;
				if (remainingNeeded == 0)
				{
					break;
				}
			}
			if (remainingNeeded != 0)
			{
				throw new InvalidDataException($"Insufficient carried transformation material item={matItemId} missing={remainingNeeded}");
			}
		}

		// 4. Plan reward deliveries against post-consumption character inventory.
		InventoryItemRecord[] afterCosts = charItems
			.Where((InventoryItemRecord i) => !SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space))
			.Select((InventoryItemRecord i) =>
			{
				if (!mutations.TryGetValue(RowKey(i), out (InventoryItemRecord Before, byte[]? After) m))
				{
					return i;
				}
				return m.After != null ? i with { State = m.After } : null;
			})
			.OfType<InventoryItemRecord>()
			.ToArray();

		List<(uint Item, uint Count)> rewards = new List<(uint, uint)>(2)
		{
			(outputItemId, outputCount)
		};
		if (bonusItemId != 0)
		{
			rewards.Add((bonusItemId, 1u));
		}

		Cn115StackGrantPlanner.Plan plan = delivery.Plan(
			afterCosts,
			rewards,
			avatarLastSlot: inventory.AvatarLastSlot(character))
			?? throw new FailureException(ItemTransformationCn115.FailureInventoryFull, "Insufficient inventory room for transformation result");

		foreach (InventoryStackUpdate update in plan.Updates)
		{
			(byte SpaceGroup, long Instance) updateKey = RowKey(update.Before);
			if (mutations.TryGetValue(updateKey, out (InventoryItemRecord Before, byte[]? After) prior))
			{
				mutations[updateKey] = (prior.Before, update.After);
			}
			else
			{
				mutations.Add(updateKey, (update.Before, update.After));
			}
		}

		EquipmentReplacement[] finalReplacements = mutations.Values
			.Select(((InventoryItemRecord Before, byte[]? After) m) => new EquipmentReplacement(m.Before, m.After))
			.ToArray();

		ItemAddress deliveredAddress = FindDeliveredAddress(plan, outputItemId);
		byte[] response = isChoiceProtocol
			? ItemTransformationCn115.ChoiceSuccess(deliveredAddress.Space, checked((ushort)deliveredAddress.Slot))
			: ItemTransformationCn115.SuccessSpecial(outputItemId, param2: bonusItemId, specialResult: 1);

		InventoryUseResult committed = store.EnhanceOnce(
			character.AccountId,
			character.Id,
			key,
			identity,
			target: null,
			replacement: null,
			materials: Array.Empty<EquipmentMaterialConsumption>(),
			expectedGold: goldBefore,
			goldCost: goldCost,
			shared: sharedConsumptions,
			response: response,
			cooldown: cooldown,
			deliveries: plan.NewItems,
			replacements: finalReplacements)
			?? throw new InvalidDataException("Inventory, gold or cooldown changed before transformation commit");

		bool requiresRefresh = target.Address.Space is 1 or 3 or 7
			|| deliveredAddress.Space is 1 or 3 or 7;

		return new Outcome(
			committed,
			ticket.Item,
			target.Address,
			target.Item,
			outputItemId,
			outputCount,
			bonusItemId,
			InPlace: false,
			RequiresRefresh: requiresRefresh);
	}

	private (List<EquipmentMaterialConsumption> Materials, List<EquipmentSharedConsumption> Shared) CollectInPlaceMaterialCosts(
		CharacterRecord character,
		PvfItemTransformationRule.Rule rule,
		InventoryItemRecord ticket,
		InventoryItemRecord target,
		IReadOnlyList<InventoryItemRecord> materialItems,
		Dictionary<uint, uint> extraMaterialCosts,
		DateTimeOffset now)
	{
		Dictionary<(byte SpaceGroup, long Instance), (InventoryItemRecord Row, uint Count)> bagConsumptions =
			new Dictionary<(byte SpaceGroup, long Instance), (InventoryItemRecord Row, uint Count)>();

		if (rule.ConsumeTicket)
		{
			bagConsumptions.Add(RowKey(ticket), (ticket, 1u));
		}

		List<EquipmentSharedConsumption> sharedConsumptions = new List<EquipmentSharedConsumption>();
		IReadOnlyDictionary<uint, uint>? sharedBalance = extraMaterialCosts.Keys.Any(SqliteAccountMaterialStore.Contains)
			? store.SharedMaterials(character.AccountId)
			: null;
		(byte SpaceGroup, long Instance) targetKey = RowKey(target);

		foreach (KeyValuePair<uint, uint> cost in extraMaterialCosts)
		{
			uint matItemId = cost.Key;
			uint matCount = cost.Value;
			if (matCount == 0)
			{
				continue;
			}
			if (SqliteAccountMaterialStore.Contains(matItemId))
			{
				uint have = sharedBalance?.GetValueOrDefault(matItemId) ?? 0u;
				if (have < matCount)
				{
					throw new InvalidDataException($"Insufficient shared transformation material item={matItemId}");
				}
				sharedConsumptions.Add(new EquipmentSharedConsumption(matItemId, have, matCount));
				continue;
			}
			PvfContentRecord matScript = delivery.Stackable(matItemId)
				?? throw new InvalidDataException($"Missing transformation material PVF item={matItemId}");
			PvfStackableInventoryRules.Rule matRule = PvfStackableInventoryRules.Read(matScript);
			uint remainingNeeded = matCount;
			foreach (InventoryItemRecord candidate in from i in materialItems
				where i.Item == matItemId && Cn115MaterialInventory.CanConsume(i, matRule)
				orderby i.Address.Space == 0 ? 0 : 1, i.Address.Slot
				select i)
			{
				(byte SpaceGroup, long Instance) candidateKey = RowKey(candidate);
				if (candidateKey == targetKey
					|| candidate.State.Length != 212
					|| candidate.Sockets.Length != 0
					|| candidate.Auxiliary.Length != 0
					|| (candidate.Fusion != null && candidate.Fusion.Length > 0)
					|| BinaryPrimitives.ReadUInt32LittleEndian(candidate.State.AsSpan(2)) != matItemId
					|| Cn115ItemExpiration.IsExpired(candidate.State, matRule.ExpirationLocal, now, inventory.ItemsNeverExpire))
				{
					continue;
				}
				uint total = BinaryPrimitives.ReadUInt32LittleEndian(candidate.State.AsSpan(6));
				uint alreadyTaken = bagConsumptions.TryGetValue(candidateKey, out (InventoryItemRecord Row, uint Count) prior)
					? prior.Count
					: 0u;
				if (total <= alreadyTaken)
				{
					continue;
				}
				uint take = Math.Min(remainingNeeded, total - alreadyTaken);
				bagConsumptions[candidateKey] = (candidate, checked(alreadyTaken + take));
				remainingNeeded -= take;
				if (remainingNeeded == 0)
				{
					break;
				}
			}
			if (remainingNeeded != 0)
			{
				throw new InvalidDataException($"Insufficient carried transformation material item={matItemId}");
			}
		}

		List<EquipmentMaterialConsumption> materials = bagConsumptions.Values
			.Select(((InventoryItemRecord Row, uint Count) c) => new EquipmentMaterialConsumption(c.Row, c.Count))
			.ToList();
		return (materials, sharedConsumptions);
	}

	private PvfItemTransformationRule.OutputEntry PickWeighted(PvfItemTransformationRule.OutputEntry[] pool)
	{
		if (pool.Length == 1)
		{
			return pool[0];
		}
		long totalWeight = 0;
		foreach (PvfItemTransformationRule.OutputEntry entry in pool)
		{
			totalWeight = checked(totalWeight + entry.Weight);
		}
		if (totalWeight <= 0 || totalWeight > int.MaxValue)
		{
			throw new InvalidDataException("Invalid transformation output weight sum");
		}
		int roll = rollRandom((int)totalWeight);
		if (roll < 0 || roll >= totalWeight)
		{
			throw new InvalidDataException("Invalid transformation output roll");
		}
		long cumulative = 0;
		foreach (PvfItemTransformationRule.OutputEntry entry in pool)
		{
			cumulative += entry.Weight;
			if (roll < cumulative)
			{
				return entry;
			}
		}
		return pool[^1];
	}

	private static ItemAddress FindDeliveredAddress(Cn115StackGrantPlanner.Plan plan, uint itemId)
	{
		CashShopDelivery? created = plan.NewItems.FirstOrDefault((CashShopDelivery d) => d.Item == itemId);
		if (created != null)
		{
			return created.Address;
		}
		InventoryStackUpdate? updated = plan.Updates.FirstOrDefault((InventoryStackUpdate u) => u.Before.Item == itemId);
		if (updated != null)
		{
			return updated.Before.Address;
		}
		throw new InvalidDataException($"Allocated destination not found for transformation output item={itemId}");
	}

	private static (byte SpaceGroup, long Instance) RowKey(InventoryItemRecord item)
	{
		return (SqliteAccountCommonItemStore.IsAccountSpace(item.Address.Space) ? item.Address.Space : (byte)0, item.Instance);
	}

	private static Outcome FromStandardReplay(InventoryUseResult replay, ItemAddress targetAddress, uint targetItemId)
	{
		byte[] response = replay.Response;
		if (response.Length >= 10 && response[0] == 1)
		{
			bool inPlace = response[1] == 0;
			uint outputItemId = inPlace ? 0u : BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(2));
			uint bonusItemId = inPlace ? 0u : BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(6));
			return new Outcome(
				replay,
				0u,
				targetAddress,
				targetItemId,
				outputItemId,
				1u,
				bonusItemId,
				inPlace,
				RequiresRefresh: targetAddress.Space is 1 or 3 or 7);
		}
		return new Outcome(replay, 0u, targetAddress, targetItemId, 0u, 0u, 0u, InPlace: false, RequiresRefresh: false);
	}

	private static Outcome FromChoiceReplay(InventoryUseResult replay, ItemAddress targetAddress, uint chosenItemId)
	{
		byte[] response = replay.Response;
		bool ok = response.Length >= 8 && response[0] == 1;
		return new Outcome(
			replay,
			0u,
			targetAddress,
			0u,
			ok ? chosenItemId : 0u,
			ok ? 1u : 0u,
			0u,
			InPlace: true,
			RequiresRefresh: ok);
	}
}
