using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private sealed record Identity(long Cid,long Uid,long Revision,string Creation,bool Active,string Account);
    private static SqliteCommand Command(SqliteConnection db,SqliteTransaction tx,string sql,params object[] args)
    {
        var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText=sql;
        for(int i=0;i<args.Length;i++)cmd.Parameters.AddWithValue("@p"+i,args[i]);
        return cmd;
    }
    internal static string? AccountKey(SqliteConnection db,SqliteTransaction tx,long uid)
        =>Scalar(db,tx,"SELECT local_key FROM s9a1_accounts WHERE native_id=@p0",uid) as string;

    private void DescribeTarget(JsonObject body,long local,Identity identity)
    {
        var presence=operators.Presence(identity.Account,checked((ushort)local));
        string uid=identity.Uid.ToString(CultureInfo.InvariantCulture);
        body["uid"]=uid;
        body["cid"]=identity.Cid.ToString(CultureInfo.InvariantCulture);
        body["characterId"]=local;
        body["accountId"]=uid;
        body["accountName"]=identity.Account;
        body["revision"]=identity.Revision.ToString(CultureInfo.InvariantCulture);
        body["accountOnline"]=presence.AccountOnline;
        body["online"]=presence.Online;
    }

    private static Identity Identify(SqliteConnection db,SqliteTransaction tx,long local)
    {
        using var cmd=Command(db,tx,"""
            SELECT n.id,n.account_id,l.revision,n.creation_id,a.owner IS NOT NULL,l.account
            FROM s9a1_local_entry_characters l JOIN s9a1_local_entry_accounts a USING(account)
            JOIN s9a1_accounts m ON m.local_key=l.account JOIN s9a1_roster r ON r.local_id=l.id
            JOIN character n ON n.id=r.native_id AND n.creation_id=r.creation_id AND m.native_id=n.account_id
            WHERE l.id=@p0
            """,local);
        using var reader=cmd.ExecuteReader();
        if(!reader.Read())throw new InvalidDataException("角色或账号映射已过期，请刷新角色列表。");
        return new(reader.GetInt64(0),reader.GetInt64(1),reader.GetInt64(2),reader.GetString(3),reader.GetBoolean(4),reader.GetString(5));
    }
}
