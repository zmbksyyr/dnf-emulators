using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const int SpecialRewardAccountSettingsKind = 10006;

    public sealed record SpecialRewardQuotaResult(bool Ok, bool Granted, int Before, int After, CharRow? Row);

    private static int ReadSpecialEntryUsed(JsonObject? root, uint countId, bool weekly, DateTimeOffset now)
    {
        if (root?["special_rewards"] is not JsonObject all || all[countId.ToString(CultureInfo.InvariantCulture)] is not JsonObject entry)
            return 0;
        string expected = weekly ? DungeonCountsWeek(now) : DungeonCountsDay(now);
        string key = weekly ? "week" : "day";
        string? stamp = entry[key]?.GetValue<string>();
        if (!string.Equals(stamp, expected, StringComparison.Ordinal)) return 0;
        try { return Math.Max(0, entry["used"]?.GetValue<int>() ?? 0); } catch { return 0; }
    }

    private static void WriteSpecialEntry(JsonObject all, uint countId, bool weekly, DateTimeOffset now, int used)
    {
        string key = countId.ToString(CultureInfo.InvariantCulture);
        var entry = all[key] as JsonObject ?? new JsonObject();
        entry["day"] = DungeonCountsDay(now);
        entry["week"] = DungeonCountsWeek(now);
        entry[weekly ? "week" : "day"] = weekly ? DungeonCountsWeek(now) : DungeonCountsDay(now);
        entry["used"] = Math.Max(0, used);
        all[key] = entry;
    }

    private int ReadAccountSpecialUsed(string accountId, SpecialRewardCatalog.Block block, DateTimeOffset now, JsonObject? cached = null)
    {
        try
        {
            // Account-wide quotas are stored in PostgreSQL settings only.
            // File-mode previews have no saved account counters to query.
            if (!_startedOnPostgres && cached == null) return 0;
            JsonObject? root = cached;
            if (root == null)
            {
                using var conn = new NpgsqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd = new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=@k", conn);
                cmd.Parameters.AddWithValue("a", accountId);
                cmd.Parameters.AddWithValue("k", SpecialRewardAccountSettingsKind);
                if (cmd.ExecuteScalar() is not byte[] body || body.Length == 0) return 0;
                root = JsonNode.Parse(Encoding.UTF8.GetString(body)) as JsonObject;
                if (root == null) return 0;
            }
            if (root["used"] is not JsonObject used) return 0;
            string key = block.CountId.ToString(CultureInfo.InvariantCulture);
            string stampKey = block.Weekly ? "week" : "day";
            string stamp = block.Weekly ? DungeonCountsWeek(now) : DungeonCountsDay(now);
            if (!string.Equals(root[stampKey]?.GetValue<string>(), stamp, StringComparison.Ordinal)) return 0;
            return Math.Max(0, used[key]?.GetValue<int>() ?? 0);
        }
        catch (Exception ex)
        {
            _log?.Write("DIAG special-reward-account-read-failed account=" + accountId + " reason=" + ex.Message);
            return 0;
        }
    }

    private bool ConsumeAccountSpecialReward(string accountId, SpecialRewardCatalog.Block block, DateTimeOffset now, int cap, out int before, out int after)
    {
        before = after = 0;
        try
        {
            using var conn = new NpgsqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            byte[]? existing = null;
            using (var read = new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=@k FOR UPDATE", conn, tx))
            {
                read.Parameters.AddWithValue("a", accountId);
                read.Parameters.AddWithValue("k", SpecialRewardAccountSettingsKind);
                if (read.ExecuteScalar() is byte[] bytes) existing = bytes;
            }
            JsonObject root = existing is { Length: > 0 } ? JsonNode.Parse(Encoding.UTF8.GetString(existing)) as JsonObject ?? new JsonObject() : new JsonObject();
            string stampKey = block.Weekly ? "week" : "day";
            string stamp = block.Weekly ? DungeonCountsWeek(now) : DungeonCountsDay(now);
            var used = root["used"] as JsonObject ?? new JsonObject();
            if (!string.Equals(root[stampKey]?.GetValue<string>(), stamp, StringComparison.Ordinal))
            {
                root[stampKey] = stamp;
                used = new JsonObject();
            }
            string key = block.CountId.ToString(CultureInfo.InvariantCulture);
            int current = 0;
            try { current = Math.Max(0, used[key]?.GetValue<int>() ?? 0); } catch { current = 0; }
            before = current;
            if (current >= cap)
            {
                after = current;
                tx.Rollback();
                return false;
            }
            used[key] = current + 1;
            root["used"] = used;
            after = current + 1;
            byte[] payload = Encoding.UTF8.GetBytes(root.ToJsonString());
            using var write = new NpgsqlCommand(
                "INSERT INTO settings(account_id,kind,body) VALUES(@a,@k,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",
                conn, tx);
            write.Parameters.AddWithValue("a", accountId);
            write.Parameters.AddWithValue("k", SpecialRewardAccountSettingsKind);
            write.Parameters.AddWithValue("b", payload);
            write.ExecuteNonQuery();
            tx.Commit();
            return true;
        }
        catch (Exception ex)
        {
            _log?.Write("DIAG special-reward-account-save-failed account=" + accountId + " block=" + block.Id + " reason=" + ex.Message);
            return false;
        }
    }

    public int RemainingSpecialReward(CharRow row, uint dungeonId, DateTimeOffset now)
    {
        if (row == null || !SpecialRewardCatalog.TryGet(dungeonId, out var block) || block.Cap <= 0) return 0;
        if (UnlimitedEntries) return block.Cap;
        int used;
        if (block.AccountShared)
        {
            if (string.IsNullOrEmpty(row.AccountId)) return 0;
            used = ReadAccountSpecialUsed(row.AccountId, block, now);
        }
        else
        {
            JsonObject? root = null;
            try { root = JsonNode.Parse(row.StateJson) as JsonObject; } catch { }
            used = ReadSpecialEntryUsed(root, block.CountId, block.Weekly, now);
        }
        return Math.Max(0, block.Cap - used);
    }

    public SpecialRewardQuotaResult ConsumeSpecialReward(CharRow expected, uint dungeonId, DateTimeOffset now)
    {
        if (expected == null || !SpecialRewardCatalog.TryGet(dungeonId, out var block) || block.Cap <= 0)
            return new SpecialRewardQuotaResult(false, false, 0, 0, expected);
        if (UnlimitedEntries)
            return new SpecialRewardQuotaResult(true, true, 0, 0, expected);
        if (block.AccountShared)
        {
            int before = ReadAccountSpecialUsed(expected.AccountId ?? "", block, now);
            if (before >= block.Cap)
                return new SpecialRewardQuotaResult(true, false, before, before, expected);
            if (!ConsumeAccountSpecialReward(expected.AccountId ?? "", block, now, block.Cap, out before, out int after))
                return new SpecialRewardQuotaResult(false, false, before, before, null);
            return new SpecialRewardQuotaResult(true, true, before, after, expected);
        }
        int currentBefore;
        try
        {
            var root = JsonNode.Parse(expected.StateJson) as JsonObject ?? throw new FormatException("state root");
            currentBefore = ReadSpecialEntryUsed(root, block.CountId, block.Weekly, now);
            if (currentBefore >= block.Cap)
                return new SpecialRewardQuotaResult(true, false, currentBefore, currentBefore, expected);
            var all = root["special_rewards"] as JsonObject ?? new JsonObject();
            WriteSpecialEntry(all, block.CountId, block.Weekly, now, currentBefore + 1);
            root["special_rewards"] = all;
            var saved = CommitCharacterState(expected, root.ToJsonString());
            return saved == null
                ? new SpecialRewardQuotaResult(false, false, currentBefore, currentBefore, null)
                : new SpecialRewardQuotaResult(true, true, currentBefore, currentBefore + 1, saved);
        }
        catch (Exception ex)
        {
            _log?.Write($"DIAG special-reward-consume-failed char={expected.Id} dungeon={dungeonId} reason={ex.Message}");
            return new SpecialRewardQuotaResult(false, false, 0, 0, null);
        }
    }

    // N1734 special reward remaining rows: primary + alias ids all share the same quota.
    public Dictionary<uint, byte> SpecialRewardCountRows(CharRow row, DateTimeOffset now)
    {
        var rows = new Dictionary<uint, byte>();
        if (row == null) return rows;
        var data = SpecialRewardCatalog.Data;
        JsonObject? charRoot = null;
        try { charRoot = JsonNode.Parse(row.StateJson) as JsonObject; } catch { }
        JsonObject? accountRoot = null;
        bool accountLoaded = false;
        var aliasByPrimary = data.AliasToPrimary.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.Select(kv => kv.Key).ToArray());
        foreach (var block in data.Blocks.Values)
        {
            if (block.Cap <= 0) continue;
            int used;
            if (UnlimitedEntries) used = 0;
            else if (block.AccountShared)
            {
                if (_startedOnPostgres && !accountLoaded && !string.IsNullOrEmpty(row.AccountId))
                {
                    try
                    {
                        using var conn = new NpgsqlConnection(_cfg.ConnectionString);
                        conn.Open();
                        using var cmd = new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=@k", conn);
                        cmd.Parameters.AddWithValue("a", row.AccountId);
                        cmd.Parameters.AddWithValue("k", SpecialRewardAccountSettingsKind);
                        if (cmd.ExecuteScalar() is byte[] body && body.Length > 0)
                            accountRoot = JsonNode.Parse(Encoding.UTF8.GetString(body)) as JsonObject;
                    }
                    catch { }
                    accountLoaded = true;
                }
                used = ReadAccountSpecialUsed(row.AccountId ?? "", block, now, accountRoot);
            }
            else used = ReadSpecialEntryUsed(charRoot, block.CountId, block.Weekly, now);
            byte remaining = (byte)Math.Clamp(block.Cap - used, 0, 127);
            rows[block.Id] = remaining;
            if (aliasByPrimary.TryGetValue(block.CountId, out var linked))
                foreach (uint alias in linked) rows[alias] = remaining;
        }
        return rows;
    }
}
