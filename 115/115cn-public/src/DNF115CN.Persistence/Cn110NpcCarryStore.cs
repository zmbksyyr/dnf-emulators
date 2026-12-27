#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record NpcCarryPeriod(int Cap, DateOnly FirstMonth, DateOnly CurrentMonth);

public sealed partial class SqliteCashShopStore
{
    public DateTimeOffset? NpcAccountCreated(long account, long character)
    {
        using var db = factory.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT a.created_at FROM account a JOIN character c USING(account_id) WHERE a.account_id=$a AND c.character_id=$c";
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$c", character);
        return cmd.ExecuteScalar() is string raw && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var created) ? created : null;
    }

    // Native 1591460 folds prior months in order, clamping after each month's spend.
    // A run of empty months can be credited together before the next nonempty month.
    static NpcQuotaCount CarryCount(SqliteConnection db, SqliteTransaction tx, long account, uint item, CashPurchaseLimit limit)
    {
        var rule = limit.Carry!;
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT window_key,quantity FROM shop_purchase_limit
            WHERE account_id=$a AND scope_character=0 AND commodity=$item AND window_key BETWEEN $first AND $last
            ORDER BY window_key
            """;
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$item", item);
        string first = "npc:monthly:" + rule.FirstMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        cmd.Parameters.AddWithValue("$first", string.CompareOrdinal(first,limit.Window) < 0 ? first : limit.Window);
        cmd.Parameters.AddWithValue("$last", limit.Window);
        using var reader = cmd.ExecuteReader();
        long carry = 0;
        uint bought = 0;
        static int Month(DateOnly day) => day.Year * 12 + day.Month;
        int next = Month(rule.FirstMonth), current = Month(rule.CurrentMonth);
        while (reader.Read())
        {
            string window = reader.GetString(0);
            long quantity = reader.GetInt64(1);
            if (window == limit.Window) { bought = checked((uint)quantity); continue; }
            if (!window.StartsWith("npc:monthly:", StringComparison.Ordinal) ||
                !DateOnly.TryParseExact(window.Substring("npc:monthly:".Length) + "-01", "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)) continue;
            int index = Month(month);
            if (index < next || index >= current) continue;
            carry = Math.Min(rule.Cap, carry + (long)(index - next) * limit.Maximum);
            carry = Math.Clamp(carry + limit.Maximum - quantity, 0L, rule.Cap);
            next = index + 1;
        }
        if (current > next) carry = Math.Min(rule.Cap, carry + (long)(current - next) * limit.Maximum);
        return new(1,item,bought,checked((uint)carry));
    }

    static void AddCarryDisplay(SqliteConnection db, long account, long character, List<NpcQuotaCount> rows,
        IReadOnlyDictionary<uint,CashPurchaseLimit> limits)
    {
        using var tx = db.BeginTransaction(deferred: true);
        using var owner = db.CreateCommand();
        owner.Transaction = tx;
        owner.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
        owner.Parameters.AddWithValue("$a",account);
        owner.Parameters.AddWithValue("$c",character);
        if (owner.ExecuteScalar() == null) return;
        rows.RemoveAll(row => row.Group == 1 && limits.ContainsKey(row.Item));
        foreach (var (item, limit) in limits)
            rows.Add(CarryCount(db, tx, account, item, limit));
        rows.Sort((left, right) => left.Group == right.Group ? left.Item.CompareTo(right.Item) : left.Group.CompareTo(right.Group));
    }
}
