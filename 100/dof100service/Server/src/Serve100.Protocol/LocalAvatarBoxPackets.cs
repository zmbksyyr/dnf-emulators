namespace Serve100.Protocol;

public sealed record LocalAvatarBoxSelection(uint TemplateId,byte Ability);
public sealed record LocalAvatarBoxRequest(ushort Slot,byte Category,byte Color,LocalAvatarBoxSelection[] Choices);

/// <summary>AF044 native sender038B912A and consumer033C8060. This route admits the nine-piece avatar shape only.</summary>
public static class LocalAvatarBoxPackets
{
    public static LocalAvatarBoxRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=91)throw new ProtocolException("Avatar box requires its complete nine-piece request");
        var r=new PacketReader(body);ushort slot=r.U16();uint quantity=r.U32();byte category=r.U8(),color=r.U8();
        if(slot is <65 or >344 || quantity!=1 || category>=16 || color>1)
            throw new ProtocolException("Avatar box slot, quantity or category is invalid");
        var ids=new uint[9];for(int i=0;i<ids.Length;i++)ids[i]=r.U32();
        if(ids.Any(id=>id is 0 or uint.MaxValue) || ids.Distinct().Count()!=9 || r.U8()!=9)
            throw new ProtocolException("Avatar box identities or option count is invalid");
        var choices=new LocalAvatarBoxSelection[9];
        for(int i=0;i<choices.Length;i++)
        {
            uint id=r.U32();byte ability=r.U8();
            if(id!=ids[i] || ability==255)throw new ProtocolException("Avatar box option identity differs from selection");
            choices[i]=new(id,ability);
        }
        if(r.U8()!=0)throw new ProtocolException("Avatar box extra selection suffix is unsupported");
        r.End();return new(slot,category,color,choices);
    }
    public static byte[] Opened(ushort slot,uint source,IReadOnlyList<uint> rewards)
    {
        if(rewards.Count!=9)throw new ProtocolException("Avatar box reply requires nine committed rewards");
        // warning, source template, source slot, open count, result-window mode, reward count.
        var w=new PacketWriter().U8(1).U8(0).U32(source).U16(slot).U32(1).U32(0).U16(9);
        foreach(uint id in rewards)w.U32(id).U32(1).U8(0).U8(0);
        return w.Bytes();
    }
}
