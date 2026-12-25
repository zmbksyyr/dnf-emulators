using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

// 选角界面 C295 角色栏位：按角色在 state_json 保存 roster_order / roster_showcase（0=普通，1..255=展示位）。
public sealed partial class CharStore
{
	public static int? GetRosterOrder(CharRow row)
	{
		try { return JsonNode.Parse(row.StateJson)?["roster_order"]?.GetValue<int>(); }
		catch { return null; }
	}

	public static byte GetRosterShowcase(CharRow row)
	{
		try
		{
			var node = JsonNode.Parse(row.StateJson)?["roster_showcase"];
			return node == null ? (byte)0 : (byte)Math.Clamp(node.GetValue<int>(), 0, 255);
		}
		catch { return 0; }
	}

	private static Dictionary<int, (int Order, byte Showcase)>? RosterPositions(IReadOnlyList<CharRow> rows)
	{
		if (rows.Count is 0 or > 100 || rows.Select(r => r.Id).Distinct().Count() != rows.Count) return null;
		bool legacy = rows.All(r => GetRosterOrder(r) == null);
		var map = new Dictionary<int, (int Order, byte Showcase)>();
		for (int i = 0; i < rows.Count; i++)
		{
			var row = rows[i];
			int? saved = GetRosterOrder(row);
			byte show = GetRosterShowcase(row);
			if (saved is int s && (s < 0 || s >= 100)) return null;
			map[row.Id] = (saved ?? (legacy ? i : 100 + Math.Max(0, row.Slot)), show);
		}
		if (map.Values.Select(p => p.Order).Distinct().Count() != rows.Count) return null;
		var shown = map.Values.Where(p => p.Showcase > 0).Select(p => p.Showcase).ToArray();
		return shown.Distinct().Count() != shown.Length ? null : map;
	}

	public static List<CharRow> OrderRoster(IReadOnlyList<CharRow> rows)
	{
		if (rows == null || rows.Count == 0) return new List<CharRow>();
		var pos = RosterPositions(rows);
		return pos == null ? rows.OrderBy(r => r.Slot).ToList() : rows.OrderBy(r => pos[r.Id].Order).ThenBy(r => r.Slot).ToList();
	}

	public (List<CharRow>? Rows, string Error) ApplyRosterLayout(IReadOnlyList<CharRow> snapshot,
		byte mode, byte direction, byte sourceArea, uint sourceIndex, byte destinationArea, uint destinationIndex)
	{
		if (snapshot.Count == 0) return (null, "empty");
		if (mode > 1 || direction > 1 || sourceArea > 1 || destinationArea > 1) return (null, "field-range");
		if (mode == 1 && (direction != 0 || (sourceArea == 0 && destinationArea == 0))) return (null, "swap-invalid");
		var pos = RosterPositions(snapshot);
		if (pos == null) return (null, "positions-invalid");
		var ordinary = snapshot.Where(r => pos[r.Id].Showcase == 0)
			.OrderBy(r => pos[r.Id].Order).ThenBy(r => r.Slot).Select(r => r.Id).ToList();

		int Resolve(byte area, uint idx, out bool emptyShowcase)
		{
			emptyShowcase = false;
			if (area == 0)
			{
				if (idx >= (uint)snapshot.Count) return 0;
				int id = snapshot[(int)idx].Id;
				return pos[id].Showcase == 0 ? id : 0;
			}
			if (idx is 0 or > 255) return 0;
			int hit = 0;
			foreach (var p in pos)
			{
				if (p.Value.Showcase != idx) continue;
				if (hit != 0) return -1;
				hit = p.Key;
			}
			if (hit == 0) emptyShowcase = true;
			return hit;
		}

		int source = Resolve(sourceArea, sourceIndex, out _);
		if (source <= 0) return (null, "source-invalid");
		bool emptyOrdinary = mode == 0 && sourceArea == 1 && destinationArea == 0 && ordinary.Count == 0
			&& destinationIndex == 0 && direction == 1;
		int target = 0;
		bool targetShowcaseEmpty = false;
		if (!emptyOrdinary)
		{
			target = Resolve(destinationArea, destinationIndex, out targetShowcaseEmpty);
			if (target < 0) return (null, "destination-conflict");
			if (target == 0 && !(mode == 0 && destinationArea == 1 && targetShowcaseEmpty)) return (null, "destination-invalid");
			if (target == source) return (null, "same-slot");
		}

		if (mode == 1)
		{
			if (target <= 0) return (null, "swap-needs-two");
			byte sourceShow = pos[source].Showcase, targetShow = pos[target].Showcase;
			pos[source] = (pos[source].Order, targetShow);
			pos[target] = (pos[target].Order, sourceShow);
			if (sourceShow == 0) { int i = ordinary.IndexOf(source); if (i >= 0) ordinary[i] = target; }
			else if (targetShow == 0) { int i = ordinary.IndexOf(target); if (i >= 0) ordinary[i] = source; }
		}
		else if (destinationArea == 1)
		{
			if (target > 0) return (null, "showcase-occupied");
			ordinary.Remove(source);
			pos[source] = (pos[source].Order, (byte)destinationIndex);
		}
		else
		{
			ordinary.Remove(source);
			int at = 0;
			if (target > 0)
			{
				int i = ordinary.IndexOf(target);
				if (i < 0) return (null, "destination-invalid");
				at = i + (direction == 0 ? 1 : 0);
			}
			if (at > ordinary.Count) return (null, "insert-invalid");
			ordinary.Insert(at, source);
			pos[source] = (pos[source].Order, 0);
		}

		var order = ordinary.Concat(pos.Where(p => p.Value.Showcase > 0).OrderBy(p => p.Value.Showcase).Select(p => p.Key)).ToList();
		if (order.Count != snapshot.Count || order.Distinct().Count() != order.Count) return (null, "projection-invalid");
		for (int i = 0; i < order.Count; i++) pos[order[i]] = (i, pos[order[i]].Showcase);

		var updated = new List<CharRow>(snapshot.Count);
		bool changed = false;
		foreach (var row in snapshot)
		{
			var next = pos[row.Id];
			if (GetRosterOrder(row) == next.Order && GetRosterShowcase(row) == next.Showcase) { updated.Add(row); continue; }
			changed = true;
			var root = JsonNode.Parse(row.StateJson)?.AsObject() ?? new JsonObject();
			root["roster_order"] = next.Order;
			root["roster_showcase"] = next.Showcase;
			updated.Add(row with { StateJson = root.ToJsonString() });
		}
		if (!changed) return (updated, "");
		return SaveRosterLayout(snapshot, updated) ? (updated, "") : (null, "persist-failed");
	}

