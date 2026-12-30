#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class Cn110CardClaimDeliveryStoreR286(SqliteConnectionFactory factory)
{
    private const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_card_claim_delivery_r286(
          run_id TEXT NOT NULL,
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          claim_type INTEGER NOT NULL CHECK(claim_type IN(0,1)),
          rules_hash TEXT NOT NULL CHECK(length(rules_hash)=64),
          response_op INTEGER NOT NULL CHECK(response_op IN(70,71)),
          response BLOB NOT NULL CHECK(length(response) BETWEEN 1 AND 65536),
          delivered INTEGER NOT NULL CHECK(delivered IN(0,1)),
          PRIMARY KEY(run_id,character_id,claim_type));
        CREATE INDEX IF NOT EXISTS ix_cn110_card_claim_delivery_r286_owner
          ON cn110_card_claim_delivery_r286(account_id,character_id,delivered);
        """;

    public sealed record Receipt(
        string RunId, long Account, long Character, int ClaimType,
        string RulesHash, ushort ResponseOp, byte[] Response, bool Delivered);

    public void Save(Receipt value) => SaveCore(value, keepFreeTrigger: false);

    // C70 and manual C71/C1426 can both refer to the same free inventory
    // grant. Keep its first wire reply; a different trigger cannot ack it.
    public bool QueueForDelivery(Receipt value)
    {
        if (value.Delivered) throw new ArgumentException("Cannot queue a delivered receipt");
        return SaveCore(value, keepFreeTrigger: true);
    }

    private bool SaveCore(Receipt value, bool keepFreeTrigger)
    {
        Validate(value);
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        Ensure(db, tx);
        using SqliteCommand command = Command(db, tx, """
            INSERT INTO cn110_card_claim_delivery_r286(
              run_id,account_id,character_id,claim_type,rules_hash,response_op,response,delivered)
            VALUES($run,$account,$character,$type,$rules,$op,$response,$delivered)
            ON CONFLICT(run_id,character_id,claim_type) DO UPDATE SET
              delivered=MAX(delivered,excluded.delivered)
            WHERE account_id=excluded.account_id AND rules_hash=excluded.rules_hash
              AND ((response_op=excluded.response_op AND response=excluded.response)
                OR ($keep=1 AND claim_type=0 AND response_op<>excluded.response_op))
            RETURNING response_op;
            """);
        Bind(command, value);
        command.Parameters.AddWithValue("$keep", keepFreeTrigger ? 1 : 0);
        if (command.ExecuteScalar() is not long responseOp)
            throw new InvalidDataException("R286 card delivery receipt diverged");
        tx.Commit();
        return responseOp == value.ResponseOp;
    }

    public IReadOnlyList<Receipt> Pending(long account, long character)
    {
        using SqliteConnection db = factory.Open();
        Ensure(db, null);
        using SqliteCommand command = Command(db, null, """
            SELECT run_id,claim_type,rules_hash,response_op,response
            FROM cn110_card_claim_delivery_r286
            WHERE account_id=$account AND character_id=$character AND delivered=0
            ORDER BY run_id,claim_type;
            """);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        using SqliteDataReader row = command.ExecuteReader();
        var result = new List<Receipt>();
        while (row.Read())
        {
            var receipt = new Receipt(row.GetString(0), account, character, row.GetInt32(1),
                row.GetString(2), checked((ushort)row.GetInt32(3)), (byte[])row[4], false);
            Validate(receipt);
            result.Add(receipt);
        }
        return result;
    }

    public bool Acknowledge(long account, long character, string runId, int claimType)
    {
        using SqliteConnection db = factory.Open();
        Ensure(db, null);
        using SqliteCommand command = Command(db, null, """
            UPDATE cn110_card_claim_delivery_r286 SET delivered=1
            WHERE run_id=$run AND account_id=$account AND character_id=$character
              AND claim_type=$type AND delivered=0;
            """);
        command.Parameters.AddWithValue("$run", runId);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$type", claimType);
        return command.ExecuteNonQuery() is 0 or 1;
    }

    private static void Validate(Receipt value)
    {
        if (!Guid.TryParseExact(value.RunId, "N", out Guid id) || id == Guid.Empty ||
            value.Account <= 0 || value.Character <= 0 || value.ClaimType is < 0 or > 1 ||
            value.RulesHash.Length != 64 || value.ResponseOp is not (70 or 71) ||
            (value.ClaimType == 1 && value.ResponseOp != 71) ||
            value.Response.Length is < 1 or > 65536)
            throw new ArgumentException("Invalid R286 card delivery receipt");
    }

    private static void Bind(SqliteCommand command, Receipt value)
    {
        command.Parameters.AddWithValue("$run", value.RunId);
        command.Parameters.AddWithValue("$account", value.Account);
        command.Parameters.AddWithValue("$character", value.Character);
        command.Parameters.AddWithValue("$type", value.ClaimType);
        command.Parameters.AddWithValue("$rules", value.RulesHash);
        command.Parameters.AddWithValue("$op", value.ResponseOp);
        command.Parameters.AddWithValue("$response", value.Response);
        command.Parameters.AddWithValue("$delivered", value.Delivered ? 1 : 0);
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql)
    {
        SqliteCommand command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        return command;
    }

    private static void Ensure(SqliteConnection db, SqliteTransaction? tx)
    {
        using SqliteCommand command = Command(db, tx, Ddl);
        command.ExecuteNonQuery();
    }
}
