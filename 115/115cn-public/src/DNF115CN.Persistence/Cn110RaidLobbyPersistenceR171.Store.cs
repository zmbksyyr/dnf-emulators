#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110RaidApplicationR171(
    long ApplicantAccount, long ApplicantCharacter,
    long LeaderAccount, long LeaderCharacter,
    byte[] Profile, long ExpiresUnixMilliseconds, byte[] Identity);

public sealed partial class SqliteInventoryStore
{
    private const string RaidLobbyContentR171 = "cn110-raid-lobby-r171";
    private static readonly string RaidLobbyRulesR171 = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes("cn110-raid-lobby-r171-v1"))).ToLowerInvariant();

    public bool SaveRaidLobbyR171(Guid lobby, byte[] payload, IReadOnlyList<(long Account, long Character)> members)
    {
        if (lobby == Guid.Empty || payload.Length is < 1 or > 2097152 || members.Count is < 1 or > 64 ||
            members.Any(member => member.Account < 0 || member.Character <= 0) ||
            members.Select(member => member.Account).Distinct().Count() != members.Count ||
            members.Select(member => member.Character).Distinct().Count() != members.Count)
            return false;

        string id = "raid-lobby-r171-" + lobby.ToString("N");
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using (SqliteCommand collision = Command(db, tx, """
            SELECT EXISTS(
              SELECT 1 FROM special_dungeon_member m JOIN special_dungeon_run r USING(run_id)
              WHERE r.closed=0 AND r.content=$content AND r.run_id<>$run
                AND m.character_id IN (SELECT value FROM json_each($characters)))
            """, ("$content", RaidLobbyContentR171), ("$run", id),
            ("$characters", JsonSerializer.Serialize(members.Select(member => member.Character).ToArray()))))
            if (Convert.ToInt32(collision.ExecuteScalar()) != 0) return false;

        using (SqliteCommand upsert = Command(db, tx, """
            INSERT INTO special_dungeon_run(run_id,content,rules_hash,revision,payload,closed)
            VALUES($run,$content,$rules,0,$payload,0)
            ON CONFLICT(run_id) DO UPDATE SET revision=revision+1,payload=excluded.payload
            WHERE content=excluded.content AND rules_hash=excluded.rules_hash AND closed=0
            """, ("$run", id), ("$content", RaidLobbyContentR171),
            ("$rules", RaidLobbyRulesR171), ("$payload", payload)))
            if (upsert.ExecuteNonQuery() != 1) return false;

        using (SqliteCommand clear = Command(db, tx,
                   "DELETE FROM special_dungeon_member WHERE run_id=$run", ("$run", id)))
            clear.ExecuteNonQuery();
        foreach ((long account, long character) in members)
        {
            using SqliteCommand insert = Command(db, tx, """
                INSERT INTO special_dungeon_member(run_id,character_id,account_id,active)
                SELECT $run,$character,$account,0
                WHERE EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)
                """, ("$run", id), ("$character", character), ("$account", account));
            if (insert.ExecuteNonQuery() != 1) return false;
        }
        tx.Commit();
        return true;
    }

    public byte[]? FindRaidLobbyR171(long account, long character)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = Command(db, null, """
            SELECT r.payload FROM special_dungeon_run r
            JOIN special_dungeon_member m USING(run_id)
            WHERE r.content=$content AND r.rules_hash=$rules AND r.closed=0
              AND m.account_id=$account AND m.character_id=$character
            ORDER BY r.revision DESC LIMIT 1
            """, ("$content", RaidLobbyContentR171), ("$rules", RaidLobbyRulesR171),
            ("$account", account), ("$character", character));
        return command.ExecuteScalar() as byte[];
    }

    public int CloseStaleRaidLobbiesR1737(long account, long character)
    {
        if (account < 0 || character <= 0) return 0;
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = Command(db, null, """
            UPDATE special_dungeon_run SET revision=revision+1,closed=1
            WHERE content=$content AND rules_hash=$rules AND closed=0
              AND run_id IN (
                SELECT run_id FROM special_dungeon_member
                WHERE account_id=$account AND character_id=$character)
            """, ("$content", RaidLobbyContentR171), ("$rules", RaidLobbyRulesR171),
            ("$account", account), ("$character", character));
        return command.ExecuteNonQuery();
    }

    public bool CloseRaidLobbyR171(Guid lobby)
    {
        if (lobby == Guid.Empty) return false;
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = Command(db, null, """
            UPDATE special_dungeon_run SET revision=revision+1,closed=1
            WHERE run_id=$run AND content=$content AND rules_hash=$rules AND closed=0
            """, ("$run", "raid-lobby-r171-" + lobby.ToString("N")),
            ("$content", RaidLobbyContentR171), ("$rules", RaidLobbyRulesR171));
        return command.ExecuteNonQuery() is 0 or 1;
    }

    public void CloseRaidLobbyKeyR171(uint key)
    {
        if (key == 0) return;
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = Command(db, null, """
            UPDATE special_dungeon_run SET revision=revision+1,closed=1
            WHERE content=$content AND rules_hash=$rules AND closed=0
              AND json_extract(CAST(payload AS TEXT),'$.Key')=$key
            """, ("$content", RaidLobbyContentR171), ("$rules", RaidLobbyRulesR171),
            ("$key", (long)key));
        command.ExecuteNonQuery();
    }

    public bool SaveRaidApplicationR171(Guid lobby, Cn110RaidApplicationR171 application)
    {
        if (lobby == Guid.Empty || application.ApplicantAccount < 0 || application.ApplicantCharacter <= 0 ||
            application.LeaderAccount < 0 || application.LeaderCharacter <= 0 ||
            application.Profile.Length == 0 || application.Identity.Length == 0 ||
            application.ExpiresUnixMilliseconds <= 0) return false;
        string id = "raid-lobby-r171-" + lobby.ToString("N");
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(application);
        byte[] hash = SHA256.HashData(application.Identity);
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = Command(db, null, """
            INSERT INTO special_dungeon_receipt(run_id,operation_key,request_hash,revision,response)
            SELECT $run,$key,$hash,revision,$payload FROM special_dungeon_run
            WHERE run_id=$run AND content=$content AND rules_hash=$rules AND closed=0
            ON CONFLICT(run_id,operation_key) DO UPDATE SET
              request_hash=excluded.request_hash,revision=excluded.revision,response=excluded.response
            """, ("$run", id), ("$key", "application:" + application.ApplicantCharacter),
            ("$hash", hash), ("$payload", payload), ("$content", RaidLobbyContentR171),
            ("$rules", RaidLobbyRulesR171));
        return command.ExecuteNonQuery() == 1;
    }

    public IReadOnlyList<Cn110RaidApplicationR171> RaidApplicationsR171(Guid lobby)
    {
        var result = new List<Cn110RaidApplicationR171>();
        if (lobby == Guid.Empty) return result;
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = Command(db, null, """
            SELECT q.response FROM special_dungeon_receipt q JOIN special_dungeon_run r USING(run_id)
            WHERE r.run_id=$run AND r.content=$content AND r.rules_hash=$rules AND r.closed=0
              AND q.operation_key LIKE 'application:%'
            ORDER BY q.operation_key
            """, ("$run", "raid-lobby-r171-" + lobby.ToString("N")),
            ("$content", RaidLobbyContentR171), ("$rules", RaidLobbyRulesR171));
        using SqliteDataReader rows = command.ExecuteReader();
        while (rows.Read())
        {
            Cn110RaidApplicationR171? application =
                JsonSerializer.Deserialize<Cn110RaidApplicationR171>((byte[])rows[0]);
            if (application is not null) result.Add(application);
        }
        return result;
    }

    public void RemoveRaidApplicationR171(Guid lobby, long applicant)
    {
        if (lobby == Guid.Empty || applicant <= 0) return;
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = Command(db, null,
            "DELETE FROM special_dungeon_receipt WHERE run_id=$run AND operation_key=$key",
            ("$run", "raid-lobby-r171-" + lobby.ToString("N")),
            ("$key", "application:" + applicant));
        command.ExecuteNonQuery();
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql,
        params (string Name, object Value)[] parameters)
    {
        SqliteCommand command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return command;
    }
}
