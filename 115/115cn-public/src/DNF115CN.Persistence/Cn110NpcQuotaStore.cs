#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace DNF115CN.Persistence;

public sealed record NpcQuotaCount(int Group, uint Item, uint Count, uint Carry = 0);

public sealed partial class SqliteCashShopStore
{
    public IReadOnlyList<NpcQuotaCount> NpcQuotaCounts(long account, long character, string? day, string? week, IReadOnlyDictionary<uint,CashPurchaseLimit>? carry = null)
    {
        const string format = "yyyy-MM-dd";
        bool hasDay = DateOnly.TryParseExact(day, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date);
        bool hasWeek = DateOnly.TryParseExact(week, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        using var db = factory.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT CASE WHEN window_key LIKE 'npc:integration:%' THEN 2
                        WHEN scope_character=0 THEN 1 ELSE 0 END AS section,
                   commodity,SUM(quantity)
            FROM shop_purchase_limit
            WHERE account_id=$account AND scope_character IN(0,$character)
              AND EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$character)
              AND (window_key IN('npc:accumulate',$day,$week,$month)
                OR (scope_character=0 AND window_key IN('npc:integration:accumulate',$iday,$iweek,$imonth)))
            GROUP BY section,commodity ORDER BY section,commodity
            """;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        string? daily = hasDay ? "daily:" + day : null;
        string? weekly = hasWeek ? "weekly:" + week : null;
        string? monthly = hasDay ? "monthly:" + date.ToString("yyyy-MM", CultureInfo.InvariantCulture) : null;
        foreach (var (name, value) in new[] { ("day", daily), ("week", weekly), ("month", monthly) })
        {
            command.Parameters.AddWithValue("$" + name, value is null ? DBNull.Value : "npc:" + value);
            command.Parameters.AddWithValue("$i" + name, value is null ? DBNull.Value : "npc:integration:" + value);
        }
        var rows = new List<NpcQuotaCount>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetInt32(0), checked((uint)reader.GetInt64(1)), (uint)Math.Min(uint.MaxValue, reader.GetInt64(2))));
        if (carry is { Count: > 0 })
        {
            reader.Close();
            AddCarryDisplay(db, account, character, rows, carry);
        }
        return rows;
    }
}
