#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record SubjugationPartyIntent(
    string RunId,
    string Content,
    string Day,
    int Stage,
    int StageCount,
    uint Dungeon,
    string AdmissionHash,
    SubjugationSeat[] Roster);

public sealed record SubjugationPartyReadyState(
    string RunId,
    long[] ReadyCharacters,
    bool AllReady,
    int Revision);

public sealed record SubjugationPartyQuoteMember(long Account, long Character, string QuoteHash);

public sealed record SubjugationPartyQuote(
    string RunId,
    string AdmissionHash,
    SubjugationPartyQuoteMember[] Members);

/// <summary>
/// Durable, inactive admission intent for the future shared Anton/Luke run.
/// Members are deliberately stored with active=0: this records the exact
/// roster/admission snapshot without blocking the existing ordinary-dungeon
/// path or pretending that every member has paid and entered.
/// </summary>
public sealed partial class Cn110SubjugationPartyIntentStore(SqliteConnectionFactory factory)
{
    private const string RulesText = "cn110-subjugation-party-intent-v1";
    private static readonly string RulesHash = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(RulesText))).ToLowerInvariant();

    public string RulesFingerprint => RulesHash;

    public string ContentName(string progressContent) => Content(progressContent);

    public bool Reserve(string runId, uint dungeon, SubjugationProgress progress, byte[] admissionIdentity)
    {
        Validate(runId, dungeon, progress, admissionIdentity);
        SubjugationSeat[] roster = progress.EntryRoster!;
        string admissionHash = Convert.ToHexString(SHA256.HashData(admissionIdentity));
        var intent = new SubjugationPartyIntent(runId, progress.Content, progress.Day,
            progress.Stage, progress.StageCount, dungeon, admissionHash, roster);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(intent);
        byte[] requestHash = SHA256.HashData(admissionIdentity);
        string content = Content(progress.Content);

        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);

        using (SqliteCommand existing = Statement(db, tx, """
            SELECT content,rules_hash,payload,closed FROM special_dungeon_run WHERE run_id=$r
            """, ("$r", runId)))
        using (SqliteDataReader reader = existing.ExecuteReader())
        {
            if (reader.Read())
            {
                if (reader.GetString(0) != content || reader.GetString(1) != RulesHash ||
                    reader.GetBoolean(3) || !((byte[])reader[2]).AsSpan().SequenceEqual(payload))
                    return false;
                reader.Close();
                return ReplayMatches(db, tx, runId, roster, requestHash);
            }
        }

        foreach (SubjugationSeat seat in roster)
        {
            using SqliteCommand owner = Statement(db, tx, """
                SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
                """, ("$a", seat.Account), ("$c", seat.Character));
            if (Convert.ToInt32(owner.ExecuteScalar()) != 1) return false;

            // Snapshot only while every frozen member is still free.  The rows
            // inserted below remain inactive and therefore do not reserve or
            // consume gameplay ownership by themselves.
            using SqliteCommand occupied = Statement(db, tx, """
                SELECT EXISTS(SELECT 1 FROM special_dungeon_member WHERE character_id=$c AND active=1)
                    OR EXISTS(SELECT 1 FROM character_adventure_state WHERE character_id=$c AND closed=0)
                """, ("$c", seat.Character));
            if (Convert.ToInt32(occupied.ExecuteScalar()) != 0) return false;
        }

        using (SqliteCommand insert = Statement(db, tx, """
            INSERT INTO special_dungeon_run(run_id,content,rules_hash,revision,payload,closed)
            VALUES($r,$content,$hash,0,$payload,0)
            """, ("$r", runId), ("$content", content), ("$hash", RulesHash), ("$payload", payload)))
            if (insert.ExecuteNonQuery() != 1) return false;

        foreach (SubjugationSeat seat in roster)
        {
            using SqliteCommand member = Statement(db, tx, """
                INSERT INTO special_dungeon_member(run_id,character_id,account_id,active)
                VALUES($r,$c,$a,0)
                """, ("$r", runId), ("$c", seat.Character), ("$a", seat.Account));
            if (member.ExecuteNonQuery() != 1) return false;
        }

        using (SqliteCommand receipt = Statement(db, tx, """
            INSERT INTO special_dungeon_receipt(run_id,operation_key,request_hash,revision,response)
            VALUES($r,'party-intent',$request,0,X'01')
            """, ("$r", runId), ("$request", requestHash)))
            if (receipt.ExecuteNonQuery() != 1) return false;

        tx.Commit();
        return true;
    }

    public SubjugationPartyIntent? Find(long account, long character, string runId)
    {
        if (!ValidRun(runId) || account < 0 || character <= 0) return null;
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT r.payload FROM special_dungeon_run r
            JOIN special_dungeon_member m USING(run_id)
            WHERE r.run_id=$r AND r.rules_hash=$hash AND r.closed=0
                AND m.account_id=$a AND m.character_id=$c AND m.active=0
            """;
        command.Parameters.AddWithValue("$r", runId);
        command.Parameters.AddWithValue("$hash", RulesHash);
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        return command.ExecuteScalar() is byte[] payload
            ? JsonSerializer.Deserialize<SubjugationPartyIntent>(payload)
            : null;
    }

    /// <summary>
    /// Persists the exact per-member economy quote hashes against the inactive
    /// roster.  This does not charge resources or activate any member.  A
    /// replay is accepted only when the whole quote is byte-identical.
    /// </summary>
    public bool SaveQuote(long account, long character, string runId,
        byte[] admissionIdentity, SubjugationPartyQuoteMember[] members)
    {
        if (!ValidRun(runId) || account < 0 || character <= 0 ||
            admissionIdentity.Length is 0 or > 65536 || members.Length is < 2 or > 8 ||
            members.Any(m => m.Account < 0 || m.Character <= 0 ||
                m.QuoteHash.Length != 64 || !m.QuoteHash.All(Uri.IsHexDigit)) ||
            members.Select(m => m.Account).Distinct().Count() != members.Length ||
            members.Select(m => m.Character).Distinct().Count() != members.Length)
            return false;

        string admissionHash = Convert.ToHexString(SHA256.HashData(admissionIdentity));
        var quote = new SubjugationPartyQuote(runId, admissionHash,
            members.OrderBy(m => m.Character).ToArray());
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(quote);
        byte[] requestHash = SHA256.HashData(payload);

        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        SubjugationPartyIntent? intent = LoadIntent(db, tx, runId, account, character);
        if (intent is null || intent.AdmissionHash != admissionHash ||
            !intent.Roster.OrderBy(v => v.Character).Select(v => (v.Account, v.Character))
                .SequenceEqual(quote.Members.Select(v => (v.Account, v.Character))))
            return false;

        using SqliteCommand prior = Statement(db, tx, """
            SELECT request_hash,response FROM special_dungeon_receipt
            WHERE run_id=$r AND operation_key='party-economy-quote'
            """, ("$r", runId));
        using SqliteDataReader reader = prior.ExecuteReader();
        if (reader.Read())
            return ((byte[])reader[0]).AsSpan().SequenceEqual(requestHash) &&
                ((byte[])reader[1]).AsSpan().SequenceEqual(payload);
        reader.Close();

        using SqliteCommand insert = Statement(db, tx, """
            INSERT INTO special_dungeon_receipt(run_id,operation_key,request_hash,revision,response)
            SELECT $r,'party-economy-quote',$request,revision,$response
            FROM special_dungeon_run WHERE run_id=$r AND rules_hash=$hash AND closed=0
            """, ("$r", runId), ("$request", requestHash), ("$response", payload), ("$hash", RulesHash));
        if (insert.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    public SubjugationPartyQuote? Quote(long account, long character, string runId)
    {
        if (!ValidRun(runId) || account < 0 || character <= 0) return null;
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT p.response FROM special_dungeon_receipt p
            JOIN special_dungeon_run r USING(run_id)
            JOIN special_dungeon_member m USING(run_id)
            WHERE p.run_id=$r AND p.operation_key='party-economy-quote'
              AND r.rules_hash=$hash AND r.closed=0
              AND m.account_id=$a AND m.character_id=$c AND m.active=0
            """;
        command.Parameters.AddWithValue("$r", runId);
        command.Parameters.AddWithValue("$hash", RulesHash);
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        return command.ExecuteScalar() is byte[] payload
            ? JsonSerializer.Deserialize<SubjugationPartyQuote>(payload)
            : null;
    }

    public bool Abort(long account, long character, string runId)
    {
        if (!ValidRun(runId) || account < 0 || character <= 0) return false;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand command = Statement(db, tx, """
            UPDATE special_dungeon_run SET closed=1,revision=revision+1
            WHERE run_id=$r AND rules_hash=$hash AND closed=0
              AND EXISTS(SELECT 1 FROM special_dungeon_member m
                WHERE m.run_id=$r AND m.account_id=$a AND m.character_id=$c AND m.active=0)
              AND NOT EXISTS(SELECT 1 FROM special_dungeon_member m
                WHERE m.run_id=$r AND m.active=1)
              AND NOT EXISTS(SELECT 1 FROM special_dungeon_receipt p
                WHERE p.run_id=$r AND p.operation_key='party-entry')
            """, ("$r", runId), ("$hash", RulesHash), ("$a", account), ("$c", character));
        if (command.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    /// <summary>
    /// Records one frozen member's readiness without activating the run or
    /// charging any resource.  The admission identity must be exactly the one
    /// used to create the intent.  When the last member confirms, an all-ready
    /// marker and the run revision advance in the same transaction.
    /// </summary>
    public bool ConfirmReady(long account, long character, string runId,
        byte[] admissionIdentity, out bool allReady)
    {
        allReady = false;
        if (!ValidRun(runId) || account < 0 || character <= 0 ||
            admissionIdentity.Length is 0 or > 65536)
            return false;

        byte[] admissionHash = SHA256.HashData(admissionIdentity);
        string admissionHex = Convert.ToHexString(admissionHash);
        byte[] readyHash = ReadyHash(runId, account, character, admissionHex);
        string key = ReadyKey(character);

        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        SubjugationPartyIntent? intent = LoadIntent(db, tx, runId, account, character);
        if (intent is null || intent.AdmissionHash != admissionHex) return false;

        using (SqliteCommand root = Statement(db, tx, """
            SELECT request_hash FROM special_dungeon_receipt
            WHERE run_id=$r AND operation_key='party-intent'
            """, ("$r", runId)))
            if (root.ExecuteScalar() is not byte[] saved || !saved.AsSpan().SequenceEqual(admissionHash))
                return false;

        using (SqliteCommand prior = Statement(db, tx, """
            SELECT request_hash FROM special_dungeon_receipt
            WHERE run_id=$r AND operation_key=$k
            """, ("$r", runId), ("$k", key)))
        {
            object? value = prior.ExecuteScalar();
            if (value is byte[] previous)
            {
                if (!previous.AsSpan().SequenceEqual(readyHash)) return false;
            }
            else
            {
                using SqliteCommand insert = Statement(db, tx, """
                    INSERT INTO special_dungeon_receipt(run_id,operation_key,request_hash,revision,response)
                    SELECT $r,$k,$request,revision,X'01' FROM special_dungeon_run
                    WHERE run_id=$r AND rules_hash=$hash AND closed=0
                    """, ("$r", runId), ("$k", key), ("$request", readyHash), ("$hash", RulesHash));
                if (insert.ExecuteNonQuery() != 1) return false;
            }
        }

        int ready = ReadyCount(db, tx, runId);
        if (ready < 0 || ready > intent.Roster.Length) return false;
        if (ready == intent.Roster.Length)
        {
            byte[] completeHash = CompleteHash(intent);
            using SqliteCommand complete = Statement(db, tx, """
                INSERT OR IGNORE INTO special_dungeon_receipt(run_id,operation_key,request_hash,revision,response)
                SELECT $r,'party-ready-all',$request,revision+1,X'01' FROM special_dungeon_run
                WHERE run_id=$r AND rules_hash=$hash AND closed=0
                """, ("$r", runId), ("$request", completeHash), ("$hash", RulesHash));
            int inserted = complete.ExecuteNonQuery();
            if (inserted == 1)
            {
                using SqliteCommand advance = Statement(db, tx, """
                    UPDATE special_dungeon_run SET revision=revision+1
                    WHERE run_id=$r AND rules_hash=$hash AND closed=0
                    """, ("$r", runId), ("$hash", RulesHash));
                if (advance.ExecuteNonQuery() != 1) return false;
            }
            else
            {
                using SqliteCommand existing = Statement(db, tx, """
                    SELECT request_hash FROM special_dungeon_receipt
                    WHERE run_id=$r AND operation_key='party-ready-all'
                    """, ("$r", runId));
                if (existing.ExecuteScalar() is not byte[] previous ||
                    !previous.AsSpan().SequenceEqual(completeHash)) return false;
            }
            allReady = true;
        }

        tx.Commit();
        return true;
    }

    public bool CancelReady(long account, long character, string runId)
    {
        if (!ValidRun(runId) || account < 0 || character <= 0) return false;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand command = Statement(db, tx, """
            DELETE FROM special_dungeon_receipt
            WHERE run_id=$r AND operation_key=$k
              AND EXISTS(SELECT 1 FROM special_dungeon_run
                WHERE run_id=$r AND rules_hash=$hash AND closed=0)
              AND EXISTS(SELECT 1 FROM special_dungeon_member
                WHERE run_id=$r AND account_id=$a AND character_id=$c AND active=0)
              AND NOT EXISTS(SELECT 1 FROM special_dungeon_receipt
                WHERE run_id=$r AND operation_key='party-ready-all')
            """, ("$r", runId), ("$k", ReadyKey(character)), ("$hash", RulesHash),
            ("$a", account), ("$c", character));
        if (command.ExecuteNonQuery() != 1) return false;
        using SqliteCommand advance = Statement(db, tx, """
            UPDATE special_dungeon_run SET revision=revision+1
            WHERE run_id=$r AND rules_hash=$hash AND closed=0
            """, ("$r", runId), ("$hash", RulesHash));
        if (advance.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    public SubjugationPartyReadyState? ReadyState(long account, long character, string runId)
    {
        if (!ValidRun(runId) || account < 0 || character <= 0) return null;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: true);
        SubjugationPartyIntent? intent = LoadIntent(db, tx, runId, account, character);
        if (intent is null) return null;
        var ready = new List<long>();
        using (SqliteCommand command = Statement(db, tx, """
            SELECT m.character_id FROM special_dungeon_member m
            JOIN special_dungeon_receipt p ON p.run_id=m.run_id
              AND p.operation_key='party-ready:' || m.character_id
            WHERE m.run_id=$r AND m.active=0 ORDER BY m.character_id
            """, ("$r", runId)))
        using (SqliteDataReader reader = command.ExecuteReader())
            while (reader.Read()) ready.Add(reader.GetInt64(0));
        using SqliteCommand metadata = Statement(db, tx, """
            SELECT revision,EXISTS(SELECT 1 FROM special_dungeon_receipt
              WHERE run_id=$r AND operation_key='party-ready-all')
            FROM special_dungeon_run WHERE run_id=$r AND rules_hash=$hash AND closed=0
            """, ("$r", runId), ("$hash", RulesHash));
        using SqliteDataReader state = metadata.ExecuteReader();
        if (!state.Read()) return null;
        return new SubjugationPartyReadyState(runId, ready.ToArray(), state.GetBoolean(1), state.GetInt32(0));
    }

    public bool AcknowledgeDeparture(long account, long character, string runId)
    {
        if (!ValidRun(runId) || account < 0 || character <= 0) return false;
        string key = $"party-departure:{character}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{runId}|{account}|{character}|departure"));
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using (SqliteCommand replay = Statement(db, tx, """
            SELECT request_hash FROM special_dungeon_receipt
            WHERE run_id=$r AND operation_key=$k
            """, ("$r", runId), ("$k", key)))
            if (replay.ExecuteScalar() is byte[] prior)
                return prior.AsSpan().SequenceEqual(hash);
        using (SqliteCommand release = Statement(db, tx, """
            UPDATE special_dungeon_member SET active=0
            WHERE run_id=$r AND account_id=$a AND character_id=$c AND active=1
              AND EXISTS(SELECT 1 FROM special_dungeon_receipt
                WHERE run_id=$r AND operation_key='party-settlement')
            """, ("$r", runId), ("$a", account), ("$c", character)))
            if (release.ExecuteNonQuery() != 1) return false;
        using (SqliteCommand receipt = Statement(db, tx, """
            INSERT INTO special_dungeon_receipt(run_id,operation_key,request_hash,revision,response)
            SELECT $r,$k,$hash,revision+1,X'01' FROM special_dungeon_run
            WHERE run_id=$r AND closed=0
            """, ("$r", runId), ("$k", key), ("$hash", hash)))
            if (receipt.ExecuteNonQuery() != 1) return false;
        using (SqliteCommand advance = Statement(db, tx, """
            UPDATE special_dungeon_run SET revision=revision+1,
              closed=CASE WHEN NOT EXISTS(SELECT 1 FROM special_dungeon_member
                WHERE run_id=$r AND active=1) THEN 1 ELSE 0 END
            WHERE run_id=$r AND closed=0
            """, ("$r", runId)))
            if (advance.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    private static SubjugationPartyIntent? LoadIntent(SqliteConnection db, SqliteTransaction tx,
        string runId, long account, long character)
    {
        using SqliteCommand command = Statement(db, tx, """
            SELECT r.payload FROM special_dungeon_run r
            JOIN special_dungeon_member m USING(run_id)
            WHERE r.run_id=$r AND r.rules_hash=$hash AND r.closed=0
              AND m.account_id=$a AND m.character_id=$c AND m.active=0
            """, ("$r", runId), ("$hash", RulesHash), ("$a", account), ("$c", character));
        return command.ExecuteScalar() is byte[] payload
            ? JsonSerializer.Deserialize<SubjugationPartyIntent>(payload)
            : null;
    }

    private static int ReadyCount(SqliteConnection db, SqliteTransaction tx, string runId)
    {
        using SqliteCommand command = Statement(db, tx, """
            SELECT count(*) FROM special_dungeon_member m
            JOIN special_dungeon_receipt p ON p.run_id=m.run_id
              AND p.operation_key='party-ready:' || m.character_id
            WHERE m.run_id=$r AND m.active=0
            """, ("$r", runId));
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static string ReadyKey(long character) => $"party-ready:{character}";

    private static byte[] ReadyHash(string runId, long account, long character, string admissionHash) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{runId}|{account}|{character}|{admissionHash}"));

    private static byte[] CompleteHash(SubjugationPartyIntent intent) => SHA256.HashData(
        Encoding.UTF8.GetBytes($"{intent.RunId}|{intent.AdmissionHash}|{string.Join(',', intent.Roster.OrderBy(v => v.Character).Select(v => $"{v.Account}:{v.Character}"))}"));

    private static bool ReplayMatches(SqliteConnection db, SqliteTransaction tx, string runId,
        SubjugationSeat[] roster, byte[] requestHash)
    {
        using SqliteCommand receipt = Statement(db, tx, """
            SELECT request_hash FROM special_dungeon_receipt
            WHERE run_id=$r AND operation_key='party-intent'
            """, ("$r", runId));
        if (receipt.ExecuteScalar() is not byte[] saved || !saved.AsSpan().SequenceEqual(requestHash))
            return false;
        using SqliteCommand members = Statement(db, tx, """
            SELECT account_id,character_id,active FROM special_dungeon_member
            WHERE run_id=$r ORDER BY character_id
            """, ("$r", runId));
        using SqliteDataReader reader = members.ExecuteReader();
        var found = new System.Collections.Generic.List<(long Account,long Character)>();
        while (reader.Read())
        {
            if (reader.GetBoolean(2)) return false;
            found.Add((reader.GetInt64(0), reader.GetInt64(1)));
        }
        return found.OrderBy(v => v.Character).SequenceEqual(
            roster.Select(v => (v.Account, v.Character)).OrderBy(v => v.Character));
    }

    private static void Validate(string runId, uint dungeon, SubjugationProgress progress, byte[] identity)
    {
        progress.Validate();
        if (!ValidRun(runId) || dungeon == 0 || identity.Length is 0 or > 65536 ||
            progress.EntryRoster is not { Length: >= 2 and <= 8 })
            throw new ArgumentException("Invalid subjugation party intent");
    }

    private static bool ValidRun(string runId) =>
        Guid.TryParseExact(runId, "N", out Guid id) && id != Guid.Empty;

    private static string Content(string progressContent) => progressContent switch
    {
        "subjugation:anton" => "subjugation-party:anton",
        "subjugation:luke" => "subjugation-party:luke",
        _ => throw new InvalidDataException("Unsupported subjugation party content")
    };

    private static SqliteCommand Statement(SqliteConnection db, SqliteTransaction tx, string sql,
        params (string Name, object Value)[] parameters)
    {
        SqliteCommand command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        return command;
    }
}
