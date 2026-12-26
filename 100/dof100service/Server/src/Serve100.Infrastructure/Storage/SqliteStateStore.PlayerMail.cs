using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : ILocalPlayerMailStore,ILocalPlayerInbox
{
    public async Task<LocalPlayerMailContext> ReadPlayerMailContextAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);using var transaction=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,transaction,token);FenceAssets(current,expected);
            if(!LocalAssetsRules.SameAccountFacts(current with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition},expected))
                throw new LocalEntryLeaseException();
            var assets=await ReadAssets(db,transaction,current,token);LocalAssetsRules.Validate(assets,current);
            token.ThrowIfCancellationRequested();transaction.CommitWrite();return new(current,assets);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("PlayerMailQuery",ex);}
    }
    public ValueTask<IPreparedLocalAssetsWrite> PreparePlayerMailAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalPlayerMailPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Sender,plan.Assets,plan,token);
    private async Task RevalidatePlayerMail(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalPlayerMailPlan plan,CancellationToken token)
    {
        LocalPlayerMailValidation.ValidatePlan(account,before,plan);
        if(_currentCarryPolicy is not ILocalPlayerMailPolicy policy)
            throw new InvalidDataException("Player mail requires the existing preheated asset carry and attachment policy");
        LocalCharacter? external=null;
        if(plan.ExternalRecipient is not null)
        {
            external=await FindMailRecipient(db,tx,plan.Request.Recipient,token);
            if(external is null||external.Id!=plan.Recipient.Id)
                throw new LocalPlayerMailRejectedException(LocalPlayerMailError.RecipientMissing,"Recipient changed before delivery");
        }
        var verified=LocalPlayerMailRules.Plan(account,before,plan.Request,policy,plan.PlannedAt,plan.Operation,external);
        if(!LocalItemRules.SameAssets(verified.Assets,plan.Assets)
            || !LocalItemRules.SameProfile(verified.Sender.Gameplay,plan.Sender.Gameplay)
            || !LocalItemRules.SameProfile(verified.Recipient.Gameplay,plan.Recipient.Gameplay)
            || verified.MailId!=plan.MailId || verified.Fee!=plan.Fee)
            throw new InvalidDataException("Player mail qualification changed before the shared commit");
    }
    // 跨账号寄信只在发件人的事务里托管邮件。收件人打开邮箱或进城时，在自己的
    // 会话中把邮件转入 Gameplay.Mailbox 并同时删除托管行，不改写其他在线会话的快照。
    private const string InboxSchema="""
        CREATE TABLE IF NOT EXISTS s9a1_player_inbox(
            recipient INTEGER NOT NULL REFERENCES local_entry_characters(id) ON DELETE CASCADE,
            mail_id INTEGER NOT NULL, payload TEXT NOT NULL,
            PRIMARY KEY(recipient,mail_id));
        """;
    private static List<LocalMail> PendingMail(Db sql,ushort actor)
    {
        if(sql.Value("SELECT 1 FROM sqlite_schema WHERE name='s9a1_player_inbox'") is null)return [];
        return sql.Read("SELECT payload FROM s9a1_player_inbox WHERE recipient=@p0 ORDER BY rowid",
            r=>JsonSerializer.Deserialize<LocalMail>(r.GetString(0))??throw new InvalidDataException("Pending mail is empty"),actor);
    }
    private static void QueuePlayerMail(SqliteConnection db,SqliteTransaction tx,LocalCharacter recipient,long id)
    {
        var sql=new Db(db,tx,db is NativeStorageSql.PlayersConnection);
        var mail=recipient.Gameplay.Mailbox.Mails.Single(m=>m.MailId==id);
        if(mail.Attachments.Any(a=>a.Asset.InstanceId==Guid.Empty))throw new InvalidDataException("Unmaterialized mail attachment");
        sql.Execute(InboxSchema);
        sql.Execute("INSERT INTO s9a1_player_inbox(recipient,mail_id,payload) VALUES(@p0,@p1,@p2)",recipient.Id,id,JsonSerializer.Serialize(mail));
    }
    public async Task<LocalCharacter?> FindMailRecipientAsync(string name,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);
            using var tx=db.BeginTransaction(deferred:true);
            return await FindMailRecipient(db,tx,name,token);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("MailRecipient",ex);}
    }
    private async Task<LocalCharacter?> FindMailRecipient(SqliteConnection db,SqliteTransaction tx,string name,CancellationToken token)
    {
        var sql=new Db(db,tx,db is NativeStorageSql.PlayersConnection);
        string key=LocalEntryRules.NameKey(name);
        if(sql.Value("SELECT account FROM local_entry_characters WHERE name_key=@p0",key) is not string owner
            ||owner==LocalAccountContext.Current)return null;
        using var scope=LocalAccountContext.Use(owner);
        var account=await ReadLocalSnapshot(db,tx,token);
        var actor=account.Characters.Single(c=>LocalEntryRules.NameKey(c.Name)==key);
        var box=actor.Gameplay.Mailbox;
        return actor with {Gameplay=actor.Gameplay with {Mailbox=box with {Mails=box.Mails.AddRange(PendingMail(sql,actor.Id))}}};
    }
    public async ValueTask<IPreparedLocalAssetsWrite?> PrepareInboxAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        var actor=account.Selected??throw new LocalEntryLeaseException();
        List<LocalMail> pending;
        using(var db=await OpenLocal(token))
        using(var tx=db.BeginTransaction(deferred:true))
            pending=PendingMail(new Db(db,tx),actor.Id);
        if(pending.Count==0)return null;
        var box=actor.Gameplay.Mailbox;
        int free=100-box.Mails.Count(m=>!m.Deleted);
        int rows=255-box.Mails.Where(m=>!m.Deleted).Sum(m=>Math.Max(1,m.Attachments.Count(a=>!a.Claimed)));
        var received=new List<LocalMail>();
        foreach(var mail in pending)
        {
            if(free--<=0||(rows-=Math.Max(1,mail.Attachments.Length))<0)break;
            received.Add(mail);
        }
        if(received.Count==0)return null;
        var merged=box with {Mails=box.Mails.AddRange(received)};
        LocalMailboxRules.Validate(merged);
        var before=await ReadAssetsAsync(account,token);
        return await PrepareGameplayChangeCore(account,before,actor with {Gameplay=actor.Gameplay with {Mailbox=merged}},before,null,token,inbox:received);
    }
    private static void CompleteInbox(Db sql,ushort actor,IReadOnlyList<LocalMail> inbox)
    {
        foreach(var mail in inbox)
        {
            sql.Execute("DELETE FROM s9a1_player_inbox WHERE recipient=@p0 AND mail_id=@p1 AND payload=@p2",
                actor,mail.MailId,JsonSerializer.Serialize(mail));
            if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("Pending mail changed before delivery");
        }
    }
    private async Task SavePlayerMailRecipient(SqliteConnection db,SqliteTransaction transaction,
        LocalAccountSnapshot expected,long previousRevision,LocalCharacter recipient,CancellationToken token)
    {
        using var update=db.StoreCommand();update.Transaction=transaction;
        update.CommandText="""
            UPDATE local_entry_characters SET revision=$nextRevision,gameplay_json=$gameplay
            WHERE account=$account AND id=$recipient AND revision=$revision
            AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=$account AND owner=$owner AND epoch=$epoch
                AND phase=$phase AND selected_id=$sender AND asset_revision=$assetRevision AND cera=$oldCera);
            """;
        BindAccount(update);
        update.Parameters.AddWithValue("$nextRevision",recipient.Revision);update.Parameters.AddWithValue("$gameplay",await SerializeGameplayAsync(db,transaction,recipient.Id,recipient.Gameplay,token));
        update.Parameters.AddWithValue("$recipient",recipient.Id);update.Parameters.AddWithValue("$revision",previousRevision);
        update.Parameters.AddWithValue("$sender",expected.Selected!.Id);update.Parameters.AddWithValue("$assetRevision",expected.AssetRevision);
        update.Parameters.AddWithValue("$oldCera",expected.Cera);LocalExpected(update,expected);
        if(await update.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
    }
}
