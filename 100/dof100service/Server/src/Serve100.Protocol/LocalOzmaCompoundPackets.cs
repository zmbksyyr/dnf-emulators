using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public static class LocalOzmaCompoundPackets
{
    public const ushort Opcode=1903,StateOpcode=2071;
    public static (byte Action,ushort Left,ushort Right,ImmutableArray<uint> Excluded) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=132||body[0]!=0||body[1]>1||body[6..12].ContainsAnyExcept((byte)0))
            throw new ProtocolException("Invalid Ozma compound group, action or slots");
        var reader=new PacketReader(body[2..]);
        ushort left=reader.U16(),right=reader.U16();
        reader.Raw(6);
        var excluded=ImmutableArray.CreateBuilder<uint>();
        while(reader.Remaining>0)
        {
            uint item=reader.U32();
            if(item!=0){excluded.Add(item);continue;}
            if(reader.Raw(reader.Remaining).ContainsAnyExcept((byte)0))throw new ProtocolException("Non-contiguous Ozma exclusions");
        }
        return(body[1],left,right,excluded.ToImmutable());
    }

    // S1903 (0x1433A1260) 在判断是否成功之前就读取组、动作和结果。
    public static byte[] Reply(byte action,uint result,ushort error=0)
        =>(error==0?new PacketWriter().U8(1):new PacketWriter().U8(0).U16(error)).U8(0).U8(action).U32(result).Bytes();

    // N2071 (0x143412DC0) 一次读完五个 126 字节的槽位，0xff 表示未使用。
    public static byte[] State(uint result=0,ReadOnlySpan<uint> excluded=default)
    {
        byte[] body=new byte[630];
        for(int i=0;i<5;i++)body[126*i]=0xff;
        if(result==0)return body;
        if(excluded.Length is not (6 or 12 or 18 or 24))throw new ProtocolException("Invalid Ozma round");
        body[0]=0;
        body[1]=(byte)(excluded.Length/6);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),result);
        for(int i=0;i<excluded.Length;i++)BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(6+i*4),excluded[i]);
        return body;
    }
}
