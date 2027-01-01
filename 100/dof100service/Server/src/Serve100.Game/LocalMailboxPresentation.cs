using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

/// <summary>A bounded projection of the existing mailbox aggregate, never a second asset owner.</summary>
public sealed record LocalMailboxPage(ImmutableArray<LocalMail> Mails,int NotLoaded,int Unread,string UnreadStamp,
    ImmutableHashSet<long> UnreadIds,ImmutableDictionary<long,long> ClaimToMail,ImmutableHashSet<long> AllowedMessages);

public static partial class LocalMailboxRules
{
    public const int SavedMailLimit=10;
    // 100 版邮件详情窗口只有十个附件控件，按拆堆后的格数计算。
    public const int AttachmentSlots=10;

    public static int ActiveCount(LocalMailboxState mailbox)
    {
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return mailbox.Mails.Count(mail=>mail.Visible(now));
    }
    public static int ActiveRows(LocalMailboxState mailbox)
    {
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return mailbox.Mails.Sum(m=>m.Visible(now)?Math.Max(1,m.Attachments.Count(a=>!a.Claimed)):0);
    }
    public static LocalMailboxPage Project(LocalMailboxState mailbox,DateTimeOffset? at=null)
    {
        Validate(mailbox);
        long now=(at??DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var active=mailbox.Mails.Where(mail=>mail.Visible(now)).ToArray();
        // The native list carries every active letter in creation order, saved ones included.
        // The same projection bounds what may be claimed or have its state changed.
        var mails=active.OrderBy(mail=>mail.Created).ThenBy(mail=>mail.MailId).ToImmutableArray();
        var claims=ImmutableDictionary.CreateBuilder<long,long>();
        foreach(var mail in mails)
        {
            // 旧存档中可能已投递超长信。保留全部原始 ID，每次仅开放和 N97 相同的一批。
            var attachments=mail.Attachments.Where(attachment=>!attachment.Claimed).Take(AttachmentSlots).ToArray();
            foreach(var attachment in attachments)claims.Add(attachment.ClaimId,mail.MailId);
            if(attachments.Length==0 && mail.Gold>0 && !mail.GoldClaimed)claims.Add(mail.MailId,mail.MailId);
        }
        var unread=active.Where(mail=>!mail.Read).Select(mail=>mail.MailId).ToImmutableHashSet();
        // IDs are historical positive 63-bit hashes. Their numeric maximum is not an arrival sequence.
        var identityBytes=new byte[unread.Count*sizeof(long)];int index=0;
        foreach(long id in unread.Order())BinaryPrimitives.WriteInt64LittleEndian(identityBytes.AsSpan(index++*sizeof(long)),id);
        string stamp=unread.IsEmpty?string.Empty:Convert.ToHexString(SHA256.HashData(identityBytes));
        return new(mails,0,unread.Count,stamp,unread,claims.ToImmutable(),
            mails.Select(mail=>mail.MailId).ToImmutableHashSet());
    }

    /// <summary>GM 删除：没领的附件和金币随邮件一起作废，不进背包。</summary>
    public static LocalMailboxState Discard(LocalMailboxState before,ImmutableArray<long> ids)
    {
        Batch(ids);
        var next=before.Mails.ToArray();
        foreach(long id in ids)
        {
            int index=Array.FindIndex(next,mail=>mail.MailId==id);
            if(index<0||next[index].Deleted||next[index].Saved)throw new InvalidDataException("Mail is absent, deleted or saved");
            next[index]=next[index] with {Deleted=true,Read=true,GoldClaimed=next[index].GoldClaimed||next[index].Gold>0,
                Attachments=next[index].Attachments.Select(a=>a.Claimed?a:a with {Claimed=true}).ToImmutableArray()};
        }
        return before with {Mails=next.ToImmutableArray()};
    }
    // 领取会留下转移记录且不会同时删信；只有 GM 丢弃会让附件在删信的同一次提交里直接作废。
    internal static HashSet<Guid> Discarded(LocalMailboxState previous,LocalMailboxState next)
    {
        var ids=new HashSet<Guid>();
        foreach(var old in previous.Mails.Where(mail=>!mail.Deleted))
            if(next.Mails.FirstOrDefault(mail=>mail.MailId==old.MailId) is {Deleted:true})
                foreach(var attachment in old.Attachments.Where(a=>!a.Claimed&&!next.ClaimTransfers.ContainsKey(a.ClaimId)))
                    ids.Add(attachment.Asset.InstanceId);
        return ids;
    }

    public static LocalMailboxState ChangeVisible(LocalMailboxState before,ImmutableArray<long> ids,ushort state)
    {
        Batch(ids);
        if(state is not (0 or 2 or 3))throw new InvalidDataException("Unsupported mail state");
        var page=Project(before);
        if(ids.Any(id=>!page.AllowedMessages.Contains(id)))throw new InvalidDataException("Mail state identity is outside the current page");
        var next=before.Mails.ToArray();int saved=page.Mails.Count(mail=>mail.Saved);bool changed=false;
        foreach(long id in ids)
        {
            int index=Array.FindIndex(next,mail=>mail.MailId==id);var mail=next[index];
            if(state==0 && !mail.FullyClaimed)throw new InvalidDataException("Mail assets must be claimed before deletion");
            if(state==3 && !mail.Saved && saved++>=SavedMailLimit)throw new InvalidDataException("Saved mailbox is full");
            var updated=state switch
            {
                0=>mail with {Deleted=true},
                2=>mail with {Read=true},
                _=>mail.Saved?mail:mail with {Saved=true,Read=true}
            };
            next[index]=updated;changed|=updated!=mail;
        }
        return changed?before with {Mails=next.ToImmutableArray()}:before;
    }
}
