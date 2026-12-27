#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

// The 1.1.0 schema has five persistent member ranks plus a per-day guild_visit
// row.  Permission-mask values are intentionally left NULL until their native
// bit meanings are evidenced.
public sealed partial class Cn110GuildR28
{
    public const string MembershipDdlR300 = """
CREATE TABLE IF NOT EXISTS cn110_guild_rank_r300(
    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
    rank INTEGER NOT NULL CHECK(rank BETWEEN 1 AND 5),
    mask INTEGER CHECK(mask BETWEEN 0 AND 4294967295),
    name TEXT CHECK(length(name) BETWEEN 1 AND 23),
    PRIMARY KEY(guild_id,rank));
CREATE TABLE IF NOT EXISTS cn110_guild_visit_r300(
    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
    day TEXT NOT NULL CHECK(length(day)=10),
    visited_at INTEGER NOT NULL CHECK(visited_at>=0),
    PRIMARY KEY(guild_id,character_id,day));
CREATE INDEX IF NOT EXISTS ix_cn110_guild_visit_r300_day
ON cn110_guild_visit_r300(guild_id,day,character_id);
""";

    public static void MigrateGuildMembershipR300(SqliteConnection db)
    {
        using SqliteCommand q = db.CreateCommand();
        q.CommandText = "PRAGMA table_info(cn110_guild_member_r28)";
        bool hasRank = false;
        using (SqliteDataReader columns = q.ExecuteReader())
            while (columns.Read()) hasRank |= columns.GetString(1) == "rank";
        if (!hasRank)
        {
            q.CommandText = "ALTER TABLE cn110_guild_member_r28 ADD COLUMN rank INTEGER NOT NULL DEFAULT 5 CHECK(rank BETWEEN 1 AND 5)";
            q.ExecuteNonQuery();
        }
        q.CommandText = MembershipDdlR300;
        q.ExecuteNonQuery();
        q.CommandText = """
UPDATE cn110_guild_member_r28
SET rank=CASE
  WHEN character_id=(SELECT leader FROM cn110_guild_r28 g WHERE g.guild_id=cn110_guild_member_r28.guild_id) THEN 1
  WHEN deputy=1 THEN 2 ELSE rank END;
INSERT OR IGNORE INTO cn110_guild_rank_r300(guild_id,rank,mask,name)
SELECT guild_id,v.rank,NULL,v.name FROM cn110_guild_r28
CROSS JOIN (SELECT 1 rank,'会长' name UNION ALL SELECT 2,'副会长'
 UNION ALL SELECT 3,'优秀成员' UNION ALL SELECT 4,'一般成员' UNION ALL SELECT 5,'新成员') v;
INSERT OR IGNORE INTO cn110_guild_visit_r300(guild_id,character_id,day,visited_at)
SELECT guild_id,character_id,sign_day,0 FROM cn110_guild_member_r28 WHERE length(sign_day)=10;
""";
        q.ExecuteNonQuery();
    }

    internal static void RecordGuildVisitR300(SqliteConnection db, SqliteTransaction tx,
        long guild, long character, string day, long now)
    {
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
INSERT INTO cn110_guild_visit_r300(guild_id,character_id,day,visited_at)
VALUES($guild,$character,$day,$now)
ON CONFLICT(guild_id,character_id,day) DO NOTHING
""";
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$day", day);
        q.Parameters.AddWithValue("$now", now);
        q.ExecuteNonQuery();
    }
}
