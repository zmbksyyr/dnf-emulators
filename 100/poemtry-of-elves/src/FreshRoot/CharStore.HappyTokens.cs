using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Text.Json;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    public const long HappyTokenItem = 2681917;
    private const int HappyTokenKind = -2681;

    public int GetHappyTokens(string account)
    {
        if(string.IsNullOrEmpty(account))return 0;
        if(!PostgresUp)
            lock(_gate)return _file.HappyTokens.GetValueOrDefault(account);
        using var db=new NpgsqlConnection(_cfg.ConnectionString);
        ((DbConnection)db).Open();
        using var cmd=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind="+HappyTokenKind,db);
        cmd.Parameters.AddWithValue("a",account);
        return cmd.ExecuteScalar() is byte[] raw ? JsonSerializer.Deserialize<int>(raw) : 0;
    }

    private static void CreditHappyTokens(NpgsqlConnection db,NpgsqlTransaction tx,string account,int amount)
    {
        // Serialize simultaneous opens on different characters, including the first credit.
        using var cmd=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,@k,@zero) ON CONFLICT(account_id,kind) DO NOTHING",db);
        cmd.Transaction=tx;
        cmd.Parameters.AddWithValue("a",account);
        cmd.Parameters.AddWithValue("k",HappyTokenKind);
        cmd.Parameters.AddWithValue("zero",JsonSerializer.SerializeToUtf8Bytes(0));
        cmd.ExecuteNonQuery();
        cmd.CommandText="SELECT body FROM settings WHERE account_id=@a AND kind=@k FOR UPDATE";
        int before=JsonSerializer.Deserialize<int>((byte[])cmd.ExecuteScalar()!);
        if(before<0 || amount<=0)throw new InvalidOperationException("Invalid happy token credit");
        cmd.CommandText="UPDATE settings SET body=@next WHERE account_id=@a AND kind=@k";
        cmd.Parameters.AddWithValue("next",JsonSerializer.SerializeToUtf8Bytes(checked(before+amount)));
        if(cmd.ExecuteNonQuery()!=1)throw new InvalidOperationException("Missing happy token wallet");
    }
}

public sealed partial class GameServer
{
    private byte[] Wallet53(GameSession s,long cera) =>
        Packets.CeraWallet53(cera,_store.GetHappyTokens(s.Account));
}
