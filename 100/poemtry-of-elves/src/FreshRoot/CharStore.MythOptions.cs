using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Only inspect final item positions. Temporary inventory snapshots used during
    // an equip/swap do not yet have the corresponding craft records.
    private static readonly Lazy<SearchValues<string>> MythItemIds = new(() =>
        SearchValues.Create(EquipmentAdjustments.Data.Value.Myth.Keys
            .Select(id => id.ToString(CultureInfo.InvariantCulture)).ToArray(), StringComparison.Ordinal));

    private static string EnsureMythOptions(string state) => FillMissingMyths(state, false, out _);

    private static string FillMissingMyths(string state, bool accountCargo, out int added)
    {
        added = 0;
        if (string.IsNullOrEmpty(state) || !state.AsSpan().ContainsAny(MythItemIds.Value)) return state;
        using var doc = JsonDocument.Parse(state);
        var root = doc.RootElement;
        JsonObject? updated = null;
        JsonObject? marks = null;
        JsonElement fields = root;
        if (accountCargo) root.TryGetProperty("Attributes", out fields);
        JsonElement craft = default;
        if (fields.ValueKind == JsonValueKind.Object) fields.TryGetProperty("equipment_craft", out craft);

        int count = 0;
        void Inspect(string list, int offset)
        {
            if (!root.TryGetProperty(list, out var entries) || entries.ValueKind != JsonValueKind.Array) return;
            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() < 2 ||
                    entry[0].ValueKind != JsonValueKind.Number || !entry[0].TryGetInt32(out int slot) ||
                    slot is < 0 or >= 65536 || entry[1].ValueKind != JsonValueKind.Number ||
                    !entry[1].TryGetUInt32(out uint item) || !EquipmentAdjustments.Data.Value.Myth.ContainsKey(item))
                    continue;
                string key = (offset + slot).ToString(CultureInfo.InvariantCulture);
                if (craft.ValueKind == JsonValueKind.Object && craft.TryGetProperty(key, out var mark)
                    && mark.ValueKind == JsonValueKind.Object)
                {
                    // Never transfer another item's craft data or overwrite an existing roll.
                    if (mark.TryGetProperty("Item", out var owner) && owner.GetInt64() != item) continue;
                    if (mark.TryGetProperty("Myth", out var old) && old.ValueKind != JsonValueKind.Null &&
                        old.GetString() is not (null or "" or "0000000000")) continue;
                }
                if (marks?[key]?["Myth"]?.GetValue<string>() is { Length: 10 } prior && prior != "0000000000") continue;
                if (MythConversion.Options(item) is not { } roll) continue;
                if (updated == null)
                {
                    updated = JsonNode.Parse(state)!.AsObject();
                    var attrs = accountCargo ? (updated["Attributes"] ??= new JsonObject()).AsObject() : updated;
                    marks = (attrs["equipment_craft"] ??= new JsonObject()).AsObject();
                }
                var value = (marks![key] ??= new JsonObject()).AsObject();
                value["Item"] ??= item;
                value["Myth"] = roll;
                count++;
            }
        }

        if (accountCargo) Inspect("Items", 131072);
        else
        {
            Inspect("inventory", 0);
            Inspect("equipment", 65536);
            Inspect("personal_cargo_items", 131072);
        }
        added = count;
        return updated?.ToJsonString() ?? state;
    }

    // Guild equipment stores each craft record as nested JSON on the item.
    private static int FillGuildMyths(JsonNode? registry)
    {
        if (registry?["Guilds"] is not JsonArray guilds) return 0;
        int added = 0;
        foreach (var guild in guilds.OfType<JsonObject>())
        {
            if (guild["CargoItems"] is not JsonObject cargo) continue;
            foreach (var pair in cargo)
            {
                if (pair.Value is not JsonObject gear || gear["ItemId"]?.GetValue<long>() is not long item ||
                    !EquipmentAdjustments.Data.Value.Myth.ContainsKey(item)) continue;
                var raw = gear["Craft"]?.GetValue<string>();
                JsonObject mark;
                try
                {
                    if (string.IsNullOrEmpty(raw)) mark = new JsonObject();
                    else if (JsonNode.Parse(raw) is JsonObject parsed) mark = parsed;
                    else continue;
                }
                catch (JsonException) { continue; }
                if (mark["Item"]?.GetValue<long>() is long owner && owner != item) continue;
                if (mark["Myth"]?.GetValue<string>() is not (null or "" or "0000000000")) continue;
                if (MythConversion.Options((uint)item) is not { } roll) continue;
                mark["Item"] ??= item;
                mark["Myth"] = roll;
                gear["Craft"] = mark.ToJsonString();
                added++;
            }
        }
        return added;
    }

    // Run once per startup before accepting sessions. The second pass is a no-op.
    internal int BackfillMythOptions()
    {
        int count = _startedOnPostgres ? BackfillPostgresMyths() : BackfillFileMyths();
        _log.Write($"DIAG myth-options backend={Backend} added={count}");
        return count;
    }

    private int BackfillFileMyths()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath)) return 0;
            var original = File.ReadAllBytes(_filePath);
            var data = JsonNode.Parse(original.AsSpan().StartsWith(Encoding.UTF8.Preamble)
                ? original.AsSpan(Encoding.UTF8.Preamble.Length) : original.AsSpan())!.AsObject();
            int count = 0;
            if (data["Characters"] is JsonArray chars)
                foreach (var row in chars.OfType<JsonObject>())
                {
                    if (row["StateJson"]?.GetValue<string>() is not { } json) continue;
                    var state = FillMissingMyths(json, false, out int n);
                    if (n > 0) { row["StateJson"] = state; count += n; }
                }
            if (data["AccountCargoItems"] is JsonObject accounts)
                foreach (var pair in accounts.ToArray())
                {
                    if (pair.Value?.GetValue<string>() is not { } json) continue;
                    var state = FillMissingMyths(json, true, out int n);
                    if (n > 0) { accounts[pair.Key] = state; count += n; }
                }
            count += FillGuildMyths(data["GuildRegistry"]);
            if (count == 0) return 0;
            var migrated = data.Deserialize<FileDb>() ?? throw new InvalidDataException("Empty character store");
            var file = _filePath + ".myth-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(output, data);
                    output.Flush(true);
                }
                if (!File.ReadAllBytes(_filePath).AsSpan().SequenceEqual(original))
                    throw new IOException("角色存档已变化，未覆盖");
                File.Replace(file, _filePath, file + ".bak");
                _file = migrated;
            }
            finally { if (File.Exists(file)) File.Delete(file); }
            return count;
        }
    }

    private int BackfillPostgresMyths()
    {
        using var db = new NpgsqlConnection(_cfg.ConnectionString);
        db.Open();
        int count = 0;
        // Keep the read-only scan streaming. Use a separate writer, guarded by
        // the exact previous value so a concurrent save cannot be replaced.
        using var writer = new NpgsqlConnection(_cfg.ConnectionString);
        writer.Open();
        foreach (bool cargo in new[] { false, true })
        {
            using var read = new NpgsqlCommand(cargo
                ? "SELECT account_id,body FROM settings WHERE kind=10002 AND body IS NOT NULL"
                : "SELECT id,state_json FROM characters WHERE state_json IS NOT NULL", db);
            using var rows = read.ExecuteReader();
            using var write = new NpgsqlCommand(cargo
                ? "UPDATE settings SET body=@next WHERE account_id=@id AND kind=10002 AND body=@old"
                : "UPDATE characters SET state_json=@next,revision=revision+1 WHERE id=@id AND state_json=@old", writer);
            while (rows.Read())
            {
                var old = rows.GetValue(1);
                string json = cargo ? Encoding.UTF8.GetString((byte[])old) : (string)old;
                var state = FillMissingMyths(json, cargo, out int n);
                if (n == 0) continue;
                write.Parameters.Clear();
                write.Parameters.AddWithValue("id", rows.GetValue(0));
                write.Parameters.AddWithValue("old", old);
                write.Parameters.AddWithValue("next", cargo ? (object)Encoding.UTF8.GetBytes(state) : state);
                if (write.ExecuteNonQuery() == 1) count += n;
                else _log.Write("DIAG myth-options concurrent write skipped");
            }
        }
        using var guilds = new NpgsqlCommand("SELECT to_regclass('fresh_guilds')::text", db);
        if (guilds.ExecuteScalar() is string)
        {
            guilds.CommandText = "SELECT registry FROM fresh_guilds WHERE world=1";
            if (guilds.ExecuteScalar() is string original && original.AsSpan().ContainsAny(MythItemIds.Value))
            {
                var registry = JsonNode.Parse(original);
                int added = FillGuildMyths(registry);
                if (added > 0)
                {
                    guilds.CommandText = "UPDATE fresh_guilds SET registry=@next WHERE world=1 AND registry=@old";
                    guilds.Parameters.AddWithValue("next", registry!.ToJsonString());
                    guilds.Parameters.AddWithValue("old", original);
                    if (guilds.ExecuteNonQuery() == 1) count += added;
                    else _log.Write("DIAG myth-options concurrent guild write skipped");
                }
            }
        }
        return count;
    }
}
