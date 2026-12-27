#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110GuildR28
{
    public const string HallReplayDdlR91 = """
        CREATE TABLE IF NOT EXISTS cn110_guild_hall_receipt_r91(
          guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          request TEXT NOT NULL CHECK(length(request) BETWEEN 1 AND 64),
          npc TEXT NOT NULL CHECK(npc IN('stone','coach','alch','mage','engineer')),
          operation TEXT NOT NULL CHECK(operation IN('upgrade','renew')),
          exp_cost INTEGER NOT NULL CHECK(exp_cost>=0),
          fund_cost INTEGER NOT NULL CHECK(fund_cost>=0),
          crystal_cost INTEGER NOT NULL CHECK(crystal_cost>=0),
          resulting_marker INTEGER NOT NULL CHECK(resulting_marker>=0),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          PRIMARY KEY(guild_id,request));
        """;

    private static bool TryReplayHallR91(SqliteConnection db, SqliteTransaction tx,
        long guild, long character, string request, out string response)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT character_id,response FROM cn110_guild_hall_receipt_r91
            WHERE guild_id=$guild AND request=$request;
            """;
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$request", request);
        using var row = q.ExecuteReader();
        if (!row.Read())
        {
            response = string.Empty;
            return false;
        }
        response = row.GetInt64(0) == character ? row.GetString(1) : "该大厅操作标记已由另一角色使用。";
        return true;
    }

    private static void SaveHallReceiptR91(SqliteConnection db, SqliteTransaction tx,
        long guild, long character, string request, string npc, bool upgrade,
        long expCost, long fundCost, long crystalCost, long resultingMarker, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_guild_hall_receipt_r91(
              guild_id,character_id,request,npc,operation,exp_cost,fund_cost,crystal_cost,
              resulting_marker,response,committed_at)
            VALUES($guild,$character,$request,$npc,$operation,$exp,$fund,$crystal,$marker,$response,$now);
            """;
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$request", request);
        q.Parameters.AddWithValue("$npc", npc);
        q.Parameters.AddWithValue("$operation", upgrade ? "upgrade" : "renew");
        q.Parameters.AddWithValue("$exp", expCost);
        q.Parameters.AddWithValue("$fund", fundCost);
        q.Parameters.AddWithValue("$crystal", crystalCost);
        q.Parameters.AddWithValue("$marker", resultingMarker);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Guild-hall operation receipt was not persisted");
    }
}
