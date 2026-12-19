namespace Serve100.Protocol;

public static class LocalRevivalPackets
{
    public static (ushort X,ushort Y,ushort Related) ReadDeath(ReadOnlySpan<byte> body)
    {var r=new PacketReader(body);var value=(r.U16(),r.U16(),r.U16());r.End();return value;}
    public static ushort ReadRevive(ReadOnlySpan<byte> body)
    {
        if(body.Length!=2)throw new ProtocolException("Revival requires the complete actor key");
        var r=new PacketReader(body);ushort value=r.U16();r.End();return value;
    }
    public static byte[] State(ushort actor,bool alive)=>new PacketWriter(4).U16(actor).U8(alive?(byte)1:(byte)0).U8(0).Bytes();
    // 0/33 is the local player's stamina/condition byte: 100 is healthy and
    // any smaller value runs the native weakened-state presentation. The
    // old台服 giveup penalty sends 10 (CUser::giveup_panalty).
    public static byte[] Weakness(byte condition)=>[condition];
    public static byte[] Accepted(ushort actor)=>new PacketWriter(4).U8(1).U16(actor).U8(0).Bytes();
    public static byte[] Rejected()=>[0,0,0];
    // Inventory119 currency row: list0, one row, slot1/template1/count.
    public static byte[] Coin(uint count)=>new PacketWriter(3+ItemCore.Native).U8(0).U16(1).U16(1).U32(1).U32(count).Raw(new byte[109+ItemCore.Width-ItemCore.Legacy]).Bytes();
}
