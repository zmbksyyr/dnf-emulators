using System;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110ClubQualificationR29
{
    public const string Ddl = "CREATE TABLE IF NOT EXISTS cn110_club_qualification_r29(account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE, kind TEXT NOT NULL CHECK(kind IN ('new','return')), earned INTEGER NOT NULL, expires INTEGER NOT NULL CHECK(expires>earned));";
    public const string Upsert = """
        INSERT INTO cn110_club_qualification_r29(account_id,kind,earned,expires) VALUES($id,$kind,$earned,$expires)
        ON CONFLICT(account_id) DO UPDATE SET kind=excluded.kind,earned=excluded.earned,expires=excluded.expires
        WHERE excluded.kind='return' AND excluded.earned>=cn110_club_qualification_r29.earned
        """;
    // $candidateSprout and $limit are bound to the account whose admission is being approved.
    // The chair does not occupy a member slot. Current qualifications determine occupancy at admission time.
    public const string HasSeat = """
        (SELECT count(*) FROM cn110_club_member_r26 m
         WHERE m.club_id=k.club_id AND m.account_id<>k.leader
         AND EXISTS(SELECT 1 FROM cn110_club_qualification_r29 t WHERE t.account_id=m.account_id
                    AND t.earned<=$now AND t.expires>$now)=$candidateSprout) < $limit
        """;
    public static (int Normal,int Sprout)? ConfiguredLimits()
    {
        var value=Environment.GetEnvironmentVariable("DNF115_CLUB_MEMBER_LIMITS");
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts=value.Split(',');
        if (parts.Length==2 && int.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out int normal) &&
            int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out int sprout))
            return (normal,sprout);
        throw new FormatException("DNF115_CLUB_MEMBER_LIMITS requires two non-negative integers, e.g. 20,5");
    }

    public static int ConfiguredDays()
    {
        var value=Environment.GetEnvironmentVariable("DNF115_CLUB_QUALIFICATION_DAYS");
        if (string.IsNullOrWhiteSpace(value)) return 28;
        if (int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int days) && days is >=1 and <=3650)
            return days;
        throw new FormatException("DNF115_CLUB_QUALIFICATION_DAYS requires 1..3650");
    }

    public static void MarkLogin(SqliteConnection db, long account, DateTimeOffset at, int days)
    {
        using var tx=db.BeginTransaction(deferred:false);
        using var q=db.CreateCommand();
        q.Transaction=tx;
        q.CommandText="SELECT last_login FROM account WHERE account_id=$id AND disabled=0";
        q.Parameters.AddWithValue("$id",account);
        var value=q.ExecuteScalar();
        if (value==null) return;
        string? kind=null;
        if (value==DBNull.Value) kind="new";
        else
        {
            var last=DateTimeOffset.Parse((string)value,CultureInfo.InvariantCulture);
            if (at-last>=TimeSpan.FromDays(28)) kind="return";
        }
        if (kind!=null)
        {
            q.CommandText=Upsert;
            q.Parameters.AddWithValue("$kind",kind);
            q.Parameters.AddWithValue("$earned",at.ToUnixTimeSeconds());
            q.Parameters.AddWithValue("$expires",at.AddDays(days).ToUnixTimeSeconds());
            q.ExecuteNonQuery();
        }
        q.CommandText="UPDATE account SET last_login=$at WHERE account_id=$id";
        q.Parameters.AddWithValue("$at",at.ToString("O",CultureInfo.InvariantCulture));
        q.ExecuteNonQuery();
        tx.Commit();
    }
}
