using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public interface ILocalItemTemplates { LocalItemTemplate? Get(uint template); }
public sealed record LocalMailAttachment(long ClaimId,LocalItemAsset Asset,bool Claimed=false);
public sealed record LocalMail(long MailId,string DeliveryKey,string Fingerprint,string Sender,string Title,string Body,uint Gold,uint Created,
    ImmutableArray<LocalMailAttachment> Attachments,bool Read=false,bool Saved=false,bool Deleted=false,bool GoldClaimed=false)
{
    public bool FullyClaimed=>(Gold==0 || GoldClaimed) && Attachments.All(a=>a.Claimed);
    // 到期的是邮件领取权。附件领出后只受道具自己的有效期约束。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? ExpiresAt {get;init;}
    public bool Visible(long now)=>!Deleted&&(ExpiresAt is not {} until||now<until);
}
public sealed record LocalMailDeliveryReceipt(string Fingerprint,long MailId);
public sealed record LocalMailboxState(ImmutableArray<LocalMail> Mails,ImmutableDictionary<string,LocalMailDeliveryReceipt> DeliveryReceipts)
{
    public static LocalMailboxState Empty { get; }=new([],ImmutableDictionary<string,LocalMailDeliveryReceipt>.Empty);
    // A claim that merges an escrow instance records exactly where its quantity went.
    // Historical claimed attachments remain intact; only unclaimed assets are active owners.
    public ImmutableDictionary<long,LocalMailTransferReceipt> ClaimTransfers { get; init; }=ImmutableDictionary<long,LocalMailTransferReceipt>.Empty;
}
public sealed record LocalMailTransferTarget(Guid InstanceId,ushort Slot,uint Count);
public sealed record LocalMailTransferReceipt(long ClaimId,LocalItemAsset Source,ImmutableArray<LocalMailTransferTarget> Targets);
public sealed partial record LocalGameplayProfile
{
    public LocalMailboxState Mailbox {get;init;}=LocalMailboxState.Empty;
    partial void MaterializeReservedAssets(Func<Guid> allocate,ref LocalGameplayProfile next)
    {
        if(!Mailbox.Mails.Any(m=>m.Attachments.Any(a=>a.Asset.InstanceId==Guid.Empty)))return;
        next=next with {Mailbox=Mailbox with {Mails=Mailbox.Mails.Select(m=>m with {Attachments=m.Attachments.Select(a=>a.Asset.InstanceId==Guid.Empty
            ?a with {Asset=a.Asset with {InstanceId=allocate()}}:a).ToImmutableArray()}).ToImmutableArray()}};
    }
    partial void AppendReservedAssets(List<LocalItemAsset> assets)
    {assets.AddRange(Mailbox.Mails.SelectMany(m=>m.Attachments.Where(a=>!a.Claimed).Select(a=>a.Asset)));}
    partial void MapReservedAssets(Func<LocalItemAsset,LocalItemAsset> map,ref LocalGameplayProfile next)
    {
        // Every save maps the mailbox. Keep the same objects when nothing changes, so
        // later comparisons do not have to walk the whole mail history again.
        bool changed=false;
        var mails=Mailbox.Mails.Select(m=>m with {Attachments=m.Attachments.Select(a=>
        {
            if(a.Claimed)return a;
            var asset=map(a.Asset);if(ReferenceEquals(asset,a.Asset))return a;
            changed=true;return a with {Asset=asset};
        }).ToImmutableArray()}).ToImmutableArray();
        if(changed)next=next with {Mailbox=Mailbox with {Mails=mails}};
    }
}
public sealed record LocalSystemMailDraft(string Sender,string Title,string Body,uint Gold,ImmutableArray<LocalAssetGrant> Attachments);
public sealed record LocalMailClaimPlan(LocalMailboxState Mailbox,ImmutableArray<LocalAssetGrant> Grants,long Gold,
    ImmutableArray<(long Mail,long Claim)> Claims);
