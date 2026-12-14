using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

/// <summary>A bounded projection of the existing mailbox aggregate, never a second asset owner.</summary>
public sealed record LocalMailboxPage(ImmutableArray<LocalMail> Mails,int NotLoaded,int Unread,string UnreadStamp,
    ImmutableHashSet<long> UnreadIds,ImmutableDictionary<long,long> ClaimToMail,ImmutableHashSet<long> AllowedMessages);

public static partial class LocalMailboxRules
{
    public const int OrdinaryPageSize=20,SavedMailLimit=10;

    public static LocalMailboxPage Project(LocalMailboxState mailbox)
    {
        Validate(mailbox);
        var active=mailbox.Mails.Where(mail=>!mail.Deleted).ToArray();
        var ordinary=active.Where(mail=>!mail.Saved).OrderBy(mail=>mail.Created).ThenBy(mail=>mail.MailId).ToArray();
        // Keep every historical saved letter reachable, including aggregates saved before the ten-letter policy.
        var mails=ordinary.Take(OrdinaryPageSize).OrderByDescending(mail=>mail.Created).ThenByDescending(mail=>mail.MailId)
            .Concat(active.Where(mail=>mail.Saved).OrderByDescending(mail=>mail.Created).ThenByDescending(mail=>mail.MailId)).ToImmutableArray();
        var claims=ImmutableDictionary.CreateBuilder<long,long>();
        foreach(var mail in mails)
        {
            var attachments=mail.Attachments.Where(attachment=>!attachment.Claimed).ToArray();
            foreach(var attachment in attachments)claims.Add(attachment.ClaimId,mail.MailId);
            if(attachments.Length==0 && mail.Gold>0 && !mail.GoldClaimed)claims.Add(mail.MailId,mail.MailId);
        }
        var unread=active.Where(mail=>!mail.Read).Select(mail=>mail.MailId).ToImmutableHashSet();
        // IDs are historical positive 63-bit hashes. Their numeric maximum is not an arrival sequence.
        var identityBytes=new byte[unread.Count*sizeof(long)];int index=0;
        foreach(long id in unread.Order())BinaryPrimitives.WriteInt64LittleEndian(identityBytes.AsSpan(index++*sizeof(long)),id);
        string stamp=unread.IsEmpty?string.Empty:Convert.ToHexString(SHA256.HashData(identityBytes));
        return new(mails,Math.Max(0,ordinary.Length-OrdinaryPageSize),unread.Count,stamp,unread,claims.ToImmutable(),
            mails.Select(mail=>mail.MailId).ToImmutableHashSet());
    }

    public static LocalMailboxState ChangeVisible(LocalMailboxState before,ImmutableArray<long> ids,ushort state)
    {
        Batch(ids);
        if(state is not (0 or 2 or 3))throw new InvalidDataException("Unsupported mail state");
        var page=Project(before);
        if(ids.Any(id=>!page.AllowedMessages.Contains(id)))throw new InvalidDataException("Mail state identity is outside the current page");
        var next=before.Mails.ToArray();int saved=next.Count(mail=>!mail.Deleted && mail.Saved);bool changed=false;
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
