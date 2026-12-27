using System;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public enum Cn110ClubAttendanceKindR52 { Personal = 0, Leader = 1, Ordinary = 2, Sprout = 3 }

public static class Cn110ClubAttendanceR52
{
    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_club_attendance_r52(
          club_id INTEGER NOT NULL REFERENCES cn110_club_r26(club_id) ON DELETE CASCADE,
          day TEXT NOT NULL,
          kind INTEGER NOT NULL CHECK(kind BETWEEN 0 AND 3),
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          signed_at INTEGER NOT NULL CHECK(signed_at>=0),
          PRIMARY KEY(club_id,day,kind,account_id));
        CREATE INDEX IF NOT EXISTS ix_cn110_club_attendance_r52_day
          ON cn110_club_attendance_r52(club_id,day,kind);
        """;

    public static bool Sign(SqliteConnection db, SqliteTransaction tx, long club, long account,
        string day, long now, Cn110ClubAttendanceKindR52 memberKind)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$club", club);
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$day", day);
        q.Parameters.AddWithValue("$now", now);
        q.Parameters.AddWithValue("$personal", (int)Cn110ClubAttendanceKindR52.Personal);
        q.Parameters.AddWithValue("$kind", (int)memberKind);
        q.Parameters.AddWithValue("$honor", Cn110ActivityReliefR1700.ClubHonor);
        q.CommandText = "INSERT OR IGNORE INTO cn110_club_attendance_r52(club_id,day,kind,account_id,signed_at) VALUES($club,$day,$personal,$account,$now)";
        if (q.ExecuteNonQuery() != 1) return false;
        q.CommandText = "INSERT OR IGNORE INTO cn110_club_attendance_r52(club_id,day,kind,account_id,signed_at) VALUES($club,$day,$kind,$account,$now)";
        q.ExecuteNonQuery();
        q.CommandText = "INSERT INTO cn110_club_personal_r26(account_id,last_day,honor) VALUES($account,$day,$honor) " +
            "ON CONFLICT(account_id) DO UPDATE SET last_day=$day,honor=honor+$honor WHERE last_day<$day";
        q.ExecuteNonQuery();
        return true;
    }

    public static string Summary(SqliteConnection db, SqliteTransaction tx, long club, string day)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$club", club);
        q.Parameters.AddWithValue("$day", day);
        q.CommandText = """
            SELECT kind,count(*) FROM cn110_club_attendance_r52
            WHERE club_id=$club AND day=$day GROUP BY kind ORDER BY kind;
            """;
        var counts = new int[4];
        using var reader = q.ExecuteReader();
        while (reader.Read()) counts[reader.GetInt32(0)] = reader.GetInt32(1);
        return string.Create(CultureInfo.InvariantCulture,
            $"今日签到 本人{counts[0]} 会长{counts[1]} 普通{counts[2]} 嫩芽{counts[3]}");
    }
}
