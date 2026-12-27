using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

/// <summary>
/// 黑名单：关系仍存 local_character_social(kind=1)，但双方都按账号生效，换角色也一样。
/// 备注存成品存档的账号文档，不加新列：已有存档不支持升级扩展表版本。
/// </summary>
public sealed partial class SqliteStateStore
{
    private const string BlacklistNoteDomain="s9a1_blacklist_notes";

    private sealed record SocialIdentity(LocalSocialCharacter Character,string Account,string Group);

    private static IReadOnlyList<T> SocialRows<T>(SqliteConnection db,SqliteTransaction tx,string sql,Func<SqliteDataReader,T> read,params (string,object)[] values)
    {
        using var command=db.StoreCommand();command.Transaction=tx;command.CommandText=sql;
        foreach(var (name,value) in values)command.Parameters.AddWithValue(name,value);
        using var rows=command.ExecuteReader();
        var list=new List<T>();
        while(rows.Read())list.Add(read(rows));
        return list;
    }
    private static string? SocialAccount(SqliteConnection db,SqliteTransaction tx,ushort id)
        =>SocialRows(db,tx,"SELECT account FROM local_entry_characters WHERE id=$id",r=>r.GetString(0),("$id",(long)id)).FirstOrDefault();

    private static bool SocialBlockedPair(SqliteConnection db,SqliteTransaction tx,string mine,string theirs)
    {
        using var query=db.StoreCommand();
        query.Transaction=tx;
        query.CommandText="""
            SELECT 1 FROM local_character_social s
            JOIN local_entry_characters o ON o.id=s.owner_id JOIN local_entry_characters t ON t.id=s.target_id
            WHERE s.kind=1 AND ((o.account=$mine AND t.account=$theirs) OR (o.account=$theirs AND t.account=$mine)) LIMIT 1
            """;
        query.Parameters.AddWithValue("$mine",mine);
        query.Parameters.AddWithValue("$theirs",theirs);
        return query.ExecuteScalar()!=null;
    }

    // 账号服按冒险团名查找和读整表时一起取名称，不再为每个候选角色单独开查询。
    private static string SocialGroupSql(SqliteConnection db)=>db is NativeStorageSql.PlayersConnection
        ?"""
            (SELECT n.name FROM s9a1_accounts a JOIN native_adventure_account n ON n.account_id=a.native_id WHERE a.local_key=c.account)
            """:"NULL";

    private static SocialIdentity ReadSocialIdentity(SqliteDataReader row)
    {
        var c=ReadSocialCharacter(row);
        string? name=row.IsDBNull(6)?null:row.GetString(6);
        // 旧存档的“本地冒险团”是共用占位名，不能作为移除和备注时的账号标识。
        return new(c,row.GetString(5),LocalAdventureName.Named(name)?name!:"冒险团"+c.Id);
    }
    private static JsonObject BlacklistNotes(SqliteConnection db,SqliteTransaction tx,string account)
    {
        if(db is not NativeStorageSql.PlayersConnection)return [];
        var sql=new Db(db,tx);
        try{return JsonNode.Parse(AdventureDoc(sql,AdventureUid(sql,account),BlacklistNoteDomain)??"{}") as JsonObject??[];}
        catch(System.Text.Json.JsonException){return [];}
    }
    private static List<LocalBlockedAccount> Blocked(SqliteConnection db,SqliteTransaction tx,string account)
    {
        var notes=BlacklistNotes(db,tx,account);
        return SocialRows(db,tx,$"""
            SELECT {SocialCharacterColumns},c.account,{SocialGroupSql(db)},MIN(s.created) FROM local_character_social s
            JOIN local_entry_characters o ON o.id=s.owner_id JOIN local_entry_characters c ON c.id=s.target_id
            WHERE o.account=$account AND s.kind=1 GROUP BY c.account ORDER BY MIN(s.created),c.id
            """,r=>(ReadSocialIdentity(r),r.GetInt64(7)),("$account",account))
            .Select(row=>new LocalBlockedAccount(row.Item1.Character,row.Item1.Account,row.Item1.Group,
                notes[row.Item1.Character.Id.ToString()] is JsonValue v&&v.TryGetValue(out string? note)?note:"",row.Item2)).ToList();
    }

