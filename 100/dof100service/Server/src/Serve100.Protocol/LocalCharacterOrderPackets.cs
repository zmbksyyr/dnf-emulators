using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalCharacterOrderRequest(bool Swap,bool Before,bool SourceFixed,uint Source,bool TargetFixed,uint Target);
// C1/295 选角换位。逻辑体 16 字节：
// 互换  U8(1) U8 源固定 U32 源 U8 目标固定 U32 目标 + 5 字节 0；
// 移动  U8(0) U8 插到前 U8 源固定 U32 源 U8 目标固定 U32 目标 + 4 字节 0。
// 本机抓到的移动样本：00 01 00 01000000 00 03000000（源 1 插到目标 3 之前）。
// 原生按块补齐，长度探针会先给出去掉尾部 0 的版本，这里补齐到 16 字节再解析。
public static class LocalCharacterOrderPackets
{
    public const ushort Opcode=295;
    private const int Length=16;
    public static LocalCharacterOrderRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length is 0 or >Length)throw new ProtocolException("Character order body length is invalid");
        Span<byte> full=stackalloc byte[Length];full.Clear();body.CopyTo(full);
        if(full[0]>1)throw new ProtocolException("Character order kind is invalid");
        bool swap=full[0]==1;int field=swap?1:2;
        if(!swap&&full[1]>1||full[field]>1||full[field+5]>1||full[(field+10)..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Character order fields or padding are invalid");
        return new(swap,!swap&&full[1]==1,full[field]==1,BinaryPrimitives.ReadUInt32LittleEndian(full[(field+1)..]),
            full[field+5]==1,BinaryPrimitives.ReadUInt32LittleEndian(full[(field+6)..]));
    }
    // 回包 8 字节：成功 01 + 7 字节 0；失败 00 13 + 6 字节 0（与 115 原生回包一致）。
    public static byte[] Reply(bool success)=>success?[1,0,0,0,0,0,0,0]:[0,19,0,0,0,0,0,0];
}
