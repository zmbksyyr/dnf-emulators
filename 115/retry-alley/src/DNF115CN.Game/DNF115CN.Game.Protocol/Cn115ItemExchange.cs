using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ItemExchange
{
	private readonly IReadOnlyList<InventoryItemRecord> stored;

	private readonly Dictionary<long, InventoryConsumption> costs = new Dictionary<long, InventoryConsumption>();

	public Cn115ItemExchange(IReadOnlyList<InventoryItemRecord> stored, InventoryItemRecord source, IReadOnlyList<(uint Item, uint Count)> required, long? preferredMaterial = null, Func<InventoryItemRecord, bool>? canConsume = null)
	{
		this.stored = stored;
		foreach (var item2 in required)
		{
			var (item, num) = item2;
			if (num == 0)
			{
				throw new InvalidDataException("Empty item cost");
			}
			uint num2 = num;
			foreach (InventoryItemRecord item3 in from i in stored
				where i.Item == item && (i.Address.Space == 0 || (SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space) && canConsume != null)) && (canConsume?.Invoke(i) ?? true)
				orderby (i.Instance != source.Instance && i.Instance != preferredMaterial) ? 1 : 0, i.Address.Slot
				select i)
			{
				if (costs.ContainsKey(item3.Instance))
				{
					throw new InvalidDataException("Duplicate item cost");
				}
				uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(item3.State.AsSpan(6));
				if (num3 != 0)
				{
					uint num4 = Math.Min(num3, num2);
					byte[] array = null;
					if (num3 != num4)
					{
						array = item3.State.ToArray();
						BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num3 - num4);
					}
					costs.Add(item3.Instance, new InventoryConsumption(item3, array));
					num2 -= num4;
					if (num2 == 0)
					{
						break;
					}
				}
			}
			if (num2 != 0)
			{
				throw new InvalidDataException($"Not enough sealing material item={item}");
			}
		}
		if (!costs.ContainsKey(source.Instance))
		{
			throw new InvalidDataException("Source is not part of item cost");
		}
	}

	public InventoryItemRecord[] AfterCosts()
	{
		return stored.Select(delegate(InventoryItemRecord i)
		{
			if (!costs.TryGetValue(i.Instance, out InventoryConsumption value))
			{
				return i;
			}
			return (value.Remaining != null) ? i with
			{
				State = value.Remaining
			} : null;
		}).OfType<InventoryItemRecord>().ToArray();
	}

	public (InventoryConsumption Source, InventoryConsumption[] Materials) ResolveCosts(InventoryItemRecord source)
	{
		if (!costs.TryGetValue(source.Instance, out InventoryConsumption sourceCost))
		{
			throw new InvalidDataException("Source is not part of item cost");
		}
		return (sourceCost, costs.Values.Where(c => c.Before.Instance != source.Instance).ToArray());
	}

	public (InventoryConsumption Source, InventoryConsumption[] Materials, InventoryStackUpdate[] Updates) Resolve(InventoryItemRecord source, Cn115StackGrantPlanner.Plan plan)
	{
		Dictionary<long, InventoryConsumption> resolved = costs.ToDictionary<KeyValuePair<long, InventoryConsumption>, long, InventoryConsumption>((KeyValuePair<long, InventoryConsumption> p) => p.Key, (KeyValuePair<long, InventoryConsumption> p) => p.Value);
		foreach (InventoryStackUpdate item in plan.Updates.Where((InventoryStackUpdate u) => resolved.ContainsKey(u.Before.Instance)))
		{
			resolved[item.Before.Instance] = resolved[item.Before.Instance]with
			{
				Remaining = item.After
			};
		}
		return (Source: resolved[source.Instance], Materials: resolved.Values.Where((InventoryConsumption c) => c.Before.Instance != source.Instance).ToArray(), Updates: plan.Updates.Where((InventoryStackUpdate u) => !resolved.ContainsKey(u.Before.Instance)).ToArray());
	}
}
