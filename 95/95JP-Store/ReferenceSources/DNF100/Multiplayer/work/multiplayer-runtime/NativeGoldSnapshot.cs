using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

internal static class NativeGoldSnapshot
{
    // 100 的主背包及交易显示共用 153 字节行；不能使用 95 的 123 字节行。
    internal static byte[]? Read(ushort opcode,ReadOnlySpan<byte> body,byte[]? previous)
    {
        int header=opcode==13?5:opcode==14?3:0;
        if(header==0||body.Length<header||body[0]!=0)return previous;
        int count=BinaryPrimitives.ReadUInt16LittleEndian(body[(header-2)..]);int logical=header+153*count;
        if(count>512||!NativeWire.HasInventoryPadding(opcode,body,logical))return null;
        byte[]? result=opcode==13?null:previous;var seen=new HashSet<ushort>();
        for(int i=0;i<count;i++)
        {
            var row=body.Slice(header+153*i,153);ushort slot=BinaryPrimitives.ReadUInt16LittleEndian(row);
            if(!seen.Add(slot))return null;
            if(slot!=0)continue;
            if(BinaryPrimitives.ReadUInt32LittleEndian(row[2..])!=0)return null;
            result=row.ToArray();
        }
        return result;
    }
    internal static uint Amount(byte[] row)=>BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(6));
    internal static byte[] Delta(byte[] row){var body=new byte[156];body[1]=1;row.CopyTo(body,3);return body;}
    internal static byte[] Offer(byte[] row,uint amount){var body=row.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(6),amount);return body;}
}
