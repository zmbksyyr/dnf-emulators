using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalComboWireGroup(ushort Root,ushort[] Children);
public sealed record LocalComboPage(byte Index,LocalComboWireGroup[] Groups);

public static class LocalComboPackets
{
    // 100 CN 0x143F97050 writes the active page, then the six columns and a mode byte.
    public static (LocalComboPage Page,byte Mode) ReadUpload(ReadOnlySpan<byte> body)
    {
        if(body.Length<3||body[0]>1||body[1]!=6||body[^1] is not (0 or 2))
            throw new ProtocolException("Invalid combination page or mode");
        var groups=new LocalComboWireGroup[6];
        int at=2;
        for(int i=0;i<groups.Length;i++)
        {
            if(at+3>=body.Length)throw new ProtocolException("Truncated combination column");
            ushort root=BinaryPrimitives.ReadUInt16LittleEndian(body[at..]);
            int count=body[at+2];at+=3;
            if(count>6||at+count*2>=body.Length)throw new ProtocolException("Invalid combination length");
            var children=new ushort[count];
            for(int j=0;j<count;j++,at+=2)children[j]=BinaryPrimitives.ReadUInt16LittleEndian(body[at..]);
            groups[i]=new(root,children);
        }
        if(at+1!=body.Length)throw new ProtocolException("Unexpected combination tail");
        return (new(body[0],groups),body[at]);
    }

    public static (byte Page,byte Mode) ReadAuto(ReadOnlySpan<byte> body)
    {
        if(body.Length!=2||body[0]>1||body[1] is not (0 or 2))throw new ProtocolException("Invalid automatic combination request");
        return (body[0],body[1]);
    }

    // N433 has a separate rebuild flag and a page count. Column IDs are never page indices.
    public static byte[] Restore(bool rebuild,IReadOnlyList<LocalComboPage> pages)
    {
        if(pages.Count is <1 or >2||pages.Select(p=>p.Index).Distinct().Count()!=pages.Count)
            throw new ProtocolException("Invalid combination pages");
        var writer=new PacketWriter(190).U8(rebuild?(byte)1:(byte)0).U8((byte)pages.Count);
        foreach(var page in pages)
        {
            if(page.Index>1||page.Groups.Length!=6)throw new ProtocolException("Invalid combination columns");
            writer.U8(page.Index).U8((byte)page.Groups.Length);
            foreach(var group in page.Groups)
            {
                if(group.Children.Length>6)throw new ProtocolException("Combination exceeds six steps");
                writer.U16(group.Root).U8((byte)group.Children.Length);
                foreach(ushort id in group.Children)writer.U16(id);
            }
        }
        return writer.Bytes();
    }
}
