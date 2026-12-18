using System.Buffers.Binary;

namespace Dnf100.Multiplayer.Raids;

// 100 客户端 018921C3、018E1D8B、04E97D83 均写入 0x060A。
// 两个连续 u32 由 04FB26C0 写出。不能使用上游 95 的 CMD1554。
internal static class FiendwarClient100Commands
{
    internal const ushort BossOpcode=1546;
    internal enum BossOperation:uint { Progress=0,Mechanism=1,Save=2 }
    internal readonly record struct BossReport(BossOperation Operation,uint Value);

    internal static BossReport ParseBoss(ReadOnlySpan<byte> body)
    {
        if(body.Length!=8)throw new InvalidDataException("Fiendwar boss command must contain exactly two u32 values");
        uint operation=BinaryPrimitives.ReadUInt32LittleEndian(body),value=BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        if(operation>2||operation!=1&&value>100)throw new InvalidDataException("Invalid Fiendwar boss operation or HP percentage");
        // 机制编号由当前轮次验证；语法层不能将它当作剩余 HP。
        return new((BossOperation)operation,value);
    }

    internal static void Test()
    {
        if(BossOpcode!=1546||ParseBoss(Convert.FromHexString("0000000064000000"))!=new BossReport(BossOperation.Progress,100)||
            ParseBoss(Convert.FromHexString("0100000006000000"))!=new BossReport(BossOperation.Mechanism,6)||
            ParseBoss(Convert.FromHexString("0200000000000000"))!=new BossReport(BossOperation.Save,0))
            throw new InvalidDataException("100 boss command vector differs");
        foreach(var body in new[]{Array.Empty<byte>(),new byte[7],new byte[9],Convert.FromHexString("0300000000000000"),
            Convert.FromHexString("0000000065000000"),Convert.FromHexString("02000000FFFFFFFF")})
        {
            try{ParseBoss(body);}catch(InvalidDataException){continue;}
            throw new InvalidDataException("Malformed boss command accepted");
        }
        // 1546 % 14 == 6，当前线协议使用 8 字节 KASUMI 分组，正文恰好一组。
        using var wire=new NativeWire(Enumerable.Range(0,334).Select(i=>(byte)i).ToArray());
        var logical=Convert.FromHexString("020000003C000000");
        var request=wire.EncodeRequest(BossOpcode,19,logical);
        var decoded=wire.Decode(BossOpcode,request.AsSpan(13));
        if(request.Length!=21||decoded.Length!=8||ParseBoss(decoded)!=new BossReport(BossOperation.Save,60))
            throw new InvalidDataException("100 boss command cipher boundary differs");
    }
}
