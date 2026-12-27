using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115LimitCube(
	SqliteInventoryStore store,
	Cn115Inventory inventory,
	Cn115ShopInventory delivery,
	Func<int, int>? random = null,
	TimeProvider? time = null)
{
	public sealed class FailureException(ushort errorCode, string message) : IOException(message)
	{
		public ushort ErrorCode { get; } = errorCode;
	}

	public sealed record Result(
		InventoryUseResult UseResult,
		uint CubeItemId,
		uint InputItemId,
		uint ResultItemId,
		ushort ResultSlot,
		int ResultCount,
		bool IsJackpot,
		uint BonusItemId,
		ushort BonusSlot,
		int BonusCount,
		bool UsedSharedMaterial);

	private readonly Func<int, int> rollRandom = random ?? RandomNumberGenerator.GetInt32;

	private readonly TimeProvider clock = time ?? TimeProvider.System;

	public Result Use(CharacterRecord character, string key, byte[] identity)
	{
		LimitCubeCn115.Request request = LimitCubeCn115.Parse(identity);
		InventoryUseResult? existing = store.FindUse(character.AccountId, character.Id, key, identity);
		if (existing != null)
		{
			return FromReplay(existing, request.InputItemId);
		}
		if (request.CubeSlot < 2 || request.InputSlot < 2)
		{
			throw new InvalidDataException("Limited cube and input slots must be valid inventory slots");
		}
		IReadOnlyDictionary<uint, uint> sharedBalance = store.SharedMaterials(character.AccountId);
		IReadOnlyList<InventoryItemRecord> items = inventory.MaterialItems(character);
		InventoryItemRecord cube = items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, checked((short)request.CubeSlot)))
			?? throw new InvalidDataException("Limited cube source slot is empty");
		if (cube.State.Length != 212
			|| BinaryPrimitives.ReadUInt32LittleEndian(cube.State.AsSpan(2)) != cube.Item
			|| cube.Sockets.Length != 0
			|| cube.Auxiliary.Length != 0
			|| (cube.Fusion != null && cube.Fusion.Length > 0))
		{
			throw new InvalidDataException("Limited cube item identity or metadata mismatch");
		}
		uint cubeCount = BinaryPrimitives.ReadUInt32LittleEndian(cube.State.AsSpan(6));
		if (cubeCount == 0)
		{
			throw new InvalidDataException("Limited cube stack is empty");
		}
		InventoryItemRecord input = items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, checked((short)request.InputSlot)))
			?? throw new InvalidDataException("Limited cube input slot is empty");
		if (input.Instance == cube.Instance
			|| input.Item != request.InputItemId
			|| input.State.Length != 212
			|| BinaryPrimitives.ReadUInt32LittleEndian(input.State.AsSpan(2)) != input.Item
			|| Cn110InventorySortLocks.Locked(input.State)
			|| input.State[109] != 0
			|| (input.Fusion != null && input.Fusion.Length > 0))
		{
			throw new InvalidDataException("Limited cube input item is locked, fused or invalid");
		}
		DateTimeOffset now = clock.GetUtcNow();
		PvfContentRecord cubeScript = delivery.Stackable(cube.Item) ?? throw new InvalidDataException("Limited cube PVF missing");
		PvfLimitCubeRule.Rule rule = PvfLimitCubeRule.Read(cubeScript, inventory.ItemsNeverExpire);
		if (character.Level < rule.MinimumLevel)
		{
			throw new InvalidDataException("Character level below limited cube requirement");
		}
		if (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]"))
		{
			string? jobToken = inventory.JobToken(character);
			if (jobToken == null || !rule.Jobs.Contains(jobToken))
			{
				throw new InvalidDataException("Character job cannot use this limited cube");
			}
		}
		if (!rule.UsableExpired && Cn115ItemExpiration.IsExpired(cube.State, rule.ExpirationLocal, now, inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Limited cube has expired");
		}
		if (rule.UsablePlaces.Length != 0 && !rule.UsablePlaces.Any((string p) => p == "[village]" || p == "[seria room]"))
		{
			throw new InvalidDataException("Limited cube cannot be used in town");
		}
		PvfLimitCubeRule.ConditionGroup condition = rule.FindCondition(input.Item)
			?? throw new InvalidDataException($"Input item={input.Item} is not eligible for limited cube={cube.Item}");
		uint requiredInputCount = condition.InputItems[input.Item];
		bool inputIsEquipment = inventory.Rule(input.Item) != null;
		Dictionary<(byte SpaceGroup, long Instance), InventoryConsumption> consumptions = new Dictionary<(byte, long), InventoryConsumption>();
		byte[]? cubeRemaining = null;
		if (cubeCount > 1)
		{
			cubeRemaining = cube.State.ToArray();
			BinaryPrimitives.WriteUInt32LittleEndian(cubeRemaining.AsSpan(6), cubeCount - 1);
		}
		(byte SpaceGroup, long Instance) cubeKey = RowKey(cube);
		consumptions.Add(cubeKey, new InventoryConsumption(cube, cubeRemaining));
		if (inputIsEquipment)
		{
			if (requiredInputCount != 1)
			{
				throw new InvalidDataException("Equipment input requires count 1");
			}
			if (Cn115ItemExpiration.IsExpired(input.State, null, now, inventory.ItemsNeverExpire))
			{
				throw new InvalidDataException("Input equipment has expired");
			}
			consumptions.Add(RowKey(input), new InventoryConsumption(input, null));
		}
		else
		{
			PvfContentRecord? inputScript = delivery.Stackable(input.Item);
			DateTime? inputExpiry = inputScript != null ? PvfStackableInventoryRules.Read(inputScript).ExpirationLocal : null;
			if (input.Sockets.Length != 0
				|| input.Auxiliary.Length != 0
				|| Cn115ItemExpiration.IsExpired(input.State, inputExpiry, now, inventory.ItemsNeverExpire))
			{
				throw new InvalidDataException("Input stackable is expired or has invalid metadata");
			}
			uint inputCount = BinaryPrimitives.ReadUInt32LittleEndian(input.State.AsSpan(6));
			if (inputCount < requiredInputCount)
			{
				throw new InvalidDataException("Insufficient input item quantity");
			}
			byte[]? inputRemaining = null;
			if (inputCount > requiredInputCount)
			{
				inputRemaining = input.State.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(inputRemaining.AsSpan(6), inputCount - requiredInputCount);
			}
			consumptions.Add(RowKey(input), new InventoryConsumption(input, inputRemaining));
		}
		List<EquipmentSharedConsumption> sharedConsumptions = new List<EquipmentSharedConsumption>();
		checked
		{
			foreach (IGrouping<uint, PvfLimitCubeRule.ItemCost> group in condition.MaterialCosts.GroupBy((PvfLimitCubeRule.ItemCost m) => m.ItemId))
			{
				uint matItemId = group.Key;
				uint matCount = (uint)group.Sum((PvfLimitCubeRule.ItemCost m) => (long)m.Count);
				if (matCount == 0)
				{
					continue;
				}
				if (SqliteAccountMaterialStore.Contains(matItemId))
				{
					uint have = sharedBalance.GetValueOrDefault(matItemId);
					if (have < matCount)
					{
						throw new InvalidDataException($"Insufficient shared limited-cube material item={matItemId}");
					}
					sharedConsumptions.Add(new EquipmentSharedConsumption(matItemId, have, matCount));
					continue;
				}
				PvfContentRecord matScript = delivery.Stackable(matItemId) ?? throw new InvalidDataException($"Missing limited-cube material PVF item={matItemId}");
				PvfStackableInventoryRules.Rule matRule = PvfStackableInventoryRules.Read(matScript);
				uint remainingNeeded = matCount;
				foreach (InventoryItemRecord candidate in from i in items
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
					uint available;
					byte[] currentState;
					(byte SpaceGroup, long Instance) candidateKey = RowKey(candidate);
					if (consumptions.TryGetValue(candidateKey, out InventoryConsumption? prior))
					{
						if (prior.Remaining == null)
						{
							continue;
						}
						currentState = prior.Remaining;
						available = BinaryPrimitives.ReadUInt32LittleEndian(currentState.AsSpan(6));
					}
					else
					{
						currentState = candidate.State;
						available = BinaryPrimitives.ReadUInt32LittleEndian(currentState.AsSpan(6));
					}
					if (available == 0)
					{
						continue;
					}
					uint take = Math.Min(remainingNeeded, available);
					byte[]? nextState = null;
					if (available > take)
					{
						nextState = currentState.ToArray();
						BinaryPrimitives.WriteUInt32LittleEndian(nextState.AsSpan(6), available - take);
					}
					consumptions[candidateKey] = new InventoryConsumption(candidate, nextState);
					remainingNeeded -= take;
					if (remainingNeeded == 0)
					{
						break;
					}
				}
				if (remainingNeeded != 0)
				{
					throw new InvalidDataException($"Insufficient bag limited-cube material item={matItemId}");
				}
			}
			IReadOnlyList<PvfLimitCubeRule.ResultEntry> rawPool = (input.State[13] != 0 && condition.SealedResults.Count > 0)
				? condition.SealedResults
				: condition.Results;
			PvfLimitCubeRule.ResultEntry rolled;
			if (request.SelectedOptionIndex != byte.MaxValue)
			{
				if (request.SelectedOptionIndex >= rawPool.Count)
				{
					throw new InvalidDataException($"Selected limited-cube option index {request.SelectedOptionIndex} out of range (count={rawPool.Count})");
				}
				PvfLimitCubeRule.ResultEntry chosen = rawPool[request.SelectedOptionIndex];
				if (chosen.ItemId == 0 || chosen.Count == 0 || delivery.Reject(chosen.ItemId) != null)
				{
					throw new InvalidDataException($"Selected limited-cube option item={chosen.ItemId} is not deliverable");
				}
				rolled = chosen;
			}
			else
			{
				PvfLimitCubeRule.ResultEntry[] pool = rawPool
					.Where((PvfLimitCubeRule.ResultEntry e) => e.ItemId != 0 && e.Count > 0 && e.Weight > 0 && delivery.Reject(e.ItemId) == null)
					.ToArray();
				if (pool.Length == 0)
				{
					throw new InvalidDataException($"Limited cube={cube.Item} has no deliverable results");
				}
				rolled = PickWeighted(pool);
			}
			bool isJackpot = false;
			uint bonusItemId = 0;
			uint bonusCount = 0;
			if (condition.Bonuses.TryGetValue(rolled.ItemId, out PvfLimitCubeRule.BonusEntry? condBonus)
				&& delivery.Reject(condBonus.BonusItemId) == null)
			{
				bonusItemId = condBonus.BonusItemId;
				bonusCount = condBonus.BonusCount;
			}
			else if (rule.Hidden != null && delivery.Reject(rule.Hidden.ItemId) == null)
			{
				int jackpotRoll = rollRandom(1000000);
				if (jackpotRoll < 0 || jackpotRoll >= 1000000)
				{
					throw new InvalidDataException("Invalid limited-cube jackpot roll");
				}
				if (jackpotRoll < rule.Hidden.Rate)
				{
					isJackpot = true;
					bonusItemId = rule.Hidden.ItemId;
					bonusCount = 1;
				}
			}
			InventoryItemRecord[] afterCosts = items
				.Where((InventoryItemRecord i) => !SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space))
				.Select((InventoryItemRecord i) =>
				{
					if (!consumptions.TryGetValue(RowKey(i), out InventoryConsumption? c))
					{
						return i;
					}
					return c.Remaining != null ? i with { State = c.Remaining } : null;
				}).OfType<InventoryItemRecord>().ToArray();
			List<(uint Item, uint Count)> rewards = new List<(uint, uint)>(2)
			{
				(rolled.ItemId, rolled.Count)
			};
			if (bonusItemId != 0)
			{
				rewards.Add((bonusItemId, bonusCount));
			}
			Func<uint, byte[], byte[]>? initializeState = null;
			if (inputIsEquipment)
			{
				EquipmentEnhancementCn115.State oldEnhancement = EquipmentEnhancementCn115.Read(input.State);
				if (oldEnhancement.Card != 0)
				{
					initializeState = (uint itemId, byte[] state) =>
					{
						if (itemId != rolled.ItemId
							|| inventory.Rule(itemId) == null
							|| inventory.Shape(itemId) != TownEquipmentCn115.Shape.Ordinary)
						{
							return state;
						}
						EquipmentEnhancementCn115.State current = EquipmentEnhancementCn115.Read(state);
						return EquipmentEnhancementCn115.Apply(state, current with
						{
							Card = oldEnhancement.Card,
							CardLevel = oldEnhancement.CardLevel
						});
					};
				}
			}
			Cn115StackGrantPlanner.Plan plan = delivery.Plan(
				afterCosts,
				rewards,
				initializeState: initializeState,
				avatarLastSlot: inventory.AvatarLastSlot(character))
				?? throw new FailureException(LimitCubeCn115.FailureInventoryFull, "Insufficient inventory room for limited cube result");
			ushort resultSlot = FindAllocatedSlot(plan, rolled.ItemId);
			ushort bonusSlot = bonusItemId != 0 ? FindAllocatedSlot(plan, bonusItemId) : (ushort)0;
			List<InventoryStackUpdate> finalStackUpdates = new List<InventoryStackUpdate>();
			foreach (InventoryStackUpdate update in plan.Updates)
			{
				(byte SpaceGroup, long Instance) updateKey = RowKey(update.Before);
				if (consumptions.TryGetValue(updateKey, out InventoryConsumption? existingConsumption))
				{
					consumptions[updateKey] = existingConsumption with { Remaining = update.After };
				}
				else
				{
					finalStackUpdates.Add(update);
				}
			}
			byte[]? sourceRemaining = consumptions[cubeKey].Remaining;
			InventoryConsumption[] finalMaterials = consumptions
				.Where((KeyValuePair<(byte SpaceGroup, long Instance), InventoryConsumption> kv) => kv.Key != cubeKey)
				.Select((KeyValuePair<(byte SpaceGroup, long Instance), InventoryConsumption> kv) => kv.Value)
				.ToArray();
			int wireResultCount = (int)rolled.Count;
			int wireBonusCount = (int)bonusCount;
			byte[] response = LimitCubeCn115.Success(
				rolled.ItemId,
				resultSlot,
				wireResultCount,
				isJackpot,
				bonusItemId,
				bonusSlot,
				wireBonusCount);
			InventoryUseCooldown? cooldown = null;
			if (rule.CooldownMilliseconds > 0)
			{
				long nowMs = now.ToUnixTimeMilliseconds();
				string cooldownKey = rule.CooldownGroup.HasValue
					? $"group:{rule.CooldownGroup.Value}"
					: $"item:{cube.Item}";
				cooldown = new InventoryUseCooldown(cooldownKey, nowMs, nowMs + rule.CooldownMilliseconds);
			}
			InventoryUseResult committed = store.UseOnce(
				character.AccountId,
				character.Id,
				key,
				identity,
				cube,
				sourceRemaining,
				Array.Empty<InventoryGrant>(),
				response,
				finalStackUpdates,
				cooldown,
				null,
				now.ToUnixTimeSeconds(),
				finalMaterials,
				sharedMaterials: sharedConsumptions,
				fullDeliveries: plan.NewItems)
				?? throw new InvalidDataException("Limited cube inventory or cooldown changed before commit");
			return new Result(
				committed,
				cube.Item,
				input.Item,
				rolled.ItemId,
				resultSlot,
				wireResultCount,
				isJackpot,
				bonusItemId,
				bonusSlot,
				wireBonusCount,
				sharedConsumptions.Count > 0);
		}
	}

	private PvfLimitCubeRule.ResultEntry PickWeighted(PvfLimitCubeRule.ResultEntry[] pool)
	{
		if (pool.Length == 1)
		{
			return pool[0];
		}
		long totalWeight = 0;
		foreach (PvfLimitCubeRule.ResultEntry entry in pool)
		{
			totalWeight = checked(totalWeight + entry.Weight);
		}
		if (totalWeight <= 0 || totalWeight > int.MaxValue)
		{
			throw new InvalidDataException("Invalid limited-cube weight sum");
		}
		int roll = rollRandom((int)totalWeight);
		if (roll < 0 || roll >= totalWeight)
		{
			throw new InvalidDataException("Invalid limited-cube roll");
		}
		long cumulative = 0;
		foreach (PvfLimitCubeRule.ResultEntry entry in pool)
		{
			cumulative += entry.Weight;
			if (roll < cumulative)
			{
				return entry;
			}
		}
		return pool[^1];
	}

	private static ushort FindAllocatedSlot(Cn115StackGrantPlanner.Plan plan, uint itemId)
	{
		CashShopDelivery? created = plan.NewItems.FirstOrDefault((CashShopDelivery d) => d.Item == itemId);
		if (created != null)
		{
			return checked((ushort)created.Address.Slot);
		}
		InventoryStackUpdate? updated = plan.Updates.FirstOrDefault((InventoryStackUpdate u) => u.Before.Item == itemId);
		if (updated != null)
		{
			return checked((ushort)updated.Before.Address.Slot);
		}
		throw new InvalidDataException($"Allocated slot not found for limited cube reward item={itemId}");
	}

	private static (byte SpaceGroup, long Instance) RowKey(InventoryItemRecord item)
	{
		return (SqliteAccountCommonItemStore.IsAccountSpace(item.Address.Space) ? item.Address.Space : (byte)0, item.Instance);
	}

	private static Result FromReplay(InventoryUseResult replay, uint inputItemId)
	{
		byte[] response = replay.Response;
		if (response.Length >= 23 && response[0] == 1)
		{
			return new Result(
				replay,
				0,
				inputItemId,
				BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(2)),
				BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(6)),
				BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(8)),
				response[12] != 0,
				BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(13)),
				BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(17)),
				BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(19)),
				false);
		}
		return new Result(replay, 0, inputItemId, 0, 0, 0, false, 0, 0, 0, false);
	}
}
