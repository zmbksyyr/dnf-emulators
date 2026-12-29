using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110ClubHonorR27
{
    // CN 1.1.0 event 2721, qqnewreturnevent.evt [member rank].
    private static readonly (int Points, (uint Item, uint Count)[] Rewards)[] Ranks =
    [
        (0, [(490043371, 1)]), (250, [(490043376, 1)]),
        (500, [(490043368, 1), (490043388, 6)]), (750, [(490043380, 1), (490043388, 8)]),
        (1000, [(490043447, 1), (490043388, 16)])
    ];
    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_club_rewards_r27(
            account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
            rank_paid INTEGER NOT NULL CHECK(rank_paid BETWEEN 0 AND 4));
        CREATE TABLE IF NOT EXISTS cn110_club_reminder_r27(
            account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
            removed_at INTEGER NOT NULL CHECK(removed_at>=0));
        """;

    internal static string Deliver(SqliteConnection db, SqliteTransaction tx, long account, long character,
        long points, long now, Func<uint, bool>? canDeliver)
    {
        if (points < 0 || canDeliver == null) return "";
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$a", account);
        cmd.CommandText = "SELECT rank_paid FROM cn110_club_rewards_r27 WHERE account_id=$a";
        int first = Convert.ToInt32(cmd.ExecuteScalar() ?? -1, CultureInfo.InvariantCulture) + 1;
        for (int i = first; i < Ranks.Length && points >= Ranks[i].Points; i++)
        {
            var items = new List<MailAttachment>();
            if (Cn110CommunityMailDeliveryR120.IsQueued(db, tx, account, "club-honor", i, now))
            {
                cmd.CommandText = "INSERT INTO cn110_club_rewards_r27(account_id,rank_paid) VALUES($a,$i) ON CONFLICT(account_id) DO UPDATE SET rank_paid=max(rank_paid,excluded.rank_paid)";
                cmd.Parameters.Clear();
                cmd.Parameters.AddWithValue("$a", account);
                cmd.Parameters.AddWithValue("$i", i);
                cmd.ExecuteNonQuery();
                continue;
            }
            foreach (var (item, count) in Ranks[i].Rewards)
            {
                if (!canDeliver(item)) return " 当前资源缺少档位奖励，已保留补发资格。";
                var state = new byte[212];
                BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), item);
                BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), count);
                items.Add(new(item, count, state, [], []));
            }
            try
            {
                Guid request = Cn110CommunityMailDeliveryR120.Request(account, "club-honor", i);
                if (!SqliteInventoryStore.QueueMail(db, tx, account, character, request, "游乐会", items, now, now + 30L*86400))
                    return " 奖励待补发。";
                Cn110CommunityMailDeliveryR120.SaveQueued(db, tx, account, character, "club-honor", i, request, now);
            }
            catch (InvalidDataException ex) when (ex.Message == "Mailbox is full")
            {
                return " 邮箱已满，奖励待补发。";
            }
            cmd.CommandText = "INSERT INTO cn110_club_rewards_r27(account_id,rank_paid) VALUES($a,$i) ON CONFLICT(account_id) DO UPDATE SET rank_paid=excluded.rank_paid";
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$i", i);
            cmd.ExecuteNonQuery();
        }
        return first < Ranks.Length && points >= Ranks[first].Points ? " 荣誉奖励已寄出。" : "";
    }
}
