using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalPlayerMailError
{
    None,Invalid,RecipientMissing,SelfSend,Empty,InsufficientGold,ReceiverGoldLimit,DailyGoldLimit,
    SenderLevel,InvalidAttachment,NotTradable,AccountBound,LimitedPeriod,ExpiredItem,ItemLocked,
    InvalidPhase,PersistenceFailure
}
public enum LocalPlayerMailStatus { RecipientFound,Sent,Replayed,Rejected,LeaseLost,PersistenceFailure }
public enum LocalMailAttachmentRule { Unsupported,Free,Account,Sealed,TradeLimit }
public sealed record LocalPlayerMailAttachmentPolicy(uint TemplateId,string ResourceHash,LocalMailAttachmentRule Rule,bool LifetimeRestricted=false);
public interface ILocalPlayerMailPolicy : ILocalAssetCarryPolicy
{
    LocalPlayerMailAttachmentPolicy? Attachment(uint templateId);
}
public sealed record LocalMailSendQuota(int DayId,long SentGold)
{
    public static LocalMailSendQuota Empty { get; }=new(0,0);
}
public sealed partial record LocalGameplayProfile
{
    public LocalMailSendQuota MailSendQuota { get; init; }=LocalMailSendQuota.Empty;
}
public sealed record LocalPlayerMailAttachmentInput(byte Space,ushort Slot,uint TemplateId,uint Count);
public abstract record LocalPlayerMailCommand(ushort Sequence) : SessionCommand;
public sealed record LocalPlayerMailRecipientCommand(ushort Seq,string Name,byte Region=0,bool Gift=false) : LocalPlayerMailCommand(Seq);
public sealed record LocalPlayerMailSendCommand(ushort Seq,string Recipient,uint Gold,ImmutableArray<LocalPlayerMailAttachmentInput> Attachments,
    string Body,uint SpecialRecipient=0,byte Region=0) : LocalPlayerMailCommand(Seq);
public sealed record LocalPlayerMailContext(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets);
public sealed record LocalPlayerMailPlan(LocalAssetsSnapshot Assets,LocalCharacter Sender,LocalCharacter Recipient,long MailId,uint Fee,
    LocalPlayerMailSendCommand Request,long PlannedAt,Guid Operation,LocalCharacter? ExternalRecipient=null);
