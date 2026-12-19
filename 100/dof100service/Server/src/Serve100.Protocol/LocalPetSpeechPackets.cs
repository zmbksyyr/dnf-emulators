using System.Text;

namespace Serve100.Protocol;

public static class LocalPetSpeechPackets
{
    public const ushort Request=122,Notice=119;
    private static readonly Encoding TextEncoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }

    // 37.9.13 sender 049353EF..0493545E. Current clients send type 2; older
    // captures and the native notice use type 3. Both have no target.
    // The local actor is a DWORD on input and a WORD in the notice.
    public static (ushort Actor,byte[] Line) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length is <12 or >266)throw new ProtocolException("Invalid pet speech length");
        var r=new PacketReader(body);
        if(r.U8() is not (2 or 3) || r.U16()!=0)throw new ProtocolException("Unknown pet speech channel or target");
        uint actor=r.U32();
        if(actor is 0 or >ushort.MaxValue)throw new ProtocolException("Invalid pet speech actor");
        var line=r.Block(255);r.End();
        Validate(line);
        return ((ushort)actor,line.ToArray());
    }

    // N119 consumer 034421A0 reads an extra byte before the bounded string.
    public static byte[] Spoken(ushort actor,ReadOnlySpan<byte> line)
    {
        if(actor==0)throw new ProtocolException("Invalid pet speech actor");
        Validate(line);
        return new PacketWriter().U8(3).U16(actor).U8(0).Block(line).Bytes();
    }
    private static void Validate(ReadOnlySpan<byte> line)
    {
        if(line.Length is <1 or >255)throw new ProtocolException("Invalid pet speech text length");
        try
        {
            if(TextEncoding.GetString(line).Any(char.IsControl))throw new ProtocolException("Invalid pet speech text");
        }
        catch(DecoderFallbackException){throw new ProtocolException("Invalid pet speech encoding");}
    }
}
