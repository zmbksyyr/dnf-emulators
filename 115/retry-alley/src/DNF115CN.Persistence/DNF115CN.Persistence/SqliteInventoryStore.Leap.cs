#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    // [SERVER_POLICY V5-EV-LEAP] The current value is the last immutable
    // growth receipt for this character + physical weapon + stage item.
    // A stage change starts a new keyspace, never a guessed client state field.
    private static string LeapStem(long instance,uint item) =>
        FormattableString.Invariant($"leap-xp:{instance}:{item}:");
    private static byte[] LeapHash(long character,string key,string source) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{character}/{key}/{source}")));
    private static int LeapRead(SqliteConnection db,SqliteTransaction tx,long character,long instance,uint item,int limit)
    {
        if(character<=0 || instance<=0 || item==0 || limit is <=0 or >99999)throw new InvalidDataException("Invalid weapon growth scope");
        string stem=LeapStem(instance,item);
        using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText="""
            SELECT operation_key,request_hash,response,
              EXISTS(SELECT 1 FROM character_inventory_grant g
                     WHERE g.character_id=$c AND g.grant_key=CAST(r.response AS TEXT))
            FROM character_item_use r WHERE character_id=$c AND operation_key >= $start AND operation_key < $end
            ORDER BY operation_key DESC LIMIT 1
            """;
        q.Parameters.AddWithValue("$c",character);q.Parameters.AddWithValue("$start",stem);
        q.Parameters.AddWithValue("$end",stem[..^1]+";");
        using var r=q.ExecuteReader();if(!r.Read())return 0;
        string key=r.GetString(0),source=Encoding.UTF8.GetString((byte[])r[2]);
        if(key.Length!=stem.Length+5 || !key.StartsWith(stem,StringComparison.Ordinal) ||
           !int.TryParse(key.AsSpan(stem.Length),NumberStyles.None,CultureInfo.InvariantCulture,out int points) ||
           points<=0 || points>limit || r.GetInt32(3)!=1 || !source.StartsWith("ordinary:",StringComparison.Ordinal) ||
           !source.Contains(":kill:",StringComparison.Ordinal) || !LeapHash(character,key,source).AsSpan().SequenceEqual((byte[])r[1]))
            throw new InvalidDataException("Invalid growth credit receipt");
        return points;
    }
    public int LeapPoints(long account,long character,long instance,uint item,int limit)
    {
        using var db=factory.Open();using var tx=db.BeginTransaction(deferred:true);
        using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText="""
            SELECT 1 FROM character_item i JOIN character c USING(character_id)
            WHERE c.account_id=$a AND c.character_id=$c AND i.instance_id=$i AND i.item_id=$t
              AND ((i.space=0 AND i.slot>=9) OR (i.space=3 AND i.slot=12))
            """;
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);
        q.Parameters.AddWithValue("$i",instance);q.Parameters.AddWithValue("$t",(long)item);
        if(q.ExecuteScalar() is null)return -1;
        return LeapRead(db,tx,character,instance,item,limit);
    }
    // The enhancement transaction has already checked and replaced the source.
    // Reject even a full preview if its last persisted tick is no longer valid.
    public static bool LeapFull(SqliteConnection db,SqliteTransaction tx,long character,long instance,uint source,int limit) =>
        LeapRead(db,tx,character,instance,source,limit)==limit;

    private static void CreditLeap(SqliteConnection db,SqliteTransaction tx,long character,string grant,
        Func<uint,(int Points,int Limit)> rule)
    {
        if(!grant.StartsWith("ordinary:",StringComparison.Ordinal)||!grant.Contains(":kill:",StringComparison.Ordinal))
            throw new InvalidDataException("Weapon growth requires an ordinary kill");
        using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText="SELECT instance_id,item_id FROM character_item WHERE character_id=$c AND space=3 AND slot=12";
        q.Parameters.AddWithValue("$c",character);
        long instance;uint item;
        using(var r=q.ExecuteReader())
        {
            if(!r.Read())return;
            instance=r.GetInt64(0);item=checked((uint)r.GetInt64(1));
            if(r.Read())throw new InvalidDataException("Ambiguous equipped weapon");
        }
        var (points,limit)=rule(item);
        if(points==0 && limit==0)return;
        if(points<=0 || limit is <=0 or >99999)throw new InvalidDataException("Invalid ordinary growth amount");
        int before=LeapRead(db,tx,character,instance,item,limit);if(before==limit)return;
        int after=(int)Math.Min(limit,(long)before+points);
        string key=LeapStem(instance,item)+after.ToString("D5",CultureInfo.InvariantCulture);
        q.CommandText="INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($c,$k,$h,$r)";
        q.Parameters.AddWithValue("$k",key);q.Parameters.AddWithValue("$h",LeapHash(character,key,grant));
        q.Parameters.AddWithValue("$r",Encoding.UTF8.GetBytes(grant));
        if(q.ExecuteNonQuery()!=1)throw new InvalidDataException("Missing weapon growth receipt");
    }
}
