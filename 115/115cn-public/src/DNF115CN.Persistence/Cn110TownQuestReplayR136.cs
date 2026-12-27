using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteCharacterStore
{
    public uint? BeginTownTeleportR136(long account, long character, ushort sequence, uint cosmetic)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        EnsureTownQuestR136(command);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.CommandText = "SELECT sequence,cosmetic,expires_at FROM cn110_town_teleport_r136 WHERE account_id=$account AND character_id=$character";
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            if (reader.Read() && reader.GetInt64(2) > now)
                return checked((uint)reader.GetInt64(1));
        }
        command.Parameters.AddWithValue("$sequence", sequence);
        command.Parameters.AddWithValue("$cosmetic", (long)cosmetic);
        command.Parameters.AddWithValue("$expires", checked(now + 15 * 60));
        command.CommandText = """
            INSERT INTO cn110_town_teleport_r136(account_id,character_id,sequence,cosmetic,expires_at)
            SELECT $account,$character,$sequence,$cosmetic,$expires
            WHERE EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$character)
            ON CONFLICT(account_id,character_id) DO UPDATE SET
                sequence=excluded.sequence,cosmetic=excluded.cosmetic,expires_at=excluded.expires_at
            """;
        if (command.ExecuteNonQuery() != 1)
            return null;
        transaction.Commit();
        return cosmetic;
    }

    public uint? PendingTownTeleportR136(long account, long character)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        EnsureTownQuestR136(command);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        command.CommandText = "SELECT cosmetic FROM cn110_town_teleport_r136 WHERE account_id=$account AND character_id=$character AND expires_at>$now";
        return command.ExecuteScalar() is long cosmetic ? checked((uint)cosmetic) : null;
    }

    public bool SaveTownTeleportR136(long account, long character, uint cosmetic, CharacterLocation location, CharacterLocation? previousVillage)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        EnsureTownQuestR136(command);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$cosmetic", (long)cosmetic);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        command.CommandText = "SELECT 1 FROM cn110_town_teleport_r136 WHERE account_id=$account AND character_id=$character AND cosmetic=$cosmetic AND expires_at>$now";
        if (command.ExecuteScalar() is null)
            return false;
        command.Parameters.AddWithValue("$town", location.TownId);
        command.Parameters.AddWithValue("$area", location.AreaId);
        command.Parameters.AddWithValue("$x", location.X);
        command.Parameters.AddWithValue("$y", location.Y);
        command.Parameters.AddWithValue("$state", location.State);
        command.CommandText = "UPDATE character SET town_id=$town,area_id=$area,town_x=$x,town_y=$y,town_state=$state WHERE account_id=$account AND character_id=$character";
        if (command.ExecuteNonQuery() != 1)
            return false;
        if (previousVillage is CharacterLocation previous)
        {
            command.Parameters["$town"].Value = previous.TownId;
            command.Parameters["$area"].Value = previous.AreaId;
            command.Parameters["$x"].Value = previous.X;
            command.Parameters["$y"].Value = previous.Y;
            command.Parameters["$state"].Value = previous.State;
            command.CommandText = """
                INSERT INTO character_previous_village(character_id,town_id,area_id,x,y,state) VALUES($character,$town,$area,$x,$y,$state)
                ON CONFLICT(character_id) DO UPDATE SET town_id=excluded.town_id,area_id=excluded.area_id,
                    x=excluded.x,y=excluded.y,state=excluded.state
                """;
            command.ExecuteNonQuery();
        }
        // R704 keeps the receipt until the arrival projection is delivered by
        // the current logical-session owner. A reconnect can therefore repeat
        // the same idempotent location write and replay N365.
        transaction.Commit();
        return true;
    }

    public bool CompleteTownTeleportR704(long account, long character, uint cosmetic)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        EnsureTownQuestR136(command);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$cosmetic", (long)cosmetic);
        command.CommandText = "DELETE FROM cn110_town_teleport_r136 WHERE account_id=$account AND character_id=$character AND cosmetic=$cosmetic";
        bool completed = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return completed;
    }

    public bool CancelTownTeleportR1737(long account, long character, uint cosmetic)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        EnsureTownQuestR136(command);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$cosmetic", (long)cosmetic);
        command.CommandText = "DELETE FROM cn110_town_teleport_r136 WHERE account_id=$account AND character_id=$character AND cosmetic=$cosmetic";
        bool cancelled = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return cancelled;
    }

    public bool RecordTownCinematicR136(long account, long character, ushort quest, int movie)
    {
        if (quest is 0 or ushort.MaxValue || movie <= 0)
            return false;
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        EnsureTownQuestR136(command);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$quest", quest);
        command.Parameters.AddWithValue("$movie", movie);
        command.CommandText = """
            INSERT OR IGNORE INTO cn110_town_cinematic_r136(account_id,character_id,quest_id,movie_id)
            SELECT $account,$character,$quest,$movie
            WHERE EXISTS(SELECT 1 FROM character_quest q JOIN character c USING(character_id)
                         WHERE c.account_id=$account AND q.character_id=$character AND q.quest_id=$quest)
            """;
        bool accepted = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return accepted;
    }

    public IReadOnlyList<int> TownCinematicsR136(long account, long character, ushort quest)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        EnsureTownQuestR136(command);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$quest", quest);
        command.CommandText = """
            SELECT movie_id FROM cn110_town_cinematic_r136 r
            WHERE r.account_id=$account AND r.character_id=$character AND r.quest_id=$quest
              AND EXISTS(SELECT 1 FROM character_quest q WHERE q.character_id=$character AND q.quest_id=$quest)
            ORDER BY movie_id LIMIT 64
            """;
        using SqliteDataReader reader = command.ExecuteReader();
        List<int> result = new();
        while (reader.Read()) result.Add(reader.GetInt32(0));
        return result;
    }

    private static void EnsureTownQuestR136(SqliteCommand command)
    {
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS cn110_town_teleport_r136(
                account_id INTEGER NOT NULL,
                character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                sequence INTEGER NOT NULL CHECK(sequence BETWEEN 0 AND 65535),
                cosmetic INTEGER NOT NULL CHECK(cosmetic BETWEEN 0 AND 4294967295),
                expires_at INTEGER NOT NULL,
                PRIMARY KEY(account_id,character_id));
            CREATE TABLE IF NOT EXISTS cn110_town_cinematic_r136(
                account_id INTEGER NOT NULL,
                character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),
                movie_id INTEGER NOT NULL CHECK(movie_id>0),
                PRIMARY KEY(account_id,character_id,quest_id,movie_id));
            """;
        command.ExecuteNonQuery();
    }
}
