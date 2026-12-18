using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public enum SortLockOutcome { Ok, Unsupported, Invalid }

public sealed partial class CharStore
{
	public const int AvatarSortLockBase = 262144;
	public const int TalismanSortLockBase = 327680;

	// 整理锁定（Ctrl+左键）存于 StateJson 顶层 "sort_lock"：键为容器内规范槽位，
	// 普通背包=裸槽位，个人/账号仓库=131072+槽位，时装=262144+槽位，护石符文=327680+槽位。
	public static HashSet<int> GetSortLocks(CharRow? row)
	{
		var result = new HashSet<int>();
		if (row == null) return result;
		try
		{
			using var doc = JsonDocument.Parse(row.StateJson);
			if (!doc.RootElement.TryGetProperty("sort_lock", out var value) || value.ValueKind != JsonValueKind.Object)
				return result;
			foreach (var prop in value.EnumerateObject())
			{
				if (!int.TryParse(prop.Name, out int key)) continue;
				bool locked = prop.Value.ValueKind switch
				{
					JsonValueKind.Number => prop.Value.GetInt32() != 0,
					JsonValueKind.True => true,
					_ => false
				};
				if (locked) result.Add(key);
			}
		}
		catch { }
		return result;
	}

	public static HashSet<int> GetBagSortLocks(CharRow? row)
	{
		if (row == null) return new HashSet<int>();
		var slots = GetInventory(row).Select(i => i.Slot).ToHashSet();
		return GetSortLocks(row).Where(k => k >= 0 && k < 65536 && slots.Contains(k)).ToHashSet();
	}

	public static HashSet<int> GetPersonalCargoSortLocks(CharRow? row)
	{
		if (row == null) return new HashSet<int>();
		var slots = GetPersonalCargo(row).Select(i => i.Slot).ToHashSet();
		return GetSortLocks(row)
			.Where(k => k >= 131072 && k < 196608 && slots.Contains(k - 131072))
			.Select(k => k - 131072).ToHashSet();
	}

	public static HashSet<int> GetAvatarSortLocks(CharRow? row)
	{
		if (row == null) return new HashSet<int>();
		var slots = GetAvatarInventory(row).Select(i => i.Slot).ToHashSet();
		return GetSortLocks(row)
			.Where(k => k >= AvatarSortLockBase && k < AvatarSortLockBase + 65536 && slots.Contains(k - AvatarSortLockBase))
			.Select(k => k - AvatarSortLockBase).ToHashSet();
	}

	public static HashSet<int> GetTalismanSortLocks(CharRow? row)
	{
		if (row == null) return new HashSet<int>();
		var slots = GetTalismanItems(row).Select(i => i.Slot).ToHashSet();
		return GetSortLocks(row)
			.Where(k => k >= TalismanSortLockBase && k < TalismanSortLockBase + 65536 && slots.Contains(k - TalismanSortLockBase))
			.Select(k => k - TalismanSortLockBase).ToHashSet();
	}

	internal static bool StateHasSortLock(string stateJson, int key)
	{
		try
		{
			var root = JsonNode.Parse(stateJson) as JsonObject;
			if (root?["sort_lock"] is not JsonObject map) return false;
			var value = map[key.ToString()];
			if (value is JsonValue jv)
			{
				if (jv.TryGetValue<int>(out int n)) return n != 0;
				if (jv.TryGetValue<bool>(out bool b)) return b;
			}
			return false;
		}
		catch { return false; }
	}

	internal static string WithSortLock(string stateJson, int key, bool locked)
	{
		try
		{
			var root = JsonNode.Parse(stateJson) as JsonObject ?? new JsonObject();
			var map = root["sort_lock"] as JsonObject ?? new JsonObject();
			if (locked)
			{
				map[key.ToString()] = 1;
				root["sort_lock"] = map;
			}
			else
			{
				map.Remove(key.ToString());
				if (map.Count == 0) root.Remove("sort_lock");
				else root["sort_lock"] = map;
			}
			return root.ToJsonString();
		}
		catch { return stateJson; }
	}

	public (CharRow Row, SortLockOutcome Outcome) SetSortLock(CharRow expected, byte list, ushort slot, bool locked)
	{
		if (expected == null) return (null, SortLockOutcome.Invalid);
		switch (list)
		{
			case 0:
			{
				if (slot < 3 || !GetInventory(expected).Any(i => i.Slot == slot))
					return (null, SortLockOutcome.Invalid);
				var state = WithSortLock(expected.StateJson, slot, locked);
				if (state == expected.StateJson) return (expected, SortLockOutcome.Ok);
				var saved = CommitCharacterState(expected, state);
				return saved == null ? (null, SortLockOutcome.Invalid) : (saved, SortLockOutcome.Ok);
			}
			case 2:
			{
				if (!GetPersonalCargo(expected).Any(i => i.Slot == slot))
					return (null, SortLockOutcome.Invalid);
				var state = WithSortLock(expected.StateJson, 131072 + slot, locked);
				if (state == expected.StateJson) return (expected, SortLockOutcome.Ok);
				var saved = CommitCharacterState(expected, state);
				return saved == null ? (null, SortLockOutcome.Invalid) : (saved, SortLockOutcome.Ok);
			}
			case 1:
			{
				if (!GetAvatarInventory(expected).Any(i => i.Slot == slot))
					return (null, SortLockOutcome.Invalid);
				var state = WithSortLock(expected.StateJson, AvatarSortLockBase + slot, locked);
				if (state == expected.StateJson) return (expected, SortLockOutcome.Ok);
				var saved = CommitCharacterState(expected, state);
				return saved == null ? (null, SortLockOutcome.Invalid) : (saved, SortLockOutcome.Ok);
			}
			case 46:
			{
				if (!GetTalismanItems(expected).Any(i => i.Slot == slot))
					return (null, SortLockOutcome.Invalid);
				var state = WithSortLock(expected.StateJson, TalismanSortLockBase + slot, locked);
				if (state == expected.StateJson) return (expected, SortLockOutcome.Ok);
				var saved = CommitCharacterState(expected, state);
				return saved == null ? (null, SortLockOutcome.Invalid) : (saved, SortLockOutcome.Ok);
			}
			case 12:
			{
				var snapshot = AccountCargoSnapshot(expected.AccountId);
				int capacity = snapshot["Capacity"]?.GetValue<int>() ?? 0;
				if (slot >= capacity) return (null, SortLockOutcome.Invalid);
				var slots = (snapshot["Items"] as JsonArray)?.OfType<JsonArray>()
					.Select(n => n[0]!.GetValue<int>()).ToHashSet() ?? new HashSet<int>();
				if (!slots.Contains(slot)) return (null, SortLockOutcome.Invalid);
				var next = (JsonObject)snapshot.DeepClone();
				var attributes = next["Attributes"] as JsonObject ?? new JsonObject();
				var map = attributes["sort_lock"] as JsonObject ?? new JsonObject();
				if (locked) map[CargoAttrKey(slot)] = 1;
				else map.Remove(CargoAttrKey(slot));
				if (map.Count == 0) attributes.Remove("sort_lock");
				else attributes["sort_lock"] = map;
				next["Attributes"] = attributes;
				if (JsonNode.DeepEquals(snapshot, next)) return (expected, SortLockOutcome.Ok);
				if (!CommitAccountCargoSnapshot(expected, snapshot, next)) return (null, SortLockOutcome.Invalid);
				return (expected, SortLockOutcome.Ok);
			}
			default:
				return (null, SortLockOutcome.Unsupported);
		}
	}
}
