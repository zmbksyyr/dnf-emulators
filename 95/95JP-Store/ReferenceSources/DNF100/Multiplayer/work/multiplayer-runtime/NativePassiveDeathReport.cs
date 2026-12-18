using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// 100 C39 的静态对象分支，与怪物实体死亡不同。字段边界来自匹配辅助程序集
// Client100RoomTransitionRequest.B；对象编号是 PVF 模板号，不属于共享怪物编号表。
internal sealed class NativePassiveDeathReport
{
    private readonly byte[] body;
    internal uint Code=>BinaryPrimitives.ReadUInt32LittleEndian(body);
    internal byte Opaque36=>body[36];
    internal ushort RandomLow16=>BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(39));
    internal uint Opaque42=>BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(42));
    internal byte Opaque69=>body[69];
    internal static bool IsCandidate(ReadOnlySpan<byte> bytes)=>bytes.Length==80&&bytes[30]==0&&bytes[37]==1;

    internal NativePassiveDeathReport(ReadOnlySpan<byte> bytes)
    {
        if(!IsCandidate(bytes)||BinaryPrimitives.ReadUInt32LittleEndian(bytes[70..])!=NativeDeathReport.Fold(bytes[..70])||
            bytes[74..].IndexOfAnyExcept((byte)0)>=0||BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..])!=ushort.MaxValue||
            bytes.Slice(6,30).IndexOfAnyExcept((byte)0)>=0||bytes[38]!=0||bytes[41]!=0||
            bytes.Slice(46,23).IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Invalid native passive-object death envelope");
        uint code=BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if(code is 0 or >int.MaxValue)throw new InvalidDataException("Invalid passive-object resource code");
        body=bytes.ToArray();
    }

    internal byte[] ForCarrier()=>body.ToArray();
}
