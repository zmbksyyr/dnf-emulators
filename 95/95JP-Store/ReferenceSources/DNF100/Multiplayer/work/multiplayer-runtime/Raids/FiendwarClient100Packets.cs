using System.Buffers.Binary;

namespace Dnf100.Multiplayer.Raids;

// Adapted from servers5a9/b113652 Network/Builders/FiendwarPackets.cs.
// CN100 constructor CCB0 registers the following handlers through 3A40B60,
// which tail-calls the notification registry 3A459B0. The packed row lengths
// and fields were rechecked against the actual 100 handlers, not shifted by
// an assumed version offset. These builders do not enable battle admission.
internal static class FiendwarClient100Packets
{
    internal const ushort RemainingOpcode=584,StateOpcode=1511,WarningsOpcode=1512,UsersOpcode=1513,MonstersOpcode=1514,
        EnemiesOpcode=1515,TimersOpcode=1516,MerchantOpcode=1517,SymbolsOpcode=1518,SupportOpcode=1542;
    internal readonly record struct User(uint Operation,byte Area,ushort Actor,uint RecoveryEnd);
    internal readonly record struct Unit(byte Area,uint Serial,byte Kind,uint Operation,uint RawFlags=2);
    internal readonly record struct Timer(byte Area,byte Kind,uint End,uint Duration);

    // 188BF30 reads exactly 3 bytes, then 1893770 uses u8 + u16.
    internal static byte[] State(byte operation,ushort argument)
    {if(operation>6)throw new InvalidDataException("Invalid Fiendwar state");var b=new byte[3];b[0]=operation;BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(1),argument);return b;}
    // Constructor 2D2FA07/2D2FA43: N584 -> 2D3E740 reads u8 slot,
    // u32 remaining seconds and adds the current synchronized client clock.
    internal static byte[] Remaining(uint seconds)
    {var b=new byte[5];BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(1),seconds);return b;}
    // 188B770: u8 count and 2 bytes per warning.
    internal static byte[] Warnings(IReadOnlyList<(byte Area,byte Warning)> rows)
    {var b=Counted(rows.Count,2);for(int i=0;i<rows.Count;i++){b[1+i*2]=rows[i].Area;b[2+i*2]=rows[i].Warning;}return b;}
    // 188B4E0: u8 count, 13-byte rows passed to 1894760.
    internal static byte[] Users(IReadOnlyList<User> rows)
    {
        var b=Counted(rows.Count,13);
        for(int i=0;i<rows.Count;i++)
        {
            var r=rows[i];if(r.Operation is not (1 or 2)||r.Actor==0)throw new InvalidDataException("Invalid Fiendwar user operation/identity");
            var s=b.AsSpan(1+i*13,13);BinaryPrimitives.WriteUInt32LittleEndian(s,r.Operation);s[4]=r.Area;
            BinaryPrimitives.WriteUInt32LittleEndian(s[5..],r.Actor);BinaryPrimitives.WriteUInt32LittleEndian(s[9..],r.RecoveryEnd);
        }
        return b;
    }
    // 188B190 reads 10 bytes; 188ACC0 reads 14 including the raw flags.
    internal static byte[] Monsters(IReadOnlyList<Unit> rows)=>Units(rows,false);
    internal static byte[] Enemies(IReadOnlyList<Unit> rows)=>Units(rows,true);
    private static byte[] Units(IReadOnlyList<Unit> rows,bool enemy)
    {
        int width=enemy?14:10;var b=Counted(rows.Count,width);
        for(int i=0;i<rows.Count;i++)
        {
            var r=rows[i];if(r.Operation is not (1 or 2))throw new InvalidDataException("Invalid Fiendwar unit operation");
            var s=b.AsSpan(1+i*width,width);s[0]=r.Area;BinaryPrimitives.WriteUInt32LittleEndian(s[1..],r.Serial);s[5]=r.Kind;
            BinaryPrimitives.WriteUInt32LittleEndian(s[6..],r.Operation);if(enemy)BinaryPrimitives.WriteUInt32LittleEndian(s[10..],r.RawFlags);
        }
        return b;
    }
    // 188B430: count plus 10-byte rows; 18944C0 consumes the two u8 and two u32.
    internal static byte[] Timers(IReadOnlyList<Timer> rows)
    {
        var b=Counted(rows.Count,10);for(int i=0;i<rows.Count;i++)
        {
            var r=rows[i];var s=b.AsSpan(1+i*10,10);s[0]=r.Area;s[1]=r.Kind;
            BinaryPrimitives.WriteUInt32LittleEndian(s[2..],r.End);BinaryPrimitives.WriteUInt32LittleEndian(s[6..],r.Duration);
        }
        return b;
    }
    // 188AF60 reads 5 bytes. 188BE80 iterates 8-byte symbol/value pairs.
    internal static byte[] Merchant(byte area,uint seconds)
    {var b=new byte[5];b[0]=area;BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(1),seconds);return b;}
    internal static byte[] Symbols(IReadOnlyList<(uint Symbol,uint Value)> rows)
    {
        var b=Counted(rows.Count,8);for(int i=0;i<rows.Count;i++)
        {BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(1+i*8),rows[i].Symbol);BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(5+i*8),rows[i].Value);}return b;
    }
    // 188BFA0 reads one byte, then starts the corresponding lane prompt.
    internal static byte[] Support(byte lane)=>lane<=2?[lane]:throw new InvalidDataException("Invalid support lane");
    private static byte[] Counted(int count,int width)
    {if(count is <0 or >255)throw new InvalidDataException("Fiendwar packet count exceeds u8");var b=new byte[1+count*width];b[0]=(byte)count;return b;}
}