public interface ILocalPlayerInbox
{
    Task<LocalCharacter?> FindMailRecipientAsync(string name,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite?> PrepareInboxAsync(LocalAccountSnapshot account,CancellationToken token);
}
public sealed record LocalReceiveMailCommand : SessionCommand;
internal sealed record LocalPlayerMailConfirmation(Guid Owner,long Epoch,ushort Sender,ushort Recipient,byte Region) : IModuleState
{
    public static LocalPlayerMailConfirmation Empty { get; }=new(Guid.Empty,0,0,0,0);
}
public interface ILocalPlayerMailStore
{
    Task<LocalPlayerMailContext> ReadPlayerMailContextAsync(LocalAccountSnapshot expected,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PreparePlayerMailAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalPlayerMailPlan plan,CancellationToken token);
}
public sealed record LocalPlayerMailReplay(string Request,long SenderRevision,long RecipientRevision,long AccountRevision,
    LocalPlayerMailOutcome Result) : IModuleState;
public sealed record LocalPlayerMailOutcome(LocalPlayerMailStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalCharacter? Recipient=null,long MailId=0,uint Fee=0,string? Reason=null,LocalPlayerMailError Error=LocalPlayerMailError.None,
    bool Apply=false,LocalPlayerMailReplay? Replay=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    internal LocalPlayerMailConfirmation? Confirmation { get; init; }
    public ImmutableArray<IModuleState> StateChanges=>Confirmation is not null?[Confirmation]:
        !Apply || Assets is null?[]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}
public sealed class LocalPlayerMailRejectedException(LocalPlayerMailError error,string reason) : Exception(reason)
{
    public LocalPlayerMailError Error { get; }=error;
}

public static class LocalPlayerMailRules
{
    public static uint Fee(uint gold,int attachments)
    {
        if(gold>int.MaxValue || attachments is <0 or >10)throw Reject(LocalPlayerMailError.Invalid,"Mail fee inputs are outside native bounds");
        return checked((uint)(attachments==0?100:1000*attachments)+(uint)Math.Min(10000L,(long)gold*5/100));
    }
    public static int DayId(long now)
    {
        var day=DateTimeOffset.FromUnixTimeSeconds(now).UtcDateTime.AddHours(2);
        return checked(day.Year*10000+day.Month*100+day.Day);
    }
    public static long DailyGoldLimit(byte level)=>10000L*level*level;
    public static LocalCharacter Recipient(LocalAccountSnapshot account,string name,byte region,LocalCharacter? external=null)
    {
        // 本服所有大区共用唯一角色名目录。0 为默认区，客户端可选区为 1..249。
        if(region>=250 || !TextFits(name,19,19) || string.IsNullOrWhiteSpace(name))
            throw Reject(LocalPlayerMailError.Invalid,"Recipient query fields are unsupported");
        var recipient=external??account.Characters.SingleOrDefault(c=>LocalEntryRules.NameKey(c.Name)==LocalEntryRules.NameKey(name));
        if(recipient is null||LocalEntryRules.NameKey(recipient.Name)!=LocalEntryRules.NameKey(name))
            throw Reject(LocalPlayerMailError.RecipientMissing,"Recipient was not found");
        if(recipient.Id==account.Selected!.Id)throw Reject(LocalPlayerMailError.SelfSend,"A player cannot send mail to the selected character");
        return recipient;
    }
    public static LocalPlayerMailPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPlayerMailSendCommand send,
        ILocalPlayerMailPolicy policy,long now,Guid operation,LocalCharacter? external=null)
    {
        LocalAssetsRules.Validate(before,account);
        if(send.Attachments.IsDefault || send.Attachments.Length>10 || send.Attachments.Any(a=>a is null)
            || send.SpecialRecipient!=0 || send.Gold>int.MaxValue || !TextFits(send.Body,510,255) || operation==Guid.Empty)
            throw Reject(LocalPlayerMailError.Invalid,"Player mail fields are invalid or unsupported");
        var sender=account.Selected!;var recipient=Recipient(account,send.Recipient,send.Region,external);
        if(sender.Level<5)throw Reject(LocalPlayerMailError.SenderLevel,"Player mail requires level five");
        if(send.Gold==0 && send.Attachments.IsEmpty && send.Body.Length==0)throw Reject(LocalPlayerMailError.Empty,"Mail has no body or assets");
        uint fee=Fee(send.Gold,send.Attachments.Length);long debit=checked((long)fee+send.Gold);
        if(debit>before.Gold)throw Reject(LocalPlayerMailError.InsufficientGold,"Mail gold and postage exceed the sender balance");
        if(send.Gold>LocalGoldExpansionRules.CarryLimit(recipient,policy))throw Reject(LocalPlayerMailError.ReceiverGoldLimit,"Attached gold exceeds the recipient carry limit");
        int day=DayId(now);var quota=sender.Gameplay.MailSendQuota;
        if(quota.DayId<0 || quota.SentGold<0)throw Reject(LocalPlayerMailError.Invalid,"Saved player mail quota is invalid");
        long sent=checked((quota.DayId==day?quota.SentGold:0)+send.Gold);
        if(sent>DailyGoldLimit(sender.Level))throw Reject(LocalPlayerMailError.DailyGoldLimit,"Player mail daily gold quota exceeded");
        var original=LocalItemRules.All(before);var rows=original.ToList();var sources=new HashSet<ushort>();
        var attachments=ImmutableArray.CreateBuilder<LocalMailAttachment>();
        string key="player:"+operation.ToString("N");long mailId=LocalMailboxRules.StableId($"mail:{recipient.Id}:{key}");
        foreach(var input in send.Attachments)
        {
            if(input.Space!=0 || !sources.Add(input.Slot) || input.Count==0 || input.Count>int.MaxValue || input.TemplateId>int.MaxValue)
                throw Reject(LocalPlayerMailError.InvalidAttachment,"Player mail source space, slot or amount is invalid");
            var row=rows.SingleOrDefault(a=>a.Location==0 && a.Slot==input.Slot);
            if(row is null || row.Template.TemplateId!=input.TemplateId || input.Count>row.Count
                || row.Template.Kind!=LocalItemKind.Stackable && input.Count!=1)
                throw Reject(LocalPlayerMailError.InvalidAttachment,"Player mail source differs from the complete held instance");
            var definition=policy.Attachment(input.TemplateId);
            if(definition is null || definition.TemplateId!=row.Template.TemplateId || definition.ResourceHash!=row.Template.ResourceHash)
                throw Reject(LocalPlayerMailError.InvalidAttachment,"Player mail template policy is unavailable or changed");
            if(row.Attributes.Locked)throw Reject(LocalPlayerMailError.ItemLocked,"Player mail source is locked");
            if(external is not null&&definition.Rule==LocalMailAttachmentRule.Account)
                throw Reject(LocalPlayerMailError.AccountBound,"An account-bound attachment cannot be sent to another account");
            if(external is not null&&LocalTradeRules.Tradable(row,policy)!=LocalTradeError.None)
                throw Reject(LocalPlayerMailError.NotTradable,"The attachment cannot leave its account");
            if(row.Attributes.ExpiresAt is not null || definition.LifetimeRestricted)
                throw Reject(row.Attributes.ExpiresAt is {} end && end<=now?LocalPlayerMailError.ExpiredItem:LocalPlayerMailError.LimitedPeriod,"Timed assets cannot be mailed");
            if(!row.Detail.IsEmpty || row.Attributes.Binding!=0 || definition.Rule is not (LocalMailAttachmentRule.Free or LocalMailAttachmentRule.Account))
                throw Reject(LocalPlayerMailError.NotTradable,"Player mail cannot prove this instance's attachment permission");
            // Splits keep the full frozen core and allocate their new identity only inside the shared transaction.
            var escrow=row with {InstanceId=input.Count==row.Count?row.InstanceId:Guid.Empty,Count=input.Count};
            attachments.Add(new(LocalMailboxRules.StableId($"mail:{recipient.Id}:{key}:attachment:{attachments.Count}"),escrow));
            rows.Remove(row);if(input.Count<row.Count)rows.Add(row with {Count=row.Count-input.Count});
        }
        string fingerprint=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {Sender=sender.Id,Recipient=recipient.Id,send.Gold,send.Body,Attachments=attachments.ToImmutable()})));
        var letter=new LocalMail(mailId,key,fingerprint,sender.Name,string.Empty,send.Body,send.Gold,checked((uint)now),attachments.ToImmutable());
        var mailbox=recipient.Gameplay.Mailbox with {Mails=recipient.Gameplay.Mailbox.Mails.Add(letter)};
        LocalMailboxRules.Validate(mailbox);
        return new(LocalItemRules.WithItems(before,rows) with {Gold=before.Gold-debit},
            sender with {Gameplay=sender.Gameplay with {MailSendQuota=new(day,sent)}},
            recipient with {Gameplay=recipient.Gameplay with {Mailbox=mailbox}},mailId,fee,send,now,operation,external);
    }
    public static bool TextFits(string? value,int bytes,int characters)
    {
        if(value is null || value.Contains('\0') || value.Length>characters)return false;
        try {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetByteCount(value)<=bytes;}
        catch(EncoderFallbackException){return false;}
    }
    private static LocalPlayerMailRejectedException Reject(LocalPlayerMailError error,string reason)=>new(error,reason);
}

