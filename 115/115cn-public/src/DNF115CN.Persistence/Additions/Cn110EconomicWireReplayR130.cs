#nullable enable
using System;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110EconomicWireReplayR130
{
    private static readonly System.Threading.AsyncLocal<SqliteConnectionFactory?> scopedFactory = new();
    private static SqliteConnectionFactory? defaultFactory;
    public const string Schema="""
        CREATE TABLE IF NOT EXISTS cn110_economic_wire_r130(
            account_id INTEGER NOT NULL, character_id INTEGER NOT NULL, family TEXT NOT NULL,
            sequence INTEGER NOT NULL, fingerprint BLOB NOT NULL CHECK(length(fingerprint)=32),
            operation_key TEXT NOT NULL, expires_at INTEGER NOT NULL,
            PRIMARY KEY(account_id,character_id,family,sequence));
        CREATE INDEX IF NOT EXISTS cn110_economic_wire_exp_r130 ON cn110_economic_wire_r130(expires_at);
        """;
    public static void EnsureTables(SqliteConnection db){using var q=db.CreateCommand();q.CommandText=Schema;q.ExecuteNonQuery();}
    public static void Configure(SqliteConnectionFactory value)
    {
        scopedFactory.Value = value;
        defaultFactory = value;
    }
    public static void ConfigureScoped(SqliteConnectionFactory value)
    {
        scopedFactory.Value = value;
        defaultFactory ??= value;
    }
    public static string Resolve(long account,long character,string family,ushort sequence,ReadOnlySpan<byte> request)
    {
        SqliteConnectionFactory? factory = scopedFactory.Value ?? defaultFactory;
        if(factory is null || string.IsNullOrWhiteSpace(family) || family.Length>40 || request.Length==0 || request.Length>65536)
            throw new InvalidOperationException("Economic replay store is unavailable");
        byte[] hash=SHA256.HashData(request);long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);using var q=db.CreateCommand();q.Transaction=tx;
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);q.Parameters.AddWithValue("$f",family);
        q.Parameters.AddWithValue("$s",sequence);q.Parameters.AddWithValue("$h",hash);q.Parameters.AddWithValue("$now",now);
        q.CommandText="SELECT fingerprint,operation_key,expires_at FROM cn110_economic_wire_r130 WHERE account_id=$a AND character_id=$c AND family=$f AND sequence=$s";
        using(var r=q.ExecuteReader()) if(r.Read())
        {
            bool live=r.GetInt64(2)>=now,exact=CryptographicOperations.FixedTimeEquals((byte[])r[0],hash);string key=r.GetString(1);r.Close();
            // The packet sequence is transport-scoped and is reused after a
            // reconnect.  Keep exact live retries idempotent, but rebind a
            // different request instead of treating legitimate sequence reuse
            // as a fatal economic collision.
            if(live && exact){tx.Commit();return key;}
        }
        q.CommandText="DELETE FROM cn110_economic_wire_r130 WHERE account_id=$a AND character_id=$c AND family=$f AND sequence=$s";q.ExecuteNonQuery();
        string created=$"r130:{family}:{character}:{Guid.NewGuid():N}";q.Parameters.AddWithValue("$key",created);q.Parameters.AddWithValue("$exp",now+900);
        q.CommandText="INSERT INTO cn110_economic_wire_r130(account_id,character_id,family,sequence,fingerprint,operation_key,expires_at) VALUES($a,$c,$f,$s,$h,$key,$exp)";q.ExecuteNonQuery();tx.Commit();return created;
    }
}