	private bool SaveRosterLayout(IReadOnlyList<CharRow> before, IReadOnlyList<CharRow> after)
	{
		if (PostgresUp)
		{
			try
			{
				using var conn = new NpgsqlConnection(_cfg.ConnectionString);
				conn.Open();
				using var tx = conn.BeginTransaction();
				for (int i = 0; i < before.Count; i++)
				{
					if (before[i].StateJson == after[i].StateJson) continue;
					using var cmd = new NpgsqlCommand("UPDATE characters SET state_json=@n, revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old", conn, tx);
					cmd.Parameters.AddWithValue("n", after[i].StateJson);
					cmd.Parameters.AddWithValue("id", after[i].Id);
					cmd.Parameters.AddWithValue("a", after[i].AccountId);
					cmd.Parameters.AddWithValue("old", before[i].StateJson);
					if (cmd.ExecuteNonQuery() != 1) { tx.Rollback(); return false; }
				}
				tx.Commit();
				return true;
			}
			catch (Exception ex)
			{
				_log.Write($"DIAG roster-layout-save-failed {ex.Message}");
				return false;
			}
		}
		lock (_gate)
		{
			var indices = new int[before.Count];
			for (int i = 0; i < before.Count; i++)
			{
				if (before[i].StateJson == after[i].StateJson) { indices[i] = -1; continue; }
				indices[i] = _file.Characters.FindIndex(c => c.Id == before[i].Id && c.AccountId == before[i].AccountId && c.StateJson == before[i].StateJson);
				if (indices[i] < 0) return false;
			}
			int anchor = Array.FindIndex(indices, i => i >= 0);
			if (anchor < 0) return true;
			var originals = new CharRow[before.Count];
			for (int i = 0; i < before.Count; i++)
				if (indices[i] >= 0) originals[i] = _file.Characters[indices[i]];
			bool saved = false;
			try
			{
				for (int i = 0; i < before.Count; i++)
					if (indices[i] >= 0 && i != anchor)
						_file.Characters[indices[i]] = originals[i] with { StateJson = after[i].StateJson };
				// CommitCharacterState 原子落盘整个文件，锚点行由它写入并持久化。
				saved = CommitCharacterState(before[anchor], after[anchor].StateJson) != null;
				return saved;
			}
			catch (Exception ex)
			{
				_log.Write($"DIAG roster-layout-save-failed {ex.Message}");
				return false;
			}
			finally
			{
				if (!saved)
					for (int i = 0; i < before.Count; i++)
						if (indices[i] >= 0) _file.Characters[indices[i]] = originals[i];
			}
		}
	}
}
