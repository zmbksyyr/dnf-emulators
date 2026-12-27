using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>好友/黑名单：local_character_social 按全局角色编号保存单向关系，跨账号查角色。</summary>
public sealed partial class SqliteStateStore : ILocalSocialStore
{
    private const string SocialCharacterColumns="""
        c.id,c.name,c.level,c.job,
        COALESCE(CASE WHEN json_valid(c.gameplay_json) THEN json_extract(c.gameplay_json,'$.Progression.GrowType') END,0)
        """;

    private static LocalSocialCharacter ReadSocialCharacter(SqliteDataReader rows)
        =>new(checked((ushort)rows.GetInt64(0)),rows.GetString(1),(byte)Math.Clamp(rows.GetInt64(2),0,255),
            (byte)Math.Clamp(rows.GetInt64(3),0,255),(byte)Math.Clamp(rows.IsDBNull(4)?0:rows.GetInt64(4),0,255));

    public async Task<LocalSocialCharacter?> FindCharacterByNameAsync(string name,CancellationToken token)
    {
        if(string.IsNullOrWhiteSpace(name))return null;
        try
        {
            using var db=await OpenLocal(token);using var command=db.StoreCommand();
            command.CommandText=$"SELECT {SocialCharacterColumns} FROM local_entry_characters c WHERE c.name_key=$key ORDER BY c.id LIMIT 1";
            command.Parameters.AddWithValue("$key",LocalEntryRules.NameKey(name.Trim()));
            using var rows=await command.ExecuteReaderAsync(token);
            return await rows.ReadAsync(token)?ReadSocialCharacter(rows):null;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("SocialFindCharacter",ex);}
    }

    public async Task<LocalSocialCharacter?> FindCharacterAsync(ushort id,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);using var command=db.StoreCommand();
            command.CommandText=$"SELECT {SocialCharacterColumns} FROM local_entry_characters c WHERE c.id=$id";
            command.Parameters.AddWithValue("$id",(long)id);
            using var rows=await command.ExecuteReaderAsync(token);
            return await rows.ReadAsync(token)?ReadSocialCharacter(rows):null;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("SocialFindCharacter",ex);}
    }

    public async Task<IReadOnlyList<LocalSocialCharacter>> ListAsync(ushort owner,LocalSocialKind kind,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);using var command=db.StoreCommand();
            command.CommandText=$"""
                SELECT {SocialCharacterColumns} FROM local_character_social s
                JOIN local_entry_characters c ON c.id=s.target_id
                WHERE s.owner_id=$owner AND s.kind=$kind ORDER BY s.created,s.target_id
                """;
            command.Parameters.AddWithValue("$owner",(long)owner);command.Parameters.AddWithValue("$kind",(long)kind);
            var list=new List<LocalSocialCharacter>();
            using var rows=await command.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))list.Add(ReadSocialCharacter(rows));
            return list;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("SocialList",ex);}
    }

    public async Task<LocalSocialAddOutcome> AddAsync(ushort owner,LocalSocialKind kind,ushort target,int maximum,CancellationToken token)
    {
        if(owner==0||target==0||owner==target)throw new ArgumentException("Social relation requires two distinct characters");
        try
        {
            using var db=await OpenLocal(token);using var transaction=await db.BeginWriteAsync(token);
            if(kind==LocalSocialKind.Friend)
            {
                // 在写入关系的同一事务核对双方账号，屏蔽期间重复添加也不能触发成功刷新。
                if(SocialAccount(db,transaction,owner) is not {} mine||SocialAccount(db,transaction,target) is not {} theirs
                    ||mine==theirs||SocialBlockedPair(db,transaction,mine,theirs))return LocalSocialAddOutcome.Unavailable;
            }
            using(var exists=db.StoreCommand())
            {
                exists.Transaction=transaction;
                exists.CommandText="SELECT COUNT(*) FROM local_character_social WHERE owner_id=$owner AND kind=$kind AND target_id=$target";
                exists.Parameters.AddWithValue("$owner",(long)owner);exists.Parameters.AddWithValue("$kind",(long)kind);exists.Parameters.AddWithValue("$target",(long)target);
                if(Convert.ToInt64(await exists.ExecuteScalarAsync(token))!=0)return LocalSocialAddOutcome.AlreadyPresent;
            }
            using(var count=db.StoreCommand())
            {
                count.Transaction=transaction;
                count.CommandText="SELECT COUNT(*) FROM local_character_social WHERE owner_id=$owner AND kind=$kind";
                count.Parameters.AddWithValue("$owner",(long)owner);count.Parameters.AddWithValue("$kind",(long)kind);
                if(Convert.ToInt64(await count.ExecuteScalarAsync(token))>=maximum)return LocalSocialAddOutcome.Full;
            }
            using(var insert=db.StoreCommand())
            {
                insert.Transaction=transaction;
                insert.CommandText="INSERT INTO local_character_social(owner_id,kind,target_id,created) VALUES($owner,$kind,$target,$created)";
                insert.Parameters.AddWithValue("$owner",(long)owner);insert.Parameters.AddWithValue("$kind",(long)kind);
                insert.Parameters.AddWithValue("$target",(long)target);insert.Parameters.AddWithValue("$created",DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                await insert.ExecuteNonQueryAsync(token);
            }
            token.ThrowIfCancellationRequested();transaction.CommitWrite();
            return LocalSocialAddOutcome.Added;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("SocialAdd",ex);}
    }

    public async Task<bool> RemoveAsync(ushort owner,LocalSocialKind kind,ushort target,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);using var command=db.StoreCommand();
            command.CommandText="DELETE FROM local_character_social WHERE owner_id=$owner AND kind=$kind AND target_id=$target";
            command.Parameters.AddWithValue("$owner",(long)owner);command.Parameters.AddWithValue("$kind",(long)kind);command.Parameters.AddWithValue("$target",(long)target);
            return await command.ExecuteNonQueryAsync(token)==1;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("SocialRemove",ex);}
    }

    public async Task<IReadOnlyList<ushort>> OwnersOfAsync(ushort target,LocalSocialKind kind,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);using var command=db.StoreCommand();
            command.CommandText="SELECT owner_id FROM local_character_social WHERE target_id=$target AND kind=$kind ORDER BY owner_id";
            command.Parameters.AddWithValue("$target",(long)target);command.Parameters.AddWithValue("$kind",(long)kind);
            var list=new List<ushort>();
            using var rows=await command.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))list.Add(checked((ushort)rows.GetInt64(0)));
            return list;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("SocialOwners",ex);}
    }
}
