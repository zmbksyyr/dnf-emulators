using System.Text;

namespace Serve100.Protocol;

public static class LocalServerNoticePackets
{
    public const ushort Opcode=488;
    // AF044: 03415370 mode0 -> 04FB41D0(U32 byte length, bytes,
    // native codepage conversion) -> UI503. No ACK or conditional tail.
    // Use a smaller server budget than the consumer's exclusive 1024-byte cap.
    private static readonly Encoding TextEncoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    // N488 模式 2：只写本人消息栏的系统行（030762E0 -> 03B325E0）；模式 0 是公告弹窗，个人提示不用。
    public static byte[] SystemLine(string text)=>Message(text);
    private static byte[] Message(string text)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Any(char.IsControl))throw new ProtocolException("Invalid server notice text");
        byte[] bytes;
        try{bytes=TextEncoding.GetBytes(text);}catch(EncoderFallbackException){throw new ProtocolException("Server notice is not GBK encodable");}
        if(bytes.Length>512)throw new ProtocolException("Server notice text exceeds its delivery budget");
        return new PacketWriter().U8(2).Block(bytes).Bytes();
    }
}
