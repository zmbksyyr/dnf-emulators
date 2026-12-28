using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>在调用方的事务里直接读写一个角色的凭证，供 GM 页面查看和恢复次数。</summary>
public static class LocalReceiptEditor
{
    public static LocalAssetsSnapshot Read(SqliteConnection db,SqliteTransaction tx,long character)
    {
        using var query=db.CreateCommand();query.Transaction=tx;
        query.CommandText="""
            SELECT c.revision FROM s9a1_local_entry_characters c
            JOIN s9a1_local_receipt_heads h ON h.character_id=c.id WHERE c.id=$id
            """;
        query.Parameters.AddWithValue("$id",character);
        if(query.ExecuteScalar() is not long revision)throw new InvalidDataException("角色不存在或存档已变化，请刷新角色列表。");
        query.CommandText="SELECT receipt_key,CAST(receipt_json AS BLOB) FROM s9a1_local_receipt_entries WHERE character_id=$id";
        return new(Guid.Empty,0,checked((ushort)character),revision,[]){Receipts=SqliteStateStore.ReadEntries(query,default)};
    }

    public static void Write(SqliteConnection db,SqliteTransaction tx,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        if(before.CharacterId!=next.CharacterId)throw new InvalidDataException("角色凭证归属已变化。");
        using var sql=db.CreateCommand();sql.Transaction=tx;
        sql.Parameters.AddWithValue("$id",(long)next.CharacterId);
        sql.Parameters.AddWithValue("$revision",next.Revision);
        sql.Parameters.AddWithValue("$before",before.Revision);
        sql.CommandText="UPDATE s9a1_local_entry_characters SET revision=$revision WHERE id=$id AND revision=$before";
        Apply();
        var key=sql.Parameters.Add("$key",SqliteType.Text);
        sql.CommandText="DELETE FROM s9a1_local_receipt_entries WHERE character_id=$id AND receipt_key=$key";
        foreach(var old in before.Receipts.Keys)
            if(!next.Receipts.ContainsKey(old)){key.Value=old;Apply();}
        sql.CommandText="""
            INSERT INTO s9a1_local_receipt_entries VALUES($id,$key,CAST($json AS TEXT))
            ON CONFLICT(character_id,receipt_key) DO UPDATE SET receipt_json=excluded.receipt_json
            """;
        var json=sql.Parameters.Add("$json",SqliteType.Blob);
        foreach(var (name,value) in next.Receipts)
        {
            if(before.Receipts.TryGetValue(name,out var old)&&LocalItemRules.SameReceipt(value,old))continue;
            key.Value=name;json.Value=JsonSerializer.SerializeToUtf8Bytes(value,StoredReceiptConverter.Options);
            Apply();
        }
        void Apply()
        {
            if(sql.ExecuteNonQuery()!=1)throw new InvalidDataException("角色存档已变化，请刷新后重试。");
        }
    }
}
