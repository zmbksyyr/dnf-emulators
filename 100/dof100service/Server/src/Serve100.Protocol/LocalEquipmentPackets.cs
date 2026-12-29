using System.Buffers.Binary;

namespace Serve100.Protocol;

// Actor33EDC30 has a conditional grammar. Raw119 supplies frozen fields, never a truncated actor row.
public sealed record LocalEquipmentView(byte Slot,uint TemplateId,uint QualitySeed,ushort Durability,byte[] Raw119)
{
    public byte Reinforcement { get; init; }
    public byte Forge { get; init; }
    public byte AmplificationType { get; init; }
    public ushort AmplificationValue { get; init; }
    public uint LinkedTemplateId { get; init; }
    public uint Amalgamation {get;init;}
    public uint ChangeAbility {get;init;}
    public byte[] LinkedRaw { get; init; } = [];
    public byte[] AvatarSockets { get; init; } = [];
    public byte[] AvatarColors { get; init; } = [];
    public int AvatarLifetimeSeconds { get; init; }
}

public static class LocalEquipmentPackets
{
    public static void Validate(LocalEquipmentView row)=>Validate(row,false);
    private static void Validate(LocalEquipmentView row,bool creature)
    {
        if(row.TemplateId is 0 or uint.MaxValue || (row.QualitySeed==0 || !creature && row.QualitySeed>=999999999)
            || (creature?row.Slot is not (26 or 33):row.Slot is >32 or 26 or 30 or 31) || row.Raw119 is not {Length:119}
            || row.LinkedTemplateId==uint.MaxValue || row.LinkedRaw is null || row.LinkedRaw.Length>30
            || row.AvatarSockets is null || row.AvatarSockets.Length>30 || row.AvatarColors is null || row.AvatarColors.Length>4
            || row.Slot>11 && (row.AvatarSockets.Length!=0 || row.AvatarColors.Length!=0)
            || (row.LinkedTemplateId==0 || row.Slot!=9) && row.LinkedRaw.Length!=0
            || row.Raw119[0x27]>2 || row.Raw119[0x3c]>2 || row.Raw119[0x47]>3)
            throw new ProtocolException("Invalid native equipment identity, slot or bounded conditional fields");
    }
    public static byte[] Summary(LocalEquipmentView row)
    {
        Validate(row);
        var w=new PacketWriter(64).U8(row.Slot).U32(row.TemplateId).Block(row.AvatarColors)
            .U8(row.Slot==12?unchecked((byte)(row.Reinforcement<<1)):(byte)0)
            .U32(row.LinkedTemplateId);
        if(row.LinkedTemplateId>0 && row.Slot==9)w.Block(row.LinkedRaw);return w.U32(0).U8(0).Bytes();
    }
    // 37.9.13 的 Mode0 基础行占 25 字节。每件都带染色块，只有借用外观的光环再带一个块。
    internal static void WriteNativeSummary(PacketWriter writer,LocalEquipmentView row)
    {
        writer.U8(row.Slot).U32(row.TemplateId).Block(row.AvatarColors)
            .U8(row.Slot==12?unchecked((byte)(row.Reinforcement<<1)):(byte)0).U16(0)
            .U32(row.LinkedTemplateId).U32(0);
        if(row.Slot==9 && row.LinkedTemplateId!=0)writer.Block(row.LinkedRaw);
        writer.U32(0).U8(0);
    }
    // 37.9.13 Mode1 的固定部分。以下偏移均不计可变块。
    public const int NativeActorRowWidth=103;
    private static byte[] NativeActorCore(LocalEquipmentView row,bool creature)
    {
        Validate(row,creature);
        var r=NativeActorFields(row,creature);
        // N2 Mode1/3 会重建穿戴物品。普通装备和宠物共用卡号 U32、升级数 U8，装扮不写。
        if(row.Slot>11)row.Raw119.AsSpan(14,5).CopyTo(r.AsSpan(22,5));
        return r;
    }
    private static byte[] NativeActorFields(LocalEquipmentView row,bool creature)
    {
        // 3060 145343 第1523行：26槽从1199开始，107字节。永久宠物的附加四字节为零。
        int extra=creature?4:0;
        var r=new byte[NativeActorRowWidth+extra];
        r[0]=row.Slot;BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(1),row.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(5),row.Slot<=11?unchecked((uint)row.AvatarLifetimeSeconds):row.QualitySeed);
        r[9]=row.Reinforcement;BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(10),row.Durability);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(14),row.LinkedTemplateId);
        r[58+extra]=5;r[67+extra]=1;r[72+extra]=1;r[77+extra]=1;r[86+extra]=4;r[94+extra]=5;
        return r;
    }
    internal static byte[] NativeActorCreature(LocalCreatureView pet,byte slot)
    {
        var core=pet.Core119??new byte[119];
        var row=NativeActorCore(new(slot,pet.TemplateId,pet.NativeSerial,0,core),true);
        // N14 之后的原生 N2 重新创建穿戴宠物。增幅后比装备多四字节剩余秒，
        // 永久仍为 0；随后的绝对到期时间也需相应顺移，不能用全零行覆盖。
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(30),LocalSpecialAssetsPackets.CreatureLifetime(pet,native:true));
        core.AsSpan(56,4).CopyTo(row.AsSpan(35,4));
        return row;
    }
    // 3060 121438 N2 Mode1: slot 30 has a 103-byte fixed row. Keep it out of
    // ordinary equipment validation and project the account-backed expiry at +31.
    internal static byte[] NativeActorNameTag(LocalNameTagView tag)
    {
        var row=NativeActorFields(new(30,tag.TemplateId,1,0,[]),false);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(31),tag.ExpiresAt);
        return row;
    }
    // 护石行没有强化、耐久和开孔，只带气息孔位，位置与库存 +114 相同。
    internal static byte[] NativeActorTalisman(LocalTalismanView stone)
    {
        var row=NativeActorFields(new(checked((byte)stone.Slot),stone.Template,1,0,[]),false);
        stone.Sockets.AsSpan(LocalTalismanPackets.SocketBytes-6,5).CopyTo(row.AsSpan(62));
        return row;
    }
    public static byte[] NameTagStatus(LocalNameTagView tag)
        =>new PacketWriter(8).U32(tag.TemplateId).U32(tag.ExpiresAt).Bytes();
    public static byte[] NativeActorRow(LocalEquipmentView row)
    {
        var r=NativeActorCore(row,false);
        var raw=row.Raw119;
        // 绝对期限位于固定部分 +31；装扮的徽章孔和染色块在它之前插入。
        raw.AsSpan(56,4).CopyTo(r.AsSpan(31,4));
        if(row.Slot>11)
        {
            r[27]=row.AmplificationType;BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(28),row.AmplificationValue);r[39]=row.Forge;
            // 库存 +114 的五字节是 Mode1 的第一个五字节块（+62）；最后一块（+98）对应库存 +148。
            // 成品服 20261221-222433 神话 100390336：库存 01 01 01 01 00，Mode1 +62 同值，+98 全零。
            raw.AsSpan(114,5).CopyTo(r.AsSpan(62,5));
            if(row.Amalgamation!=0)r[81]|=4;
            BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(82),row.Amalgamation);
            BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(90),row.ChangeAbility);
            // 0340A4AE 读完期限后，0340A4BF 读普通装备的孔位块。与库存核心一样，
            // 每个已开孔都有一个 U32（空孔为 FFFFFFFF），锻造及后续字段整体顺延。
            // N2 Mode1/3 会重建佩戴勋章。0x14340A5C0 读第二个变长块，
            // 0x14340A7CC 将四孔复制到物品核心 +0x65，随后还有标记和神话等字段。
            bool medal=row.Slot==32;
            if(!medal&&raw[60]==0&&raw[0x47]==0&&raw[39]==0&&raw.AsSpan(97,4).IndexOfAnyExcept((byte)0)<0)return r;
            var equipped=new PacketWriter(NativeActorRowWidth+2*4+3*3+6+8+16+4).Raw(r.AsSpan(0,30));
            WriteChronicle(equipped,raw);
            equipped.Raw(r.AsSpan(31,4));
            WriteSocketsAndOptions(equipped,raw);
            // +49 和 +53 是两个带长度的块：库存 +97 的随机称号词条、+101 的勋章孔。
            equipped.Raw(r.AsSpan(39,10));
            Late(equipped,raw.AsSpan(97,4));
            if(medal)equipped.Block(raw.AsSpan(101,8));
            else equipped.Raw(r.AsSpan(53,4));
            return equipped.Raw(r.AsSpan(57)).Bytes();
        }
        // 原生读取器在耐久后多读两个字节，借用模板后多读一个 U32。
        // 光环附加块在第 22 字节后，徽章孔和染色在第 30 字节后，即使为空也要写长度。
        bool linkedAura=row.Slot==9 && row.LinkedTemplateId!=0;
        var w=new PacketWriter(NativeActorRowWidth+8+row.AvatarSockets.Length+row.AvatarColors.Length
            +(linkedAura?4+row.LinkedRaw.Length:0));
        w.Raw(r.AsSpan(0,22));
        if(linkedAura)w.Block(row.LinkedRaw);
        return w.Raw(r.AsSpan(22,8)).Block(row.AvatarSockets).Block(row.AvatarColors).Raw(r.AsSpan(30)).Bytes();
    }
    // The two worn formats place the same variable fields between expiry and forge.
    private static void WriteSocketsAndOptions(PacketWriter writer,byte[] raw)
    {
        writer.Raw(raw.AsSpan(60,1+raw[60]*4)).Raw(raw.AsSpan(0x45,3));
        for(int i=0;i<raw[0x47];i++)writer.U8(raw[0x48+i]).U8(raw[0x4b+i]).U8(raw[0x4e+i]);
        if(raw[0x47]==0)return;
        writer.U8(raw[0x51]).U8(raw[0x52]);
        if(raw[0x52]!=255)writer.Raw(raw.AsSpan(0x53,4));
    }
    public static byte[] ActorRow(LocalEquipmentView row)
    {
        Validate(row);return ActorRowBody(row,null);
    }
    // 033EDEBF -> CreateData+28 -> object+1308: type26 adds signed remaining seconds.
    public static byte[] ActorCreature(LocalCreatureView pet,byte slot=26)
    {
        _=LocalSpecialAssetsPackets.Creatures([pet]);
        byte[] raw=pet.Core119??new byte[119];
        var row=new LocalEquipmentView(slot,pet.TemplateId,pet.NativeSerial,0,raw);
        if(pet.RemainingSeconds< -1)throw new ProtocolException("Invalid creature remaining lifetime");
        Validate(row,true);return ActorRowBody(row,unchecked((uint)pet.RemainingSeconds));
    }
    private static byte[] ActorRowBody(LocalEquipmentView row,uint? creatureRemainingSeconds)
    {
        byte[] raw=row.Raw119;
        uint U32(int at)=>BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at,4));
        ushort U16(int at)=>BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(at,2));
        var w=new PacketWriter(160).U8(row.Slot).U32(row.TemplateId).U32(row.Slot<=11?unchecked((uint)row.AvatarLifetimeSeconds):row.QualitySeed)
            .U8(row.Reinforcement).U16(row.Durability).U32(row.LinkedTemplateId);
        if(row.LinkedTemplateId>0 && row.Slot==9)w.Block(row.LinkedRaw);
        w.U32(U32(14)).U8(raw[18]).U8(row.AmplificationType).U16(row.AmplificationValue);
        if(creatureRemainingSeconds is {} seconds)w.U32(seconds);
        if(row.Slot<=11)w.Block(row.AvatarSockets).Block(row.AvatarColors);
        WriteChronicle(w,raw);
        w.U32(U32(0x38));
        WriteSocketsAndOptions(w,raw);
        w.U8(row.Forge).U8(raw[0x58]).U8(raw[0x59]).U16(U16(0x5a)).Raw(raw.AsSpan(0x5c,5));
        Late(w,raw.AsSpan(0x61,4));Late(w,raw.AsSpan(0x65,8));w.U8(raw[0x6d]);Late(w,raw.AsSpan(0x72,5));return w.Bytes();
    }
    private static void Late(PacketWriter writer,ReadOnlySpan<byte> data)
        =>writer.Block(data.IndexOfAnyExcept((byte)0)>=0?data:ReadOnlySpan<byte>.Empty);
    // 库存按列存放，人物行按每条选项连续发送。期限、徽章、魔封与锻造块随条数后移。
    private static void WriteChronicle(PacketWriter writer,byte[] raw)
    {
        writer.U8(raw[39]);
        for(int i=0;i<raw[39];i++)writer.Raw(raw.AsSpan(40+4*i,4)).U8(raw[48+i]).U8(raw[50+i]).U8(raw[52+i]).U8(raw[54+i]);
    }
}