    public async Task<IReadOnlyList<LocalBlockedAccount>> ListBlockedAsync(ushort owner,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);using var tx=db.BeginTransaction(deferred:true);
            return SocialAccount(db,tx,owner) is {} account?Blocked(db,tx,account):[];
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("BlacklistRead",ex);}
    }

    public async Task<LocalBlacklistResult> BlockAsync(ushort owner,string name,string group,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);using var tx=await db.BeginWriteAsync(token);
            if(SocialAccount(db,tx,owner) is not {} account)return new("NotFound");
            // 名字能唯一确定角色；只填冒险团名时在全部角色里找，必须只对应一个账号。
            var found=SocialRows(db,tx,$"SELECT {SocialCharacterColumns},c.account,{SocialGroupSql(db)} FROM local_entry_characters c "
                +(name.Length>0?"WHERE c.name_key=$key ":"")+"ORDER BY c.id",ReadSocialIdentity,
                name.Length>0?[("$key",LocalEntryRules.NameKey(name))]:[])
                .Where(c=>group.Length==0||string.Equals(c.Group,group,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(found.Select(c=>c.Account).Distinct(StringComparer.Ordinal).Count()!=1)return new("NotFound");
            var target=found[0];
            if(target.Account==account)return new("Self");
            var current=Blocked(db,tx,account);
            if(current.Any(b=>b.Account==target.Account))return new("Present");
            if(current.Count>=LocalBlockedAccount.Maximum)return new("Full");
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using(var insert=db.StoreCommand())
            {
                insert.Transaction=tx;
                insert.CommandText="INSERT INTO local_character_social(owner_id,kind,target_id,created) VALUES($owner,1,$target,$created)";
                insert.Parameters.AddWithValue("$owner",(long)owner);insert.Parameters.AddWithValue("$target",(long)target.Character.Id);
                insert.Parameters.AddWithValue("$created",now);insert.ExecuteNonQuery();
            }
            var added=new LocalBlockedAccount(target.Character,target.Account,target.Group,"",now);
            token.ThrowIfCancellationRequested();tx.CommitWrite();
            return new("Added",added);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("BlacklistAdd",ex);}
    }

    public Task<LocalBlacklistResult> UnblockAsync(ushort owner,string name,string group,CancellationToken token)
        =>ChangeBlockedAsync(owner,name,group,null,token);
    public Task<LocalBlacklistResult> NoteBlockedAsync(ushort owner,string group,string note,CancellationToken token)
        =>ChangeBlockedAsync(owner,"",group,note,token);

    private async Task<LocalBlacklistResult> ChangeBlockedAsync(ushort owner,string name,string group,string? note,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);using var tx=await db.BeginWriteAsync(token);
            if(SocialAccount(db,tx,owner) is not {} account)return new("NotFound");
            // 对方改过冒险团名时，按角色名仍然能找到。
            var rows=Blocked(db,tx,account);
            var found=rows.Where(b=>group.Length>0&&string.Equals(b.Group,group,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(found.Length!=1&&name.Length>0)
            {
                // 0x144025330 可只发当前角色名。该角色可能是被屏蔽账号的另一个角色。
                var accounts=SocialRows(db,tx,"SELECT account FROM local_entry_characters WHERE name_key=$key",
                    r=>r.GetString(0),("$key",LocalEntryRules.NameKey(name)));
                found=rows.Where(b=>accounts.Contains(b.Account)).ToArray();
            }
            if(found.Length!=1)return new("NotFound");
            var target=found[0];
            if(note is null)
            {
                using var delete=db.StoreCommand();
                delete.Transaction=tx;
                delete.CommandText="""
                    DELETE FROM local_character_social WHERE kind=1
                    AND owner_id IN (SELECT id FROM local_entry_characters WHERE account=$owner)
                    AND target_id IN (SELECT id FROM local_entry_characters WHERE account=$target)
                    """;
                delete.Parameters.AddWithValue("$owner",account);delete.Parameters.AddWithValue("$target",target.Account);
                delete.ExecuteNonQuery();
            }
            if(db is NativeStorageSql.PlayersConnection)
            {
                var notes=BlacklistNotes(db,tx,account);
                bool had=notes.Remove(target.Character.Id.ToString());
                if(!string.IsNullOrEmpty(note))notes[target.Character.Id.ToString()]=note;
                if(had||!string.IsNullOrEmpty(note))
                {
                    var sql=new Db(db,tx);
                    sql.Execute("""
                        INSERT INTO native_account_doc(account_id,domain,payload,updated_utc) VALUES(@p0,@p1,@p2,@p3)
                        ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
                        """,AdventureUid(sql,account),BlacklistNoteDomain,notes.ToJsonString(),DateTimeOffset.UtcNow.ToString("O"));
                }
            }
            token.ThrowIfCancellationRequested();tx.CommitWrite();
            return new(note is null?"Removed":"Noted",target with {Note=note??""});
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("BlacklistChange",ex);}
    }

    public async Task<IReadOnlyList<ushort>> BlockedByAsync(ushort speaker,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);using var tx=db.BeginTransaction(deferred:true);
            return SocialRows(db,tx,"""
                SELECT DISTINCT viewer.id FROM local_entry_characters me JOIN local_entry_characters mine ON mine.account=me.account
                JOIN local_character_social s ON s.target_id=mine.id AND s.kind=1
                JOIN local_entry_characters o ON o.id=s.owner_id JOIN local_entry_characters viewer ON viewer.account=o.account
                WHERE me.id=$speaker
                """,r=>checked((ushort)r.GetInt64(0)),("$speaker",(long)speaker));
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("BlacklistOwners",ex);}
    }
}
