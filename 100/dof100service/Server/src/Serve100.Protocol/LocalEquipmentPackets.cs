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
    // 原生 Mode1 装备行：定长 103 字节。
    // [0]slot [1]id [5]seed（时装是剩余秒数）[9]强化 [10]耐久 U16 [12]linked U32，与 ActorRowBody 开头相同；
    // [58..94] 是每行都一样的固定标记 05/01/01/01/04/05。强化/增幅/附魔等字段在 16..57 中的位置未确定，
    // 这一段全部写 0。
    public const int NativeActorRowWidth=103;
    public static byte[] NativeActorRow(LocalEquipmentView row)
    {
        Validate(row);
        var r=new byte[NativeActorRowWidth];
        r[0]=row.Slot;BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(1),row.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(5),row.Slot<=11?unchecked((uint)row.AvatarLifetimeSeconds):row.QualitySeed);
        r[9]=row.Reinforcement;BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(10),row.Durability);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(12),row.LinkedTemplateId);
        r[58]=5;r[67]=1;r[72]=1;r[77]=1;r[86]=4;r[94]=5;
        if(row.Slot>11)return r;
        // 时装行（slot 0..11）与 ActorRowBody 一样在 24 处带徽章孔、染色两个变长块。
        // 少了这两个长度，后面整行错位，客户端栈缓冲溢出（DNF+630E7ED，0xC0000409）。
        var w=new PacketWriter(NativeActorRowWidth+8+row.AvatarSockets.Length+row.AvatarColors.Length)
            .Raw(r.AsSpan(0,24).ToArray()).Block(row.AvatarSockets).Block(row.AvatarColors).Raw(r.AsSpan(24).ToArray());
        return w.Bytes();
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
        w.U8(raw[0x27]);
        for(int i=0;i<raw[0x27];i++)w.U32(U32(0x28+i*4)).U8(raw[0x30+i]).U8(raw[0x32+i]).U8(raw[0x34+i]).U8(raw[0x36+i]);
        w.U32(U32(0x38)).U8(raw[0x3c]).Raw(raw.AsSpan(0x3d,raw[0x3c]*4)).U16(U16(0x45)).U8(raw[0x47]);
        for(int i=0;i<raw[0x47];i++)w.U8(raw[0x48+i]).U8(raw[0x4b+i]).U8(raw[0x4e+i]);
        if(raw[0x47]>0){w.U8(raw[0x51]).U8(raw[0x52]);if(raw[0x52]!=255)w.U8(raw[0x53]).Raw(raw.AsSpan(0x54,3));}
        w.U8(row.Forge).U8(raw[0x58]).U8(raw[0x59]).U16(U16(0x5a)).Raw(raw.AsSpan(0x5c,5));
        Late(0x61,4);Late(0x65,8);w.U8(raw[0x6d]);Late(0x72,5);return w.Bytes();
        void Late(int at,int width)
        {var data=raw.AsSpan(at,width);w.Block(data.IndexOfAnyExcept((byte)0)>=0?data:ReadOnlySpan<byte>.Empty);}
    }
}
