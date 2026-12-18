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
    // NOTI33 (FAIL_CLEAR_DUNGEON) is one reason byte. 100 = the revive
    // countdown expired, 0 = the default failure/death exit.
    public static byte[] FailClear(byte reason)=>[reason];
    public static byte[] Accepted(ushort actor)=>new PacketWriter(4).U8(1).U16(actor).U8(0).Bytes();
    public static byte[] Rejected()=>[0,0,0];
    // Inventory119 currency row: list0, one row, slot1/template1/count.
    public static byte[] Coin(uint count)=>new PacketWriter(3+ItemCore.Native).U8(0).U16(1).U16(1).U32(1).U32(count).Raw(new byte[109+ItemCore.Width-ItemCore.Legacy]).Bytes();
}
