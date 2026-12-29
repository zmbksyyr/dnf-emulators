using System.Text;

namespace Serve100.Protocol;

public sealed record LocalAvatarPresetRequest(byte Page,byte Other=0,string? Name=null);
public sealed record LocalAvatarPresetView(byte Page,string Name,IReadOnlyList<LocalEquipmentView> Rows);

public static class LocalAvatarPresetPackets
{
    public const ushort Rename=1585,Apply=1586,Swap=1587;
    public const uint Expand=220;
    private static readonly Encoding Codec=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }
    public static LocalAvatarPresetRequest Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        if(opcode==Apply&&body.Length==1)return new(body[0]);
        if(opcode==Swap&&body.Length==2)return new(body[0],body[1]);
        if(opcode!=Rename||body.Length is <5 or >37)throw new ProtocolException("Invalid avatar preset request length");
        var reader=new PacketReader(body);
        var page=reader.U8();
        var bytes=reader.Block(32);
        reader.End();
        try
        {
            var name=Codec.GetString(bytes);
            if(!Codec.GetBytes(name).AsSpan().SequenceEqual(bytes))throw new ProtocolException("Noncanonical preset name");
            return new(page,Name:name);
        }
        catch(DecoderFallbackException){throw new ProtocolException("Invalid preset name encoding");}
        catch(EncoderFallbackException){throw new ProtocolException("Invalid preset name encoding");}
    }

    // N1585 (01296A10) includes active ID and count. N1587 (01297020) begins at the page ID.
    public static byte[] List(byte active,IReadOnlyList<LocalAvatarPresetView> pages)
    {
        var writer=new PacketWriter().U8(active).U8(checked((byte)pages.Count));
        foreach(var page in pages)Write(writer,page);
        return writer.Bytes();
    }
    public static byte[] Update(LocalAvatarPresetView page)
    {
        var writer=new PacketWriter();
        Write(writer,page);
        return writer.Bytes();
    }
    private static void Write(PacketWriter writer,LocalAvatarPresetView page)
    {
        writer.U8(page.Page).Block(Codec.GetBytes(page.Name)).U8(checked((byte)page.Rows.Count));
        foreach(var row in page.Rows)
        {
            if(row.Slot>11||row.AvatarColors.Length>4||row.AvatarSockets.Length>30)
                throw new ProtocolException("Invalid avatar preset preview row");
            // Unlike N13, colors and sockets are fixed 4 and 30 byte blocks without a length prefix.
            writer.U8(row.Slot).U32(row.TemplateId).U32(row.LinkedTemplateId)
                .Raw(row.AvatarColors).Raw(new byte[4-row.AvatarColors.Length]).U32(row.LinkedTemplateId)
                .Raw(row.AvatarSockets).Raw(new byte[30-row.AvatarSockets.Length]);
        }
    }
}
