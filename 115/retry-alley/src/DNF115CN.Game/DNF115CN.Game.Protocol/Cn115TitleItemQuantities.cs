using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Quantities for the proved positive seeking material/waste inventory path.</summary>
public static class Cn115TitleItemQuantities
{
	public static bool Supports(PvfContentRecord? item)
	{
		if (item is null || item.Sections.ValueKind != JsonValueKind.Object
			|| item.Sections.TryGetProperty("[import script]", out _)
			|| item.Sections.TryGetProperty("[stack in account inventory]", out _)
			|| item.Sections.TryGetProperty("[stack in account common item inventory]", out _))
			return false;
		try
		{
			return PvfStackableInventoryRules.Read(item).Type is "[material]" or "[waste]";
		}
		catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or OverflowException)
		{
			return false;
		}
	}

	public static IReadOnlyDictionary<uint, ulong?> Build(
		IReadOnlyList<InventoryItemRecord> items,
		IReadOnlyDictionary<uint, uint> shared,
		IReadOnlyCollection<uint> pendingSharedItems,
		PvfContentStore content)
	{
		Dictionary<uint, ulong?> quantities = new();
		Dictionary<long, uint> instances = new();
		Dictionary<ItemAddress, uint> addresses = new();
		foreach (InventoryItemRecord row in items)
		{
			if (row.Address.Space != 0 || SqliteAccountMaterialStore.Contains(row.Item))
				continue;
			PvfContentRecord? definition = content.FindStackable(row.Item);
			if (!Supports(definition))
				continue;
			PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(definition!);
			short slot = row.Address.Slot;
			bool inPartition = slot is >= 3 and <= 8
				|| (rule.Type == "[material]" ? slot is >= 121 and <= 176 : slot is >= 65 and <= 120);
			if (!inPartition)
			{
				quantities[row.Item] = null;
				continue;
			}
			if (row.Instance <= 0 || instances.ContainsKey(row.Instance) || addresses.ContainsKey(row.Address))
			{
				quantities[row.Item] = null;
				if (instances.TryGetValue(row.Instance, out uint sameInstance))
					quantities[sameInstance] = null;
				if (addresses.TryGetValue(row.Address, out uint previous))
					quantities[previous] = null;
				continue;
			}
			instances.Add(row.Instance, row.Item);
			addresses.Add(row.Address, row.Item);
			if (row.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2)) != row.Item)
			{
				quantities[row.Item] = null;
				continue;
			}
			uint count = BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6));
			if (count > int.MaxValue || (rule.StackLimit.HasValue && count > rule.StackLimit.Value))
			{
				quantities[row.Item] = null;
				continue;
			}
			ulong? previousCount = quantities.GetValueOrDefault(row.Item, 0UL);
			ulong? total = previousCount.HasValue ? checked(previousCount.Value + count) : null;
			quantities[row.Item] = total > int.MaxValue ? null : total;
		}
		foreach (uint item in SqliteAccountMaterialStore.ItemIds)
		{
			if (!Supports(content.FindStackable(item)))
				continue;
			uint balance = shared.GetValueOrDefault(item);
			quantities[item] = pendingSharedItems.Contains(item) || balance > int.MaxValue ? null : balance;
		}
		return quantities;
	}
}
