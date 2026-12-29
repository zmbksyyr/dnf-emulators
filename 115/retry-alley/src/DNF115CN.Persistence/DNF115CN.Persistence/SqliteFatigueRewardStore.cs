using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record FatigueRewardState(uint Used, bool Claimed);
public sealed record FatigueRewardClaim(bool Success, string Status, FatigueRewardState State);

/// <summary>Local account/day policy. Progress and delivery share their owning database transactions.</summary>
public sealed class SqliteFatigueRewardStore(SqliteConnectionFactory factory)
{
    internal const string Schema = """
        CREATE TABLE account_fatigue_reward(
            account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            day TEXT NOT NULL CHECK(length(day)=10),
            used INTEGER NOT NULL CHECK(used BETWEEN 0 AND 4294967295),
            claimed_at INTEGER,
            claimed_by INTEGER REFERENCES character(character_id),
            PRIMARY KEY(account_id,day),
            CHECK((claimed_at IS NULL)=(claimed_by IS NULL)));
        """;

    public FatigueRewardState Read(long account, string day)
    {
        ValidateDay(day);
        using var db = factory.Open();
        return Read(db, null, account, day);
    }

    private static FatigueRewardState Read(SqliteConnection db, SqliteTransaction? tx, long account, string day)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT used,claimed_at IS NOT NULL FROM account_fatigue_reward WHERE account_id=$a AND day=$day";
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$day", day);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new(checked((uint)reader.GetInt64(0)), reader.GetBoolean(1)) : new(0, false);
    }

    internal static void Add(SqliteConnection db, SqliteTransaction tx, long account, string day, ushort amount)
    {
        if (amount == 0) return;
        ValidateDay(day);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT INTO account_fatigue_reward(account_id,day,used)
            SELECT account_id,$day,$used FROM account WHERE account_id=$a
            ON CONFLICT(account_id,day) DO UPDATE SET used=MIN(4294967295,account_fatigue_reward.used+excluded.used);
            """;
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$day", day);
        command.Parameters.AddWithValue("$used", amount);
        if (command.ExecuteNonQuery() != 1) throw new InvalidDataException("Fatigue reward account missing");
    }

    public FatigueRewardClaim Claim(long account, long character, string day, uint threshold,
        IReadOnlyList<MailAttachment> attachments, string sender, string message, long now, long expires)
    {
        ValidateDay(day);
        if (threshold == 0 || now < 0 || expires <= now) throw new ArgumentException("Invalid fatigue claim policy");
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var owner = db.CreateCommand();
        owner.Transaction = tx;
        owner.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$a AND character_id=$c";
        owner.Parameters.AddWithValue("$a", account);
        owner.Parameters.AddWithValue("$c", character);
        var state = Read(db, tx, account, day);
        if (Convert.ToInt64(owner.ExecuteScalar()) != 1) return new(false, "character-missing", state);
        if (state.Claimed) return new(false, "already-claimed", state);
        if (state.Used < threshold) return new(false, "insufficient-fatigue", state);
        var request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"cn115:fatigue-reward:{account}:{day}")).AsSpan(0, 16));
        // [SERVER_POLICY] One delivery per account/day, to the character making the first successful claim.
        if (!SqliteInventoryStore.QueueMail(db, tx, account, character, request, sender, attachments, now, expires, message))
            return new(false, "delivery-rejected", state);
        using var update = db.CreateCommand();
        update.Transaction = tx;
        update.CommandText = "UPDATE account_fatigue_reward SET claimed_at=$now,claimed_by=$c WHERE account_id=$a AND day=$day AND claimed_at IS NULL";
        update.Parameters.AddWithValue("$a", account);
        update.Parameters.AddWithValue("$c", character);
        update.Parameters.AddWithValue("$day", day);
        update.Parameters.AddWithValue("$now", now);
        if (update.ExecuteNonQuery() != 1) throw new InvalidDataException("Fatigue reward claim conflict");
        tx.Commit();
        return new(true, "delivered", state with { Claimed = true });
    }

    private static void ValidateDay(string day)
    {
        if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new ArgumentException("Invalid fatigue reward day", nameof(day));
    }
}
