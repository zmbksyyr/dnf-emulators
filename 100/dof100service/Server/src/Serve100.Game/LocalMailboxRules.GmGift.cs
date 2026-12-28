using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalMailboxRules
{
    // GmWeb/js/stackables.js advertises up to ten stacks. Each attachment must
    // still obey its own PVF limit and receive a distinct claim/instance identity.
    public static uint GmMailMaximumCount(LocalItemTemplate template)
        =>template.Kind==LocalItemKind.Stackable?(uint)Math.Min((ulong)template.StackLimit*10,1_000_000UL):1;

    internal static ImmutableArray<LocalAssetGrant> GmMailAttachments(LocalAssetGrant grant)
    {
        if(grant.Count==0||grant.Count>GmMailMaximumCount(grant.Template)||grant.Template.StackLimit==0)
            throw new InvalidDataException("GM mail quantity exceeds the attachment limit");
        var rows=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        for(uint remaining=grant.Count;remaining>0;)
        {
            uint count=Math.Min(remaining,grant.Template.StackLimit);
            rows.Add(grant with {Count=count});remaining-=count;
        }
        return rows.ToImmutable();
    }

    internal static (LocalMailboxState Next,long MailId,bool Created) DeliverGift(ushort recipient,LocalMailboxState before,
        string key,LocalSystemMailDraft draft,uint created)
    {
        if(draft.Attachments.Length<=AttachmentSlots)return DeliverCore(recipient,before,key,draft,created,false,true);
        // 整份赠礼仍由调用方一次提交。首封沿用原投递键并携带金币，续封只放剩下的附件。
        var first=DeliverCore(recipient,before,key,draft with {Attachments=draft.Attachments[..AttachmentSlots]},created,false,true);
        var next=first.Next;
        for(int start=AttachmentSlots;start<draft.Attachments.Length;start+=AttachmentSlots)
        {
            int end=Math.Min(start+AttachmentSlots,draft.Attachments.Length);
            var part=draft with {Gold=0,Attachments=draft.Attachments[start..end]};
            next=DeliverCore(recipient,next,$"{key}:part:{start/AttachmentSlots+1}",part,created,false,true).Next;
        }
        return (next,first.MailId,first.Created);
    }

    // Only the GM owner can create this mail. The PVF grant factory derives the expiry
    // and raw core together from the same timestamp as the mail, never from web input.
    internal static (LocalMailboxState Next,long MailId,bool Created) DeliverGmGift(ushort recipient,
        LocalMailboxState before,string key,string reason,LocalItemTemplate template,uint count,uint quality,uint created)
    {
        if(!template.PvfGiftItem&&!template.CashPackage&&!template.CashPackageReward)
            throw new InvalidDataException("GM gift mail requires a prepared PVF gift source");
        var grant=LocalGiftBoxRules.Grant(template,count,DateTimeOffset.FromUnixTimeSeconds(created),quality);
        return DeliverCore(recipient,before,key,new("S7 GM","GM 发放",reason,0,GmMailAttachments(grant)),created,false,true);
    }
}
