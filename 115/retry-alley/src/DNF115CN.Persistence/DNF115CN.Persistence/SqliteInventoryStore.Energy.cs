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
    // [SERVER_POLICY] The upgrade receipt itself is the progression record.
    // A successful step has a matching craft revision under the same transaction.
    // Neither a client-supplied level nor a physical equipment field is used.
    private static int ReadEnergy(SqliteConnection db,SqliteTransaction tx,long character,long instance,uint item)
    {
        if(character<=0||instance<=0||item==0)throw new InvalidDataException("Invalid energy scope");
        string stem=FormattableString.Invariant($"ancient-evolution:{instance}:{item}:energy:");
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="""
            SELECT operation_key,request_hash,response FROM character_item_use
              WHERE character_id=$role AND operation_key >= $lo AND operation_key < $hi
              ORDER BY operation_key LIMIT 8
            """;
        cmd.Parameters.AddWithValue("$lo",stem);cmd.Parameters.AddWithValue("$hi",stem[..^1]+";");
        cmd.Parameters.AddWithValue("$role",character);
        int level=70;long lastRevision=-1;
        using var craft=db.CreateCommand();craft.Transaction=tx;
        craft.CommandText="SELECT request_hash FROM character_item_use WHERE character_id=$role AND operation_key=$version AND response=X'01'";
        craft.Parameters.AddWithValue("$role",character);var ver=craft.Parameters.Add("$version",SqliteType.Text);
        using var rows=cmd.ExecuteReader();
        while(rows.Read())
        {
            string key=rows.GetString(0);string[] parts=key[stem.Length..].Split(':');
            if(!key.StartsWith(stem,StringComparison.Ordinal) || parts.Length!=5 || level>=90 ||
               !int.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out var before) || before!=level ||
               !int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out var after) ||
               !uint.TryParse(parts[2],NumberStyles.None,CultureInfo.InvariantCulture,out var book) || book is not (10094062 or 10094063 or 10304573) ||
               !uint.TryParse(parts[3],NumberStyles.None,CultureInfo.InvariantCulture,out var fee) || fee==0 ||
               !long.TryParse(parts[4],NumberStyles.None,CultureInfo.InvariantCulture,out var revision) || revision<=lastRevision ||
               after!=Math.Min(90,before+(book==10094062?3:5)) || key!=stem+FormattableString.Invariant($"{before}:{after}:{book}:{fee}:{revision}"))
                throw new InvalidDataException("Invalid equipment energy history");
            var hash=(byte[])rows[1];var body=(byte[])rows[2];ver.Value=FormattableString.Invariant($"craft-instance:{instance}:{revision}");
            if(body.Length>65536 || !body.AsSpan().StartsWith(Encoding.UTF8.GetBytes(key+":27:")) ||
               !SHA256.HashData(body).AsSpan().SequenceEqual(hash) || craft.ExecuteScalar() is not byte[] paired || !paired.AsSpan().SequenceEqual(hash))
                throw new InvalidDataException("Unpaired equipment energy receipt");
            level=after;lastRevision=revision;
        }
        return level;
    }
    public int EnergyLevel(long account,long character,long instance,uint item)
    {
        using var db=factory.Open();using var tx=db.BeginTransaction(deferred:true);using var own=db.CreateCommand();own.Transaction=tx;
        own.CommandText="""
            SELECT 1 FROM character_item i JOIN character c USING(character_id)
             WHERE c.account_id=$a AND c.character_id=$c AND i.instance_id=$i AND i.item_id=$item
               AND ((i.space=0 AND i.slot>=9) OR i.space=3)
            """;
        own.Parameters.AddWithValue("$a",account);own.Parameters.AddWithValue("$c",character);
        own.Parameters.AddWithValue("$i",instance);own.Parameters.AddWithValue("$item",(long)item);
        return own.ExecuteScalar() is null ? -1 : ReadEnergy(db,tx,character,instance,item);
    }
    public static bool EnergyCommitted(SqliteConnection db,SqliteTransaction tx,long character,long instance,uint item,int level)=>
        level is >70 and <=90 && ReadEnergy(db,tx,character,instance,item)==level;
}
