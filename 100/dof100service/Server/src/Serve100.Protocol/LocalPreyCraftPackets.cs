namespace Serve100.Protocol;

public sealed record LocalPreyRequest(ushort Slot,uint Equipment,ushort Second=ushort.MaxValue,uint Target=0,
    byte Amplified=0,byte Level=0,byte Forge=0,byte Enchant=0,byte Emblems=0,byte Index=0,byte Effect=0,byte Remove=0);

public static class LocalPreyCraftPackets
{
    public const ushort Upgrade=1556,Imprint=1596,Fusion=1636,Dark=1597;
    public static bool Handles(ushort op)=>op is Upgrade or Imprint or Fusion or Dark;

    public static LocalPreyRequest Read(ushort op,ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);
        ushort slot=r.U16();
        uint id=r.U32();
        LocalPreyRequest result;
        if(op==Upgrade)
        {
            // 013C4AC4 与 020816E8 最终发送相同的 15 字节结构。
            byte amp=r.U8(),level=r.U8(),forge=r.U8(),enchant=r.U8();
            uint output=r.U32();
            byte emblems=r.U8();
            if(amp>1||enchant>1||emblems>1)throw new ProtocolException("Equipment upgrade selector");
            result=new(slot,id,Target:output,Amplified:amp,Level:level,Forge:forge,Enchant:enchant,Emblems:emblems);
        }
        else if(op is Imprint or Fusion)result=new(slot,id,r.U16(),r.U32());
        else if(op==Dark)
        {
            byte index=r.U8(),effect=r.U8(),remove=r.U8();
            if(index>1||remove>1||(remove!=0)!=(effect==0))throw new ProtocolException("Dark revelation selector");
            result=new(slot,id,Index:index,Effect:effect,Remove:remove);
        }
        else throw new ProtocolException("Equipment forge method");
        r.End();
        return result;
    }

    public static byte[] Success(ushort op,ushort slot,uint product)
    {
        var w=new PacketWriter().U8(1);
        if(op!=Dark)w.U16(slot).U32(product);
        if(op==Upgrade)w.U8(0);
        return w.Bytes();
    }
}
