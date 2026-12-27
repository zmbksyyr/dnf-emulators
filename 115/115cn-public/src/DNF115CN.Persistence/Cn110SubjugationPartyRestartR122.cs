#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record SubjugationPartyWorldDeathR122(int Room, int Layer, ushort[] Actors);

public sealed record SubjugationPartyWorldR122(
    int Version,
    string RunId,
    uint Dungeon,
    int Room,
    int Layer,
    bool Loaded,
    bool Clear,
    bool Settled,
    byte? EntryDirection,
    SubjugationPartyWorldDeathR122[] Deaths,
    uint MonsterExperience = 0,
    uint BossExperience = 0,
    uint? ClearGold = null,
    bool ClearGoldClaimed = false,
    byte[]? Cards = null);

public sealed record SubjugationPartyRestartMemberR122(
    long Account, long Character, byte Seat, bool Active, bool Departed);

public sealed record SubjugationPartyRestartR122(
    SubjugationPartyIntent Intent,
    SubjugationPartyWorldR122 World,
    SubjugationPartyRestartMemberR122[] Members,
    bool Settled,
    long Revision);

public sealed partial class Cn110SubjugationPartyIntentStore
{
    private const string WorldKeyR122 = "party-world-v1";

    public bool SaveWorldR122(long account, long character, SubjugationPartyWorldR122 world)
    {
        if (account < 0 || character <= 0 || world.Version != 1 ||
            !ValidRun(world.RunId) || world.Dungeon == 0 || world.Room < 0 || world.Layer < -1 ||
            world.Deaths.Length > 4096 || world.Deaths.Any(d => d.Room < 0 || d.Layer < -1 ||
                d.Actors.Length > 65535 || d.Actors.Distinct().Count() != d.Actors.Length) ||
            world.Cards is { Length: > 2097152 })
            return false;

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(world);
        if (payload.Length is 0 or > 2097152) return false;
        byte[] hash = SHA256.HashData(payload);

        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        SubjugationPartyIntent? intent = StrictIntentR122(db, tx, world.RunId);
        if (intent == null || intent.Dungeon != world.Dungeon ||
            !intent.Roster.Any(s => s.Account == account && s.Character == character))
            return false;

        using (SqliteCommand owner = Statement(db, tx, """
            SELECT EXISTS(SELECT 1 FROM special_dungeon_member m
              JOIN special_dungeon_run r USING(run_id)
              WHERE m.run_id=$r AND m.account_id=$a AND m.character_id=$c AND m.active=1
                AND r.rules_hash=$hash AND r.closed=0)
            """, ("$r", world.RunId), ("$a", account), ("$c", character), ("$hash", RulesHash)))
            if (Convert.ToInt32(owner.ExecuteScalar()) != 1) return false;

        bool settled = HasReceiptR122(db, tx, world.RunId, "party-settlement");
        if (world.Settled != settled || (world.Clear == false && settled)) return false;

        using (SqliteCommand checkpoint = Statement(db, tx, """
            INSERT INTO special_dungeon_receipt(run_id,operation_key,request_hash,revision,response)
            SELECT $r,$key,$request,revision+1,$response FROM special_dungeon_run
            WHERE run_id=$r AND rules_hash=$rules AND closed=0
            ON CONFLICT(run_id,operation_key) DO UPDATE SET
              request_hash=excluded.request_hash,
              revision=excluded.revision,
              response=excluded.response
            """, ("$r", world.RunId), ("$key", WorldKeyR122), ("$request", hash),
            ("$response", payload), ("$rules", RulesHash)))
            if (checkpoint.ExecuteNonQuery() != 1) return false;

        using (SqliteCommand advance = Statement(db, tx, """
            UPDATE special_dungeon_run SET revision=revision+1
            WHERE run_id=$r AND rules_hash=$hash AND closed=0
            """, ("$r", world.RunId), ("$hash", RulesHash)))
            if (advance.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    public SubjugationPartyRestartR122? RestartR122(long account, long character, uint dungeon)
    {
        if (account < 0 || character <= 0 || dungeon == 0) return null;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: true);

        string? runId;
        long revision;
        using (SqliteCommand owned = Statement(db, tx, """
            SELECT r.run_id,r.revision FROM special_dungeon_run r
            JOIN special_dungeon_member m USING(run_id)
            WHERE r.rules_hash=$hash AND r.closed=0
              AND m.account_id=$a AND m.character_id=$c AND m.active=1
              AND NOT EXISTS(SELECT 1 FROM special_dungeon_receipt p
                WHERE p.run_id=r.run_id AND p.operation_key='party-departure:' || m.character_id)
            """, ("$hash", RulesHash), ("$a", account), ("$c", character)))
        using (SqliteDataReader row = owned.ExecuteReader())
        {
            if (!row.Read()) return null;
            runId = row.GetString(0);
            revision = row.GetInt64(1);
            if (row.Read()) return null;
        }

        SubjugationPartyIntent? intent = StrictIntentR122(db, tx, runId);
        if (intent == null || intent.Dungeon != dungeon) return null;

        byte[] admission = Convert.FromHexString(intent.AdmissionHash);
        if (!ReceiptHashR122(db, tx, runId, "party-intent", admission) ||
            !ReceiptHashR122(db, tx, runId, "party-entry", admission) ||
            !HasReceiptR122(db, tx, runId, "party-ready-all") ||
            !HasReceiptR122(db, tx, runId, "party-economy-quote"))
            return null;

        var members = new List<SubjugationPartyRestartMemberR122>();
        using (SqliteCommand roster = Statement(db, tx, """
            SELECT m.account_id,m.character_id,m.active,
              EXISTS(SELECT 1 FROM special_dungeon_receipt p
                WHERE p.run_id=m.run_id AND p.operation_key='party-departure:' || m.character_id)
            FROM special_dungeon_member m WHERE m.run_id=$r ORDER BY m.character_id
            """, ("$r", runId)))
        using (SqliteDataReader reader = roster.ExecuteReader())
        {
            while (reader.Read())
            {
                long memberAccount = reader.GetInt64(0);
                long memberCharacter = reader.GetInt64(1);
                bool active = reader.GetBoolean(2);
                bool departed = reader.GetBoolean(3);
                SubjugationSeat? seat = intent.Roster.SingleOrDefault(s =>
                    s.Account == memberAccount && s.Character == memberCharacter);
                if (seat == null || active == departed) return null;
                byte ordinal = checked((byte)Array.IndexOf(intent.Roster, seat));
                members.Add(new(memberAccount, memberCharacter, ordinal, active, departed));
            }
        }
        if (members.Count != intent.Roster.Length ||
            !members.Select(m => (m.Account, m.Character)).ToHashSet().SetEquals(
                intent.Roster.Select(s => (s.Account, s.Character))))
            return null;

        bool settled = HasReceiptR122(db, tx, runId, "party-settlement");
        if (settled)
        {
            using SqliteCommand rewards = Statement(db, tx, """
                SELECT count(*) FROM character_dungeon_run d
                JOIN special_dungeon_member m ON m.character_id=d.character_id
                WHERE m.run_id=$r AND d.run_id=$r AND d.dungeon_id=$d
                """, ("$r", runId), ("$d", dungeon));
            if (Convert.ToInt32(rewards.ExecuteScalar()) != intent.Roster.Length) return null;
        }

        SubjugationPartyWorldR122? world = null;
        using (SqliteCommand saved = Statement(db, tx, """
            SELECT request_hash,response FROM special_dungeon_receipt
            WHERE run_id=$r AND operation_key=$key
            """, ("$r", runId), ("$key", WorldKeyR122)))
        using (SqliteDataReader reader = saved.ExecuteReader())
        {
            if (reader.Read())
            {
                byte[] payload = (byte[])reader[1];
                if (!((byte[])reader[0]).AsSpan().SequenceEqual(SHA256.HashData(payload))) return null;
                world = JsonSerializer.Deserialize<SubjugationPartyWorldR122>(payload);
            }
        }
        world ??= new(1, runId, dungeon, 0, -1, false, false, false, null, []);
        if (world.Version != 1 || world.RunId != runId || world.Dungeon != dungeon ||
            world.Room < 0 || world.Layer < -1 || world.Settled && !settled || !world.Clear && settled)
            return null;
        if (settled && !world.Settled) world = world with { Clear = true, Settled = true };
        return new(intent, world, members.ToArray(), settled, revision);
    }

    private static SubjugationPartyIntent? StrictIntentR122(
        SqliteConnection db, SqliteTransaction tx, string runId)
    {
        using SqliteCommand command = Statement(db, tx, """
            SELECT content,payload FROM special_dungeon_run
            WHERE run_id=$r AND rules_hash=$hash AND closed=0
            """, ("$r", runId), ("$hash", RulesHash));
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        string content = reader.GetString(0);
        SubjugationPartyIntent? intent = JsonSerializer.Deserialize<SubjugationPartyIntent>((byte[])reader[1]);
        if (intent == null || intent.RunId != runId || content != Content(intent.Content) ||
            intent.Roster.Length is < 2 or > 8 ||
            intent.Roster.Select(s => s.Account).Distinct().Count() != intent.Roster.Length ||
            intent.Roster.Select(s => s.Character).Distinct().Count() != intent.Roster.Length ||
            intent.AdmissionHash.Length != 64 || !intent.AdmissionHash.All(Uri.IsHexDigit))
            return null;
        return intent;
    }

    private static bool HasReceiptR122(SqliteConnection db, SqliteTransaction tx,
        string runId, string key)
    {
        using SqliteCommand command = Statement(db, tx, """
            SELECT EXISTS(SELECT 1 FROM special_dungeon_receipt
              WHERE run_id=$r AND operation_key=$key)
            """, ("$r", runId), ("$key", key));
        return Convert.ToInt32(command.ExecuteScalar()) == 1;
    }

    private static bool ReceiptHashR122(SqliteConnection db, SqliteTransaction tx,
        string runId, string key, byte[] expected)
    {
        using SqliteCommand command = Statement(db, tx, """
            SELECT request_hash FROM special_dungeon_receipt
            WHERE run_id=$r AND operation_key=$key
            """, ("$r", runId), ("$key", key));
        return command.ExecuteScalar() is byte[] found && found.AsSpan().SequenceEqual(expected);
    }
}
