using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public sealed record LocalAvatarWireDetail(byte[] Sockets,byte[] Colors,uint Option);
public sealed record LocalCreatureView(uint TemplateId,uint NativeSerial,string Name,byte Level,uint Exp,byte Satiety,
    byte ModeFlag,byte Evolution,byte EvolutionProgress,byte TailFlag,bool TownDisplay=false,byte[]? Core119=null,int RemainingSeconds=-1);
public sealed record LocalSpecialItemView(ushort Slot,uint TemplateId,uint QualitySeed,ushort Durability,byte[] Core153,
    LocalAvatarWireDetail? Avatar=null,LocalCreatureView? Pet=null,byte Reinforcement=0,byte Forge=0,byte AmplificationType=0,
    ushort AmplificationValue=0,byte Binding=0)
{
    // Avatar Core+6 is lifetime, not equipment quality. Zero means permanent.
    public int AvatarLifetimeSeconds {get;init;}
}

/// <summary>Avatar suffixes and creature details have separate native readers; the common row alone is insufficient.</summary>
public static class LocalSpecialAssetsPackets
{
    private static readonly Encoding TextEncoding=Encoding54936();
    private static Encoding Encoding54936(){Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    // 原生 codec 下物品核心行是 153 字节（ItemCore），这里统一补宽，0/14 的时装/宠物/神器行也要补。
    public static byte[] Core(LocalSpecialItemView item)=>ItemCore.Widen(Core119(item));
    private static byte[] Core119(LocalSpecialItemView item)
    {
        if(item.TemplateId is 0 or uint.MaxValue || item.Core153.Length!=153 || item.Pet is null && item.QualitySeed is 0 or >=999999999)
            throw new ProtocolException("Special row lacks its complete supported core");
        var raw=item.Core153.AsSpan(0,119).ToArray();BinaryPrimitives.WriteUInt16LittleEndian(raw,item.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),item.TemplateId);
        if(item.Avatar is not null)
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(6),item.AvatarLifetimeSeconds);
        else BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),item.Pet?.NativeSerial??item.QualitySeed);
        if(item.Pet is not null)
        {if(item.Pet.NativeSerial==0 || item.Pet.TemplateId!=item.TemplateId)throw new ProtocolException("Pet core and serial detail disagree");
            if(item.Pet.RemainingSeconds< -1)throw new ProtocolException("Invalid creature remaining lifetime");
            // 3060 145343 #1514/#1521/#1625: permanent creatures have zero here in 153-byte
            // native rows. The legacy 119-byte reader expects -1. Never rewrite the stored core.
            int seconds=item.Pet.RemainingSeconds;
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(0x16),seconds==-1&&ItemCore.Width==ItemCore.Native?0:seconds);
            return raw;}
        raw[10]=item.Reinforcement;BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),item.Durability);raw[13]=item.Binding;
        raw[19]=item.AmplificationType;BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20),item.AmplificationValue);raw[0x57]=item.Forge;return raw;
    }
    public static void AvatarSuffix(PacketWriter writer,LocalAvatarWireDetail avatar)
    {
        if(avatar.Sockets.Length>30 || avatar.Colors.Length>4)throw new ProtocolException("Avatar buffer exceeds native capacity");
        writer.Block(avatar.Sockets).Block(avatar.Colors).U32(avatar.Option);
    }
    public static byte[] AvatarBag(IReadOnlyList<LocalSpecialItemView> items,ushort expansion=0)
    {
        if(expansion>360 || expansion%8!=0 || items.Count>120+expansion
            || items.Any(r=>r.Slot>=120+expansion || r.Avatar is null || r.Pet is not null) || items.Select(r=>r.Slot).Distinct().Count()!=items.Count)
            throw new ProtocolException("Avatar bag rows are invalid");
        // 两个长度前缀、最多 30 字节徽章孔和 4 字节染色、一个 U32 外观选项。
        var w=new PacketWriter(5+items.Count*(ItemCore.Width+12+30+4)).U8(1).U16(expansion).U16((ushort)items.Count);
        foreach(var row in items.OrderBy(r=>r.Slot)){w.Raw(Core(row));AvatarSuffix(w,row.Avatar!);}return w.Bytes();
    }
    public static byte[] PetBag(IReadOnlyList<LocalSpecialItemView> items,IReadOnlyList<LocalBagItemView>? supplies=null)
    {
        supplies??=[];
        if(items.Count>216 || items.Any(r=>r.Slot>215 || r.Avatar is not null || (r.Slot<=159)!=(r.Pet is not null))
            || items.Select(r=>r.Slot).Distinct().Count()!=items.Count)throw new ProtocolException("Pet/artifact bag rows are invalid");
        // 03A805E0 allocates272; 03B224F4 starts supplies at216; 0396D7B0 gives56.
        if(supplies.Count>56||supplies.Any(r=>r.Slot is <216 or >271||r.Equipment)
            ||supplies.Select(r=>r.Slot).Distinct().Count()!=supplies.Count)throw new ProtocolException("Pet supplies rows are invalid");
        var w=new PacketWriter(33000).U8(7).U16((ushort)(items.Count+supplies.Count));
        foreach(var row in items.OrderBy(r=>r.Slot))w.Raw(Core(row));
        foreach(var row in supplies.OrderBy(r=>r.Slot))w.Raw(LocalAssetsPackets.ItemRow(row));return w.Bytes();
    }
    public static byte[] AvatarWorn(IReadOnlyList<LocalSpecialItemView> items,bool preserveActorAura=false)
    {
        if(items.Any(r=>r.Slot>11 || r.Avatar is null || r.Pet is not null) || items.Select(r=>r.Slot).Distinct().Count()!=items.Count)
            throw new ProtocolException("Avatar worn details are invalid");
        // 3060 20261219-011113 #95、100、102：Mode0/1 建立光环，后续 N14 不覆盖光环和幻化槽。
        // 整体刷新时连空槽也要省略。单独镶嵌徽章没有 Mode1，仍需发送实际穿戴数据。
        bool native=ItemCore.Width==ItemCore.Native;
        ushort count=native&&preserveActorAura?(ushort)9:native?(ushort)11:(ushort)12;
        var w=new PacketWriter(12*(ItemCore.Width+80)+3).U8(3).U16(count);
        for(ushort slot=0;slot<(native&&preserveActorAura?9:12);slot++)
        {
            if(native && slot==10)continue;
            var row=items.SingleOrDefault(r=>r.Slot==slot);
            if(row is null)w.Raw(Empty(slot));else{w.Raw(Core(row));AvatarSuffix(w,row.Avatar!);}
        }
        return w.Bytes();
    }
    public static byte[] ArtifactWorn(IReadOnlyList<LocalSpecialItemView> items)
    {
        if(items.Any(r=>r.Slot is <27 or >29 || r.Avatar is not null || r.Pet is not null) || items.Select(r=>r.Slot).Distinct().Count()!=items.Count)
            throw new ProtocolException("Artifact worn rows are invalid");
        var w=new PacketWriter(3*ItemCore.Width+3).U8(3).U16(3);for(ushort slot=27;slot<=29;slot++){var row=items.SingleOrDefault(r=>r.Slot==slot);w.Raw(row is null?Empty(slot):Core(row));}return w.Bytes();
    }
    // NOTI14 034185BF requires the existing object created by Mode1/3 before refreshing slot26.
    // NOTI105 updates serial details but cannot populate the worn inventory endpoint.
    public static byte[] PetWorn(LocalSpecialItemView? pet,LocalSpecialItemView? skin=null,bool includeSkin=false)
    {
        if(pet is not null && (pet.Slot!=26 || pet.Pet is null || pet.Avatar is not null))
            throw new ProtocolException("Worn creature must own slot26 and its serial detail");
        if(skin is not null && (skin.Slot!=33 || skin.Pet is null || skin.Avatar is not null))
            throw new ProtocolException("Pet skin must own slot33 and its serial detail");
        includeSkin|=skin is not null;
        var writer=new PacketWriter(2*ItemCore.Width+3).U8(3).U16(includeSkin?(ushort)2:(ushort)1).Raw(pet is null?Empty(26):Core(pet));
        if(includeSkin)writer.Raw(skin is null?Empty(33):Core(skin));return writer.Bytes();
    }
    // Pinned100 33F6E90 consumes the independent serial and all pet fields. The serial is not a Guid hash or quality seed.
    public static byte[] Creatures(IReadOnlyList<LocalCreatureView> pets)
    {
        if(pets.Count>162 || pets.Any(p=>p.NativeSerial==0 || p.Level is <1 or >100 || p.Satiety>100 || p.ModeFlag>1 || p.TailFlag>1)
            || pets.Select(p=>p.NativeSerial).Distinct().Count()!=pets.Count)throw new ProtocolException("Creature serial/detail fields are invalid");
        var w=new PacketWriter(10000).U8((byte)pets.Count);foreach(var p in pets.OrderBy(p=>p.NativeSerial))
        {
            byte[] name=TextEncoding.GetBytes(p.Name);if(name.Length>29)throw new ProtocolException("Pet name exceeds native capacity");
            w.U32(p.NativeSerial).U8(p.Satiety).U8(p.ModeFlag).U32(p.Exp);if(p.ModeFlag==1)w.U8(p.Evolution).U8(p.EvolutionProgress);
            w.U8(p.Level).Block(name).U8(p.TailFlag);
        }
        return w.Bytes();
    }
    // NOTI103, 033D5400: native serial U32, absolute satiety U32.
    public static byte[] Satiety(uint serial,byte value)
    {
        if(serial==0||value>100)throw new ProtocolException("Invalid creature state notification");
        return new PacketWriter(8).U32(serial).U32(value).Bytes();
    }
    private static byte[] Empty(ushort slot)=>ItemCore.Empty(slot);
}
