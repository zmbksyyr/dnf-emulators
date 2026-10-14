using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

/// <summary>Explicit local GM bridge v1. The matched client bridge writes an ASCII
/// command through native packet APIs; this is not a claim about every original GMDEBUG layout.</summary>
public static class LocalGmPackets
{
    public const ushort Opcode=176;
    public const int MaximumTextBytes=256;
    public static string Read(ReadOnlySpan<byte> body)
    {
        if(body.Length<5||body.Length>4+MaximumTextBytes||BinaryPrimitives.ReadUInt32LittleEndian(body)!=body.Length-4)
            throw new ProtocolException("Local GM text bridge length is invalid");
        foreach(byte value in body[4..])if(value is <32 or >126)throw new ProtocolException("Local GM text bridge requires printable ASCII");
        return Encoding.ASCII.GetString(body[4..]);
    }
    public static byte[] Text(string text)
    {
        if(text.Length is <1 or >MaximumTextBytes||text.Any(c=>c is <' ' or >'~'))throw new ProtocolException("Invalid local GM bridge text");
        byte[] bytes=new byte[4+text.Length];BinaryPrimitives.WriteUInt32LittleEndian(bytes,checked((uint)text.Length));
        Encoding.ASCII.GetBytes(text,bytes.AsSpan(4));return bytes;
    }
}
