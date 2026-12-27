namespace Serve100.Protocol;

// N86 由客户端按类别、本地角色和装备模板取中文，包内没有服务器拼好的文字。
public static partial class LocalEquipmentNoticePackets
{
    public const ushort Opcode=86;
    public const byte Reinforce=0,Amplify=1,Remodel=6;

    // 0x14342F886。失败时客户端自己把尝试前的等级加一。
    public static byte[] Upgrade(ushort actor,LocalBagItemView equipment,byte method,byte level,bool success)
    {
        if(method is not (Reinforce or Amplify or Remodel) || level>31)
            throw new ProtocolException("Invalid upgrade announcement");
        var w=Header(1,actor,equipment,success).U8(level);
        Options(w,equipment.Raw119);
        // 0x14342F98D 写装备参数 +0xE0，0x14390C1CE 从物品行 +0x7C 复制的正是融合 ID。
        return w.U8(method).U32(equipment.Amalgamation).Bytes();
    }

    // 0x14342FB33。客户端按是否有强化值选择两套锻造模板。
    public static byte[] Forge(ushort actor,LocalBagItemView equipment,byte forge,bool success)
    {
        if(forge>8)throw new ProtocolException("Invalid forging announcement");
        var w=Header(14,actor,equipment,success).U8(equipment.Reinforcement).U8(forge);
        Options(w,equipment.Raw119);
        return w.U32(equipment.Amalgamation).Bytes();
    }

    private static PacketWriter Header(byte kind,ushort actor,LocalBagItemView item,bool success)
    {
        if(actor is 0 or ushort.MaxValue || !item.Equipment || item.TemplateId==0 || item.Raw119.Length!=119)
            throw new ProtocolException("Equipment announcement requires a player and an equipment snapshot");
        return new PacketWriter().U8(kind).U8(success?(byte)1:(byte)0).U16(actor).U32(item.TemplateId);
    }

    // 0x1432F1700 逐条读取三个字节，库存核心的三列必须交错写出。
    private static void Options(PacketWriter w,ReadOnlySpan<byte> core)
    {
        byte count=core[0x47];
        if(count>3)throw new ProtocolException("Invalid announcement option count");
        w.U8(count);
        if(count==0)return;
        for(int i=0;i<count;i++)w.U8(core[0x48+i]).U8(core[0x4b+i]).U8(core[0x4e+i]);
        byte changed=core[0x52];
        w.U8(core[0x51]).U8(changed);
        if(changed==byte.MaxValue)return;
        if(changed>=count)throw new ProtocolException("Invalid announcement option index");
        w.Raw(core.Slice(0x53,4));
    }
}