public sealed class LocalPlayerMailExecutor(ILocalPlayerMailStore store,ILocalPlayerMailPolicy policy,ICommandExecutor inner,TimeProvider? clock=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalReceiveMailCommand&&store is ILocalPlayerInbox inbox)
        {
            var owner=context.Snapshot.Get<LocalAccountSnapshot>();
            if(owner is {Phase:LocalEntryPhase.TownReady,Selected:not null}&&LocalEntryRules.Owns(owner,context.SessionId)
                &&await inbox.PrepareInboxAsync(owner,token) is {} delivery)
                return new("LocalInbox",Prepared:new Received(delivery));
            return new("LocalInboxEmpty");
        }
        if(command is not LocalPlayerMailCommand mail)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Failure(LocalPlayerMailStatus status,LocalPlayerMailError error,string? reason=null)=>new("LocalPlayerMail",
            new LocalPlayerMailOutcome(status,account,assets,Reason:reason,Error:error)
            {Confirmation=mail is LocalPlayerMailRecipientCommand {Gift:false}?LocalPlayerMailConfirmation.Empty:null});
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalPlayerMailStatus.LeaseLost,LocalPlayerMailError.Invalid);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Failure(LocalPlayerMailStatus.Rejected,LocalPlayerMailError.InvalidPhase,"Player mail requires the selected ready town owner");
        try
        {
            var durable=await store.ReadPlayerMailContextAsync(account,token);token.ThrowIfCancellationRequested();
            var before=durable.Assets;
            string name=mail is LocalPlayerMailRecipientCommand lookup?lookup.Name:((LocalPlayerMailSendCommand)mail).Recipient;
            LocalCharacter? external=null;
            if(store is ILocalPlayerInbox directory&&LocalPlayerMailRules.TextFits(name,19,19)
                &&!durable.Account.Characters.Any(c=>LocalEntryRules.NameKey(c.Name)==LocalEntryRules.NameKey(name)))
                external=await directory.FindMailRecipientAsync(name,token);
            if(mail is LocalPlayerMailRecipientCommand query)
            {
                var recipient=LocalPlayerMailRules.Recipient(durable.Account,query.Name,query.Region,external);
                return new("LocalPlayerMail",new LocalPlayerMailOutcome(LocalPlayerMailStatus.RecipientFound,account,before,recipient)
                {Confirmation=query.Gift?null:new(account.OwnerGuid,account.Epoch,account.Selected!.Id,recipient.Id,query.Region)});
            }
            var send=(LocalPlayerMailSendCommand)mail;
            if(send.Attachments.IsDefault || send.Attachments.Any(a=>a is null))throw new InvalidDataException("Player mail attachments are unavailable");
            string request=JsonSerializer.Serialize(send);
            if(context.Snapshot.Get<LocalPlayerMailReplay>() is {} replay && replay.Request==request
                && replay.SenderRevision==before.Revision && replay.AccountRevision==before.AccountRevision
                && replay.Result.Account.OwnerGuid==account.OwnerGuid && replay.Result.Account.Epoch==account.Epoch
                && replay.Result.Account.Selected?.Id==account.Selected!.Id
                && (external is not null?external.Id==replay.Result.Recipient?.Id:
                    durable.Account.Characters.SingleOrDefault(c=>c.Id==replay.Result.Recipient?.Id)?.Revision==replay.RecipientRevision))
                return new("LocalPlayerMail",replay.Result with {Result=LocalPlayerMailStatus.Replayed,Account=account,Assets=before,Apply=true,Replay=replay});
            long now=(clock??TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
            var plan=LocalPlayerMailRules.Plan(durable.Account,before,send,policy,now,Guid.NewGuid(),external);
            // 原生非零区由 C324 确认后沿用。校验本会话的发件角色和重新按名解析的收件角色，C136 赠礼不能代替确认。
            if(send.Region!=0 && context.Snapshot.Get<LocalPlayerMailConfirmation>()!=
                new LocalPlayerMailConfirmation(account.OwnerGuid,account.Epoch,plan.Sender.Id,plan.Recipient.Id,send.Region))
                return Failure(LocalPlayerMailStatus.Rejected,LocalPlayerMailError.RecipientMissing,"Mail recipient or region was not confirmed");
            var write=await store.PreparePlayerMailAsync(account,before,plan,token);
            try{return new("LocalPlayerMail",Prepared:new Prepared(write,account,before,plan,request));}
            catch{write.Dispose();throw;}
        }
        catch(LocalPlayerMailRejectedException ex){return Failure(LocalPlayerMailStatus.Rejected,ex.Error,ex.Message);}
        catch(LocalEntryLeaseException){return Failure(LocalPlayerMailStatus.LeaseLost,LocalPlayerMailError.Invalid);}
        catch(LocalEntryPersistenceException ex){return Failure(LocalPlayerMailStatus.PersistenceFailure,LocalPlayerMailError.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Failure(LocalPlayerMailStatus.Rejected,LocalPlayerMailError.InvalidAttachment,ex.Message);}
        catch(OverflowException){return Failure(LocalPlayerMailStatus.Rejected,LocalPlayerMailError.Invalid,"Player mail quantity or wallet overflow");}
    }
    private sealed class Received(IPreparedLocalAssetsWrite write) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; }=new("LocalInbox",new LocalCommerceOutcome(LocalCommerceStatus.MailDelivered,
            write.ProposedAccount,write.ProposedAssets,Apply:true));
        public CommandEffect? Commit(){write.Commit();return null;}
        public void Dispose()=>write.Dispose();
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        public CommandEffect Success { get; }
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPlayerMailPlan plan,string request)
        {
            _write=write;LocalPlayerMailValidation.ValidatePrepared(account,before,plan,write.ProposedAccount,write.ProposedAssets);
            var recipient=plan.ExternalRecipient is null?write.ProposedAccount.Characters.Single(c=>c.Id==plan.Recipient.Id):plan.Recipient;
            var result=new LocalPlayerMailOutcome(LocalPlayerMailStatus.Sent,write.ProposedAccount,write.ProposedAssets,recipient,plan.MailId,plan.Fee,Apply:true);
            var replay=new LocalPlayerMailReplay(request,write.ProposedAssets.Revision,recipient.Revision,write.ProposedAssets.AccountRevision,result);
            Success=new("LocalPlayerMail",result with {Replay=replay});
            _failure=new("LocalPlayerMail",new LocalPlayerMailOutcome(LocalPlayerMailStatus.PersistenceFailure,account,before,Reason:"Commit",Error:LocalPlayerMailError.PersistenceFailure));
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
