using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public sealed record LocalMailAttachmentView(long ClaimId,LocalCommerceItemView Item,bool Claimed);
public sealed record LocalMailView(long Id,string Sender,string Body,uint Gold,uint Created,IReadOnlyList<LocalMailAttachmentView> Attachments,
    bool Read,bool Saved,bool Deleted,bool GoldClaimed);

/// <summary>Matched100 mailbox342C370/4FB40F0: U64 message/claim IDs and independent153-byte cores.</summary>
public static class LocalMailPackets
{
    private static readonly Encoding TextEncoding=EncodingForClient();
    private static Encoding EncodingForClient(){Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    public static byte[] Open(IReadOnlyList<LocalMailView> mails)=>new PacketWriter(3).U8(1).U16(checked((ushort)mails.Count(m=>!m.Deleted))).Bytes();
    public static byte[] Alarm(IReadOnlyList<LocalMailView> mails)=>new PacketWriter(2).U16(checked((ushort)mails.Count(m=>!m.Deleted&&!m.Read))).Bytes();
    public static byte[] Mailbox(IReadOnlyList<LocalMailView> all)
    {
        var mails=all.Where(m=>!m.Deleted).OrderByDescending(m=>m.Created).ToArray();
        if(mails.Length>100 || mails.Select(m=>m.Id).Distinct().Count()!=mails.Length)throw new ProtocolException("Mailbox letter count or identity invalid");
        var summaries=new List<(LocalMailView Mail,LocalMailAttachmentView? Attachment,bool Gold)>();
        foreach(var mail in mails)
        {
            int added=0;foreach(var attachment in mail.Attachments.Where(a=>!a.Claimed))summaries.Add((mail,attachment,added++==0&&!mail.GoldClaimed));
            if(added==0)summaries.Add((mail,null,!mail.GoldClaimed));
        }
        if(summaries.Count>255 || summaries.Select(s=>s.Attachment?.ClaimId??s.Mail.Id).Distinct().Count()!=summaries.Count)throw new ProtocolException("Mailbox summary count or claim identities invalid");
        var w=new PacketWriter().U8((byte)summaries.Count).U8(0);
        foreach(var (mail,attachment,gold) in summaries)
        {
            w.I64(attachment?.ClaimId??mail.Id).U32(0).Block(Text(mail.Sender,30)).U32(gold?mail.Gold:0);
            var core=attachment is null?new byte[119]:LocalCommercePackets.Item119(attachment.Item);
            w.U32(attachment?.Item.TemplateId??0).U8(attachment is null?(byte)0:(byte)1).U32(BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(6)))
                .U16(BinaryPrimitives.ReadUInt16LittleEndian(core.AsSpan(11))).U8(core[13]).U32(BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(14)))
                .U8(core[18]).U8(core[19]).U16(BinaryPrimitives.ReadUInt16LittleEndian(core.AsSpan(20))).Raw(core).Raw(new byte[34]).U32(0).I64(mail.Id).U8(0);
        }
        w.U16(0).U16((ushort)mails.Length);foreach(var mail in mails)
            w.I64(mail.Id).U32(0).Block(Text(mail.Sender,30)).Block(Text(mail.Body,512)).U32(mail.Created).U16(mail.Saved?(ushort)3:mail.Read?(ushort)2:(ushort)1).U8(0);
        return w.Bytes();
    }
    private static byte[] Text(string text,int maximum)
    {try{var bytes=TextEncoding.GetBytes(text);return bytes.Length<=maximum?bytes:throw new ProtocolException("Mail text exceeds native capacity");}catch(EncoderFallbackException){throw new ProtocolException("Mail text encoding invalid");}}
}
