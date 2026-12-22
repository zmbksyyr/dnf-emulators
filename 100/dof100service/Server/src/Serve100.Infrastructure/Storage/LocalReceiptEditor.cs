using System.Collections.Immutable;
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
            SELECT c.revision,r.receipts_json FROM s9a1_local_entry_characters c
            JOIN s9a1_local_character_receipts r ON r.character_id=c.id WHERE c.id=$id
            """;
        query.Parameters.AddWithValue("$id",character);
        using var row=query.ExecuteReader();
        if(!row.Read())throw new InvalidDataException("角色不存在或存档已变化，请刷新角色列表。");
        return new(Guid.Empty,0,checked((ushort)character),row.GetInt64(0),[])
        {
            Receipts=JsonSerializer.Deserialize<ImmutableDictionary<string,LocalRewardReceipt>>(row.GetString(1),StoredReceiptConverter.Options)
                ??throw new InvalidDataException("角色凭证为空。")
        };
    }

    public static void Write(SqliteConnection db,SqliteTransaction tx,LocalAssetsSnapshot next)
    {
        using var update=db.CreateCommand();update.Transaction=tx;
        update.CommandText="""
            UPDATE s9a1_local_character_receipts SET receipts_json=CAST($json AS TEXT) WHERE character_id=$id;
            UPDATE s9a1_local_entry_characters SET revision=$revision WHERE id=$id;
            """;
        update.Parameters.AddWithValue("$json",JsonSerializer.SerializeToUtf8Bytes(next.Receipts,StoredReceiptConverter.Options));
        update.Parameters.AddWithValue("$revision",next.Revision);update.Parameters.AddWithValue("$id",(long)next.CharacterId);
        if(update.ExecuteNonQuery()!=2)throw new InvalidDataException("角色存档已变化，请刷新后重试。");
    }
}
