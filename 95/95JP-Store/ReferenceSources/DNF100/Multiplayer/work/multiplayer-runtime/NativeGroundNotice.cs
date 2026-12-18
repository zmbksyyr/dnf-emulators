using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// Certified fixed 153-byte inventory rows, including normal items, currency
// and pet equipment. Extended compass/odd/avatar rows require their own schema.
internal sealed class NativeGroundNotice
{
    internal const int RowLength=161;
    internal readonly byte[] Body;
    internal readonly int Count,LogicalLength;
    internal ushort Actor=>BinaryPrimitives.ReadUInt16LittleEndian(Body);
    internal uint[] Keys=>Enumerable.Range(0,Count).Select(i=>BinaryPrimitives.ReadUInt32LittleEndian(Body.AsSpan(4+i*RowLength))).ToArray();
    internal NativeGroundNotice(byte[] padded)
    {
        if(padded.Length<9)throw new InvalidDataException("Truncated native ground notification");Body=padded.ToArray();Count=BinaryPrimitives.ReadUInt16LittleEndian(Body.AsSpan(2));
        if(Count>512)throw new InvalidDataException("Native ground row resource bound exceeded");LogicalLength=checked(9+Count*RowLength);
        if(Body.Length<LogicalLength||Body.Length-LogicalLength>=16||Body.AsSpan(LogicalLength).IndexOfAnyExcept((byte)0)>=0||!Body.AsSpan(LogicalLength-5,5).SequenceEqual(new byte[]{0,0,255,0,0}))throw new InvalidDataException("Native ground item schema or padding differs");
        if(Keys.Any(k=>k is 0 or >=ushort.MaxValue)||Keys.Distinct().Count()!=Count)throw new InvalidDataException("Native ground item identities differ");
        for(int i=0;i<Count;i++){int at=4+i*RowLength;int item=BinaryPrimitives.ReadInt32LittleEndian(Body.AsSpan(at+6)),value=BinaryPrimitives.ReadInt32LittleEndian(Body.AsSpan(at+10));if(BinaryPrimitives.ReadInt16LittleEndian(Body.AsSpan(at+4))!=0||item<0||value<0||item==0&&value==0||BinaryPrimitives.ReadUInt16LittleEndian(Body.AsSpan(at+157))!=ushort.MaxValue||BinaryPrimitives.ReadUInt16LittleEndian(Body.AsSpan(at+159))==0)throw new InvalidDataException("Native ground main-item row differs");}
    }
    internal byte[] Project(ushort worldActor,PrivateSceneKeys keys)
    {
        var result=Body.AsSpan(0,LogicalLength).ToArray();BinaryPrimitives.WriteUInt16LittleEndian(result,worldActor);
        for(int i=0;i<Count;i++){int at=4+i*RowLength;uint source=BinaryPrimitives.ReadUInt32LittleEndian(Body.AsSpan(at));ushort world=keys.Announce(source,Body.AsSpan(at+4,RowLength-4));BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(at),world);}return result;
    }
    internal static byte[] PickupRequest(byte[] padded,uint nativeKey)
    {
        if(padded.Length!=24||padded[4]!=0||padded.AsSpan(20).IndexOfAnyExcept((byte)0)>=0)throw new InvalidDataException("Native ground pickup envelope differs");
        var result=padded.AsSpan(0,20).ToArray();BinaryPrimitives.WriteUInt32LittleEndian(result,nativeKey);return result;
    }
    internal static byte[] PickupNotice(byte[] padded,uint nativeKey,ushort worldKey,ushort player,byte slot)
    {
        if(slot>=4||padded.Length<6||BinaryPrimitives.ReadUInt32LittleEndian(padded)!=nativeKey||BinaryPrimitives.ReadUInt16LittleEndian(padded.AsSpan(4))!=player)throw new InvalidDataException("Native pickup receipt identity differs");
        if(padded.Length==24){if(padded.AsSpan(19).IndexOfAnyExcept((byte)0)>=0)throw new InvalidDataException("Native item pickup padding differs");var result=padded.AsSpan(0,19).ToArray();BinaryPrimitives.WriteUInt32LittleEndian(result,worldKey);return result;}
        // Actual EXE RVA 33fef20..33ff218 reads eight (present,u32 amount)
        // rows. A present row has a component count; a nonzero count adds
        // count*u32 and one further u32. The NativeAOT host emits count=1,
        // unlike the old managed builder's count=0. Preserve the entire row.
        if(padded.Length<48||padded.Length>2048)throw new InvalidDataException("Native gold pickup envelope differs");
        var rows=new byte[8][];int at=6;
        for(int i=0;i<8;i++){
            int start=at;Require(5);byte present=padded[at];uint amount=BinaryPrimitives.ReadUInt32LittleEndian(padded.AsSpan(at+1));at+=5;
            if(present>1||i==0&&(present!=1||amount==0)||i!=0&&(present!=0||amount!=0))throw new InvalidDataException("Native private gold distribution differs");
            if(present!=0){Require(1);int components=padded[at++];if(components>0){Require(checked(4*components+4));at+=4*components+4;}}
            rows[i]=padded.AsSpan(start,at-start).ToArray();
        }
        if(padded.Length!=(at+7)/8*8||padded.AsSpan(at).IndexOfAnyExcept((byte)0)>=0)throw new InvalidDataException("Native gold pickup padding differs");
        rows[slot]=rows[0];if(slot!=0)rows[0]=new byte[5];
        var gold=new byte[at];BinaryPrimitives.WriteUInt32LittleEndian(gold,worldKey);BinaryPrimitives.WriteUInt16LittleEndian(gold.AsSpan(4),player);int offset=6;foreach(var row in rows){row.CopyTo(gold,offset);offset+=row.Length;}return gold;
        void Require(int size){if(size<0||at>padded.Length-size)throw new InvalidDataException("Truncated native gold distribution");}
    }
}