public static partial class LocalMailboxRules
{
    public static (LocalMailClaimPlan Claim,LocalAssetsSnapshot Assets) ClaimIntoInventory(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,ImmutableArray<long> ids)
    {
        var claim=Claim(account.Selected!.Gameplay.Mailbox,ids);
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:claim.Gold));
        var transfers=claim.Mailbox.ClaimTransfers;
        foreach(var grant in claim.Grants)
        {
            var source=account.Selected.Gameplay.ReservedAssets().Single(a=>a.InstanceId==grant.PreserveIdentity);
            var transfer=LocalAssetMutations.PlanMailTransfer(account,next,source);
            next=transfer.Assets;
            long id=account.Selected.Gameplay.Mailbox.Mails.SelectMany(m=>m.Attachments).Single(a=>a.Asset.InstanceId==source.InstanceId && !a.Claimed).ClaimId;
            transfers=transfers.Add(id,new(id,source,transfer.Targets));
        }
        return(claim with {Mailbox=claim.Mailbox with {ClaimTransfers=transfers}},next);
    }
    public static long StableId(string key)=>(BinaryPrimitives.ReadInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(key)))&long.MaxValue) is var id && id>0?id:1;
    public static (LocalMailboxState Next,long MailId,bool Created) Deliver(ushort recipient,LocalMailboxState before,string key,LocalSystemMailDraft draft,uint created,
        bool allowUpgrades=false)
        =>DeliverCore(recipient,before,key,draft,created,allowUpgrades,false);
    /// <summary>拍卖行成交邮件：附件保留托管实例原样（封装、强化、附魔等状态不被改写），领取时按原实例入包。</summary>
    public static (LocalMailboxState Next,long MailId,bool Created) DeliverAuction(ushort recipient,LocalMailboxState before,
        string key,string title,LocalItemAsset asset,uint created)
    {
        if(string.IsNullOrWhiteSpace(key)||key.Length>200||key!=key.Trim()||key.Any(char.IsControl)
            ||asset.InstanceId!=Guid.Empty||!LocalItemRules.ValidTemplate(asset.Template)||asset.Count==0
            ||!LocalItemRules.SupportedNew(asset)||asset.Raw119.IsDefault||asset.Raw119.Length!=119
            ||(!asset.Detail.IsDefault&&asset.Detail.Length>65536)||asset.Attributes.Locked
            ||asset.Template.Kind!=LocalItemKind.Stackable&&(asset.Count!=1||asset.Attributes.QualitySeed is 0 or >=999999999))
            throw new InvalidDataException("Auction mail attachment is invalid");
        if(asset.Detail.IsDefault)asset=asset with {Detail=ImmutableArray<byte>.Empty};
        Text(title,512);
        string body="您在拍卖行购买的道具已送达，请领取。";
        string fingerprint=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { key, title, asset })));
        long mailId=StableId($"mail:{recipient}:{key}");
        if(before.DeliveryReceipts.TryGetValue(key,out var receipt))
        {
            if(receipt.Fingerprint!=fingerprint||receipt.MailId!=mailId)throw new InvalidDataException("Delivery key already identifies a different payload");
            return(before,mailId,false);
        }
        if(before.Mails.Any(m=>m.MailId==mailId||m.DeliveryKey==key)||before.DeliveryReceipts.Any(p=>p.Value.MailId==mailId))
            throw new InvalidDataException("System mail identity collision");
        if(ActiveCount(before)>=100)throw new InvalidDataException("Visible mailbox is full");
        var attachment=new LocalMailAttachment(StableId($"mail:{recipient}:{key}:attachment:0"),asset);
        var identities=before.Mails.SelectMany(m=>m.Attachments.Select(a=>a.ClaimId).Append(m.MailId)).Concat(new long[]{attachment.ClaimId,mailId}).ToArray();
        if(identities.Distinct().Count()!=identities.Length)throw new InvalidDataException("Mail or claim identity collision");
        var mail=new LocalMail(mailId,key,fingerprint,"拍卖行",title,body,0,created,[attachment]);
        var next=before with {Mails=before.Mails.Add(mail),DeliveryReceipts=before.DeliveryReceipts.Add(key,new(fingerprint,mailId))};Validate(next);return(next,mailId,true);
    }
    private static LocalSystemMailDraft FreezeDraft(LocalSystemMailDraft draft)=>draft with
        {Attachments=draft.Attachments.Select(g=>g with
            {Raw119=g.Raw119.IsDefault?ImmutableArray.CreateRange(new byte[119]):g.Raw119,Detail=g.Detail.IsDefault?[]:g.Detail}).ToImmutableArray()};
    private static LocalMailDeliveryReceipt DeliveryProof(ushort recipient,string key,LocalSystemMailDraft frozenDraft)
        =>new(Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(frozenDraft))),StableId($"mail:{recipient}:{key}"));
    private static (LocalMailboxState Next,long MailId,bool Created) DeliverCore(ushort recipient,LocalMailboxState before,string key,LocalSystemMailDraft draft,uint created,
        bool allowUpgrades,bool timedGift,int lifetimeDays=0)
    {
        if(string.IsNullOrWhiteSpace(key) || key.Length>200 || key!=key.Trim() || key.Any(char.IsControl)
            || draft.Attachments.IsDefault || draft.Attachments.Length>100)throw new InvalidDataException("System mail identity or attachment capacity is invalid");
        Text(draft.Sender,30);Text(draft.Title,512);Text(draft.Body,512);
        var frozenDraft=FreezeDraft(draft);
        var (fingerprint,mailId)=DeliveryProof(recipient,key,frozenDraft);
        if(before.DeliveryReceipts.TryGetValue(key,out var receipt))
        {if(receipt.Fingerprint!=fingerprint || receipt.MailId!=mailId)throw new InvalidDataException("Delivery key already identifies a different payload");return(before,mailId,false);}
        if(before.Mails.Any(m=>m.MailId==mailId || m.DeliveryKey==key) || before.DeliveryReceipts.Any(p=>p.Value.MailId==mailId))
            throw new InvalidDataException("System mail identity collision");
        if(ActiveCount(before)>=100)throw new InvalidDataException("Visible mailbox is full");
        var attachments=frozenDraft.Attachments.Select((grant,index)=>
        {
            bool upgraded=grant.Attributes.Reinforcement!=0||grant.Attributes.Forge!=0||grant.Attributes.AmplificationType!=0;
            if(!LocalItemRules.ValidTemplate(grant.Template) || grant.Count==0 || grant.Count>grant.Template.StackLimit
                || grant.PreserveIdentity!=Guid.Empty || !grant.Detail.IsDefaultOrEmpty || grant.Attributes.Locked || !timedGift&&grant.Attributes.ExpiresAt is not null
                || upgraded&&!allowUpgrades || grant.Attributes.AmplificationType>4
                || grant.Attributes.InitialAmplification!=(grant.Attributes.AmplificationType!=0)
                || !LocalItemAmplificationRules.Complete(grant.Attributes.AmplificationType,grant.Attributes.AmplificationValue)
                || grant.Attributes.Enchantment!=0
                || grant.Attributes.Binding!=(timedGift&&grant.Template.InitialSealed?1:0))
                throw new InvalidDataException("System mail supports complete ordinary equipment and bounded stacks only");
            var raw=grant.Raw119.IsDefault?ImmutableArray.CreateRange(new byte[119]):grant.Raw119;
            if(allowUpgrades)
            {
                var bytes=raw.ToArray();
                bytes[10]=grant.Attributes.Reinforcement;bytes[0x57]=grant.Attributes.Forge;
                bytes[19]=grant.Attributes.AmplificationType;
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20),grant.Attributes.AmplificationValue);
                raw=bytes.ToImmutableArray();
            }
            var asset=new LocalItemAsset(Guid.Empty,grant.Template,grant.Count,LocalItemRules.GrantLocation(grant.Template),
                grant.Template.AccountCommonInventory?(ushort)0:grant.Template.FirstBagSlot,grant.Attributes,raw,[]);
            bool valid=(asset.Template.Kind==LocalItemKind.Stackable?LocalItemRules.PlainCore(asset)||LocalMonsterCardRules.RankedNew(asset):LocalItemRules.OrdinaryNew(asset))
                || allowUpgrades&&grant.Template.Kind!=LocalItemKind.Stackable&&LocalEquipmentCraftRules.Ordinary(asset);
            if(!valid || asset.Attributes.Durability>asset.Template.MaximumDurability
                || asset.Template.Kind!=LocalItemKind.Stackable && (asset.Count!=1 || asset.Attributes.QualitySeed is 0 or >=999999999))
                throw new InvalidDataException("System mail attachment core is invalid");
            return new LocalMailAttachment(StableId($"mail:{recipient}:{key}:attachment:{index}"),asset);
        }).ToImmutableArray();
        var identities=before.Mails.SelectMany(m=>m.Attachments.Select(a=>a.ClaimId).Append(m.MailId)).Concat(attachments.Select(a=>a.ClaimId).Append(mailId)).ToArray();
        if(identities.Distinct().Count()!=identities.Length)throw new InvalidDataException("Mail or claim identity collision");
        var mail=new LocalMail(mailId,key,fingerprint,draft.Sender,draft.Title,draft.Body,draft.Gold,created,attachments)
            {ExpiresAt=lifetimeDays>0?checked(created+86400L*lifetimeDays):null};
        var next=before with {Mails=before.Mails.Add(mail),DeliveryReceipts=before.DeliveryReceipts.Add(key,new(fingerprint,mailId))};Validate(next);return(next,mailId,true);
    }
    public static LocalMailClaimPlan Claim(LocalMailboxState before,ImmutableArray<long> ids,DateTimeOffset? now=null)
    {
        Batch(ids);var allowed=Project(before,now).ClaimToMail;
        if(ids.Any(id=>!allowed.ContainsKey(id)))throw new InvalidDataException("Mail claim is outside the published mailbox page");
        var mails=before.Mails.ToArray();var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();var claims=ImmutableArray.CreateBuilder<(long,long)>();long gold=0;
        foreach(long id in ids)
        {
            var candidates=mails.SelectMany((mail,position)=>mail.Deleted?[]:mail.Attachments.Any(a=>!a.Claimed)
                ?mail.Attachments.Select((attachment,index)=>(mail,position,attachment:(LocalMailAttachment?)attachment,index)).Where(x=>!x.attachment!.Claimed && x.attachment.ClaimId==id)
                :mail.MailId==id?[(mail,position,(LocalMailAttachment?)null,-1)]:[]).ToArray();
            if(candidates.Length!=1)throw new InvalidDataException("Mail claim is absent, deleted or already claimed");
            var (mail,position,attachment,index)=candidates[0];if(mail.FullyClaimed)throw new InvalidDataException("Mail assets are already claimed");
            bool includesGold=index<0 || index==Enumerable.Range(0,mail.Attachments.Length).FirstOrDefault(n=>!mail.Attachments[n].Claimed,-1);
            if(attachment is not null)
            {
                var asset=attachment.Asset;if(asset.InstanceId==Guid.Empty)throw new InvalidDataException("Mail attachment has no committed identity");
                grants.Add(new(asset.Template,asset.Count,asset.Attributes,asset.Raw119,asset.Detail,asset.InstanceId));
                mail=mail with {Attachments=mail.Attachments.SetItem(index,attachment with {Claimed=true})};
            }
            if(includesGold && !mail.GoldClaimed){gold=checked(gold+mail.Gold);mail=mail with {GoldClaimed=true};}
            mails[position]=mail with {Read=true};claims.Add((mail.MailId,id));
        }
        return new(before with {Mails=mails.ToImmutableArray()},grants.ToImmutable(),gold,claims.ToImmutable());
    }
    public static LocalMailboxState Change(LocalMailboxState before,ImmutableArray<long> ids,ushort state)
        =>ChangeVisible(before,ids,state);
    public static void Validate(LocalMailboxState mailbox)
    {
        if(mailbox.Mails.IsDefault || ActiveCount(mailbox)>100 || ActiveRows(mailbox)>255)
            throw new InvalidDataException("Mail visible/summary capacity exceeded");
        if(mailbox.DeliveryReceipts is null)throw new InvalidDataException("Mail delivery history is absent");
        // Mail and claim IDs share one namespace. Keep each attachment in the
        // uniqueness index so checking old transfers takes one lookup per claim.
        var identities=new Dictionary<long,LocalMailAttachment?>(mailbox.Mails.Length);
        foreach(var mail in mailbox.Mails)
        {
            if(mail.MailId<=0 || !identities.TryAdd(mail.MailId,null) || mail.Attachments.IsDefault || mail.Deleted && !mail.FullyClaimed)
                throw new InvalidDataException("Mail identity/state invalid");
            Text(mail.Sender,30);Text(mail.Title,512);Text(mail.Body,512);
            foreach(var a in mail.Attachments)
                if(a.ClaimId<=0 || !identities.TryAdd(a.ClaimId,a))throw new InvalidDataException("Mail claim identity duplicated");
        }
        foreach(var pair in mailbox.ClaimTransfers)
        {
            var receipt=pair.Value;
            if(receipt.ClaimId!=pair.Key || !identities.TryGetValue(pair.Key,out var attachment) || attachment is not {Claimed:true}
                || !LocalItemRules.Same(receipt.Source,attachment.Asset)
                || receipt.Source.InstanceId==Guid.Empty || receipt.Targets.IsDefaultOrEmpty || receipt.Targets.Any(t=>t.InstanceId==Guid.Empty || t.Count==0)
                || receipt.Targets.Select(t=>t.InstanceId).Distinct().Count()!=receipt.Targets.Length
                || receipt.Targets.Sum(t=>(long)t.Count)!=receipt.Source.Count)
                throw new InvalidDataException("Saved mail transfer receipt is invalid");
        }
    }
    private static void Batch(ImmutableArray<long> ids){if(ids.IsDefault || ids.Length is <1 or >100 || ids.Any(id=>id<=0) || ids.Distinct().Count()!=ids.Length)throw new InvalidDataException("Mail batch identity/count invalid");}
    private static readonly Encoding MailEncoding=CreateMailEncoding();
    private static Encoding CreateMailEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }
    private static void Text(string text,int maximum)
    {if(text is null || MailEncoding.GetByteCount(text)>maximum)throw new InvalidDataException("Mail text exceeds native capacity");}
}
