using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    private const string AccountFriendDomain="s9a1_account_friends";
    private static LocalAccountFriends FriendBook(Db sql,long uid,long now)
    {
        var book=AdventureDoc(sql,uid,AccountFriendDomain) is {} text
            ?JsonSerializer.Deserialize<LocalAccountFriends>(text)??throw new InvalidDataException("Invalid account friend list")
            :new LocalAccountFriends();
        book.Expire(now);
        return book;
    }

    public async Task<LocalAccountFriendResult> EditAccountFriendsAsync(LocalAccountSnapshot owner,LocalAccountFriendEdit edit,CancellationToken token)
    {
        if(_playersRoot is null||owner.Selected is not {} actor)return new(3);
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            var sql=new Db(db,tx,local:true);
            if(sql.Value("""
                SELECT 1 FROM local_entry_accounts WHERE account=@p0 AND owner=@p1 AND epoch=@p2 AND selected_id=@p3
                """,owner.Account,owner.OwnerGuid.ToString("N"),owner.Epoch,actor.Id)==null)return new(3);
            long myId=AdventureUid(sql,owner.Account);
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var book=FriendBook(sql,myId,now);
            LocalAccountFriendResult outcome;
            if(edit.Opcode==1675&&edit.Groups is {Length:4} groups)
            {
                book.Groups=groups;
                outcome=new(0);
            }
            else
            {
                string? myName=sql.Value("SELECT name FROM native_adventure_account WHERE account_id=@p0",myId) as string;
                if(!LocalAdventureName.Named(myName))return new(3);
                var matches=sql.Read("""
                    SELECT a.native_id,a.local_key,n.name FROM s9a1_accounts a
                    JOIN native_adventure_account n ON n.account_id=a.native_id WHERE n.name=@p0 COLLATE NOCASE
                    """,r=>(Id:r.GetInt64(0),Account:r.GetString(1),Name:r.GetString(2)),edit.Name);
                // C1431 也可以从角色菜单按角色名发起；团名优先，申请和回执仍使用实际团名。
                if(edit.Opcode==1431&&matches.Count==0)
                    matches=sql.Read("""
                        SELECT a.native_id,a.local_key,n.name FROM local_entry_characters c
                        JOIN s9a1_accounts a ON a.local_key=c.account
                        JOIN native_adventure_account n ON n.account_id=a.native_id WHERE c.name_key=@p0
                        """,r=>(Id:r.GetInt64(0),Account:r.GetString(1),Name:r.GetString(2)),LocalEntryRules.NameKey(edit.Name));
                if(matches.Count!=1||matches[0].Id==myId||!LocalAdventureName.Named(matches[0].Name))return new(3);
                var peer=matches[0];
                // 申请与接受都用原生“对方不可用”的错误 3。悄悄话的屏蔽码 0x4D 在这两个窗口没有提示。
                if(edit.Opcode is 1431 or 1432&&SocialBlockedPair(db,tx,owner.Account,peer.Account))return new(3);
                var other=FriendBook(sql,peer.Id,now);
                ushort error=book.Edit(myId,peer.Id,other,edit,now);
                if(error!=0)return new(error);
                if(edit.Opcode!=1435)
                    WriteAdventureDoc(sql,peer.Id,AccountFriendDomain,JsonSerializer.Serialize(other));
                outcome=new(0,peer.Name,edit.Opcode==1435?"":peer.Account,myName!);
            }
            WriteAdventureDoc(sql,myId,AccountFriendDomain,JsonSerializer.Serialize(book));
            token.ThrowIfCancellationRequested();tx.CommitWrite();
            return outcome;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AccountFriendEdit",ex);}
    }

    public async Task<LocalAccountFriendView?> ReadAccountFriendsAsync(ushort actor,bool leaving,CancellationToken token)
    {
        if(_playersRoot is null)return null;
        try
        {
            using var db=await OpenLocal(token);
            using var tx=leaving?await db.BeginWriteAsync(token):db.BeginTransaction(deferred:true);
            var sql=new Db(db,tx,local:true);
            if(sql.Value("""
                SELECT a.native_id FROM local_entry_characters c JOIN s9a1_accounts a ON a.local_key=c.account WHERE c.id=@p0
                """,actor) is not long uid)return null;
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var book=FriendBook(sql,uid,now);
            if(book.Contacts.Count==0)return new(book.Groups,[]);
            if(leaving)
            {
                book.OfflineSince=now;book.LastActor=actor;
                WriteAdventureDoc(sql,uid,AccountFriendDomain,JsonSerializer.Serialize(book));
            }
            // 只投影每个账号的一个角色。优先当前选角，离线时显示最后退出的角色，删角后选剩余角色。
            var contacts=book.Contacts.ToDictionary(x=>x.Id);
            var rows=sql.Read($"""
                SELECT {SocialCharacterColumns},a.native_id,a.local_key,n.name,coalesce(json_extract(d.payload,'$.OfflineSince'),0)
                FROM json_each(@p0) ids JOIN s9a1_accounts a ON a.native_id=ids.value
                JOIN native_adventure_account n ON n.account_id=a.native_id
                JOIN local_entry_accounts e ON e.account=a.local_key
                LEFT JOIN native_account_doc d ON d.account_id=a.native_id AND d.domain=@p1
                JOIN local_entry_characters c ON c.account=a.local_key AND c.id=coalesce(e.selected_id,
                    (SELECT id FROM local_entry_characters WHERE account=e.account AND id=json_extract(d.payload,'$.LastActor')),
                    (SELECT MIN(id) FROM local_entry_characters WHERE account=e.account))
                ORDER BY ids.key
                """,r=>new LocalAccountFriendRow(contacts[r.GetInt64(5)],r.GetString(6),r.GetString(7),ReadSocialCharacter(r),r.GetInt64(8)),
                JsonSerializer.Serialize(contacts.Keys),AccountFriendDomain);
            if(leaving){token.ThrowIfCancellationRequested();tx.CommitWrite();}
            return new(book.Groups,[..rows]);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AccountFriendRead",ex);}
    }
}
