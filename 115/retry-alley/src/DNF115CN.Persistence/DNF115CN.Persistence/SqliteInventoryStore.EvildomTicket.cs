using System;
using Microsoft.Data.Sqlite;
namespace DNF115CN.Persistence;
public sealed partial class SqliteInventoryStore
{
    // [SERVER_POLICY] This credit never changes the base quota or erases a clear.
    // The pinned item adds one daily and one weekly entry, not a new roster seat.
    // Admit a single top-up once the normal weekly charge has actually settled.
    public static bool CreditEvildomTicket(SqliteConnection db,SqliteTransaction tx,long account,long character,string dayKey,string weekKey)
    {
        if(!DateOnly.TryParseExact(dayKey,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var day) ||
           !DateOnly.TryParseExact(weekKey,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var week) ||
           week.DayOfWeek!=DayOfWeek.Thursday || day.DayNumber-week.DayNumber is <0 or >6)return false;
        using var q=db.CreateCommand();q.Transaction=tx;
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);q.Parameters.AddWithValue("$d",dayKey);q.Parameters.AddWithValue("$w",weekKey);
        q.CommandText="""
            SELECT EXISTS (SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
                AND NOT EXISTS (SELECT 1 FROM special_dungeon_member WHERE character_id=$c AND active=1)
                AND EXISTS (SELECT 1 FROM special_dungeon_usage WHERE character_id=$c AND content='semiraid:evildomwar'
                    AND stage=-1 AND period=$w AND counter='weekly' AND count=1)
                AND NOT EXISTS (SELECT 1 FROM special_dungeon_usage WHERE character_id=$c AND content='semiraid:evildomwar'
                    AND stage=-1 AND ((period=$d AND counter='daily-ticket') OR (period=$w AND counter='weekly-ticket')))
            """;
        if(Convert.ToInt64(q.ExecuteScalar())!=1)return false;
        q.CommandText="""
            INSERT INTO special_dungeon_usage(character_id,content,period,counter,stage,count) VALUES
                ($c,'semiraid:evildomwar',$d,'daily-ticket',-1,1),($c,'semiraid:evildomwar',$w,'weekly-ticket',-1,1)
            """;
        return q.ExecuteNonQuery()==2;
    }
}
