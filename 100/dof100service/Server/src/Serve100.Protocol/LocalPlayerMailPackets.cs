using System.Collections.Immutable;
using System.Text;

namespace Serve100.Protocol;

/// <summary>The transport adapter explicitly selects unpadded native fields or reference cipher plaintext.</summary>
public enum LocalMailBodyForm { NativeFields, FinalizedPlaintext }
public sealed record LocalPlayerMailAttachmentRequest(byte Space,ushort Slot,uint TemplateId,uint Count);
public sealed record LocalPlayerMailSendRequest(string Recipient,uint Gold,ImmutableArray<LocalPlayerMailAttachmentRequest> Attachments,
    string Body,uint SpecialRecipient,byte Mode);
public sealed record LocalPlayerMailRecipientRequest(string Name,byte Mode);

/// <summary>Matched100 senders RVA04031070 and04029580. These bodies do not own frames, encryption or asset rules.</summary>
public static class LocalPlayerMailPackets
{
    private static readonly Encoding TextEncoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}

    public static LocalPlayerMailRecipientRequest ReadRecipient(ReadOnlySpan<byte> body,LocalMailBodyForm form)
    {
        var r=new PacketReader(body);string name=ReadText(ref r,19);byte mode=r.U8();Finish(ref r,body.Length,16,form);
        return new(name,mode);
    }
    public static LocalPlayerMailSendRequest ReadSend(ushort opcode,ReadOnlySpan<byte> body,LocalMailBodyForm form)
    {
        if(opcode is not (94 or 315))throw new ProtocolException("Unsupported player mail send opcode");
        var r=new PacketReader(body);string name=ReadText(ref r,19);uint gold=SignedValue(ref r);
        int count=opcode==315?r.U8():1;if(count is <1 or >10)throw new ProtocolException("Mail attachment count outside supported native range");
        var attachments=ImmutableArray.CreateBuilder<LocalPlayerMailAttachmentRequest>();var slots=new HashSet<(byte,ushort)>();
        for(int i=0;i<count;i++)
        {
            byte space=r.U8();ushort slot=r.U16();uint item=SignedValue(ref r),amount=SignedValue(ref r);
            if(opcode==94 && space==0 && slot==0 && item==0 && amount==0)continue;
            if(item==0 || amount==0 || !slots.Add((space,slot)))throw new ProtocolException("Mail attachment is empty or duplicated");
            attachments.Add(new(space,slot,item,amount));
        }
        string text=ReadText(ref r,510);if(text.Length>255)throw new ProtocolException("Mail body exceeds native character capacity");
        uint special=r.U32();byte mode=r.U8();Finish(ref r,body.Length,opcode==94?4:8,form);
        return new(name,gold,attachments.ToImmutable(),text,special,mode);
    }
    public static byte[] Accepted()=>[1];
    // S136 的回调是礼物窗口 1371。与 S324 不同，名字后直接读 U16 等级，再读六个 U8。
    public static byte[] GiftRecipientAccepted(string name,ushort level,byte job,byte growType)
    {
        byte[] bytes=Encode(name,19);
        if(bytes.Length==0)throw new ProtocolException("Gift recipient name is empty");
        return new PacketWriter().U8(1).Block(bytes).U16(level).U8(job).U8(growType).Raw([1,0,0,0]).Bytes();
    }
    public static byte[] RecipientAccepted(string name,byte group,ushort level,byte job,byte growType)
    {
        byte[] bytes=Encode(name,19);if(bytes.Length==0)throw new ProtocolException("Recipient name is empty");
        return new PacketWriter().U8(1).Block(bytes).U8(group).U16(level).U8(job).U8(growType).Raw([0,0,0]).Bytes();
    }
    private static uint SignedValue(ref PacketReader r)
    {uint value=r.U32();if(value>int.MaxValue)throw new ProtocolException("Mail numeric field exceeds signed domain");return value;}
    private static string ReadText(ref PacketReader r,int maximum)
    {
        string text;try{text=TextEncoding.GetString(r.Block(maximum));}
        catch(DecoderFallbackException){throw new ProtocolException("Mail text is not valid GBK");}
        if(text.Contains('\0'))throw new ProtocolException("Mail text contains NUL");return text;
    }
    private static byte[] Encode(string text,int maximum)
    {
        if(text.Contains('\0'))throw new ProtocolException("Mail text contains NUL");byte[] bytes;
        try{bytes=TextEncoding.GetBytes(text);}catch(EncoderFallbackException){throw new ProtocolException("Mail text is not GBK encodable");}
        if(bytes.Length>maximum)throw new ProtocolException("Mail text exceeds native byte capacity");return bytes;
    }
    private static void Finish(ref PacketReader r,int length,int alignment,LocalMailBodyForm form)
    {
        if(form==LocalMailBodyForm.NativeFields){r.End();return;}
        if(form!=LocalMailBodyForm.FinalizedPlaintext)throw new ProtocolException("Unknown mail body form");
        int used=length-r.Remaining;
        if(length!=(used+alignment-1)/alignment*alignment || r.Raw(r.Remaining).IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Mail reference plaintext padding is invalid");
        r.End();
    }
}
