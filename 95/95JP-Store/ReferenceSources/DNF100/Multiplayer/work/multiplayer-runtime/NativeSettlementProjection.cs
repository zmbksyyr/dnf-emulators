using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// Native 100 result formats: verified against actual AOT replies and the 100
// N34/N35 readers. Each carrier owns its assets; these methods project UI data.
internal static class NativeSettlementProjection
{
    internal sealed record Reward(byte[] Prefix,byte[][] FreeRows,byte[] Tail);
    internal static byte[] PlayResult(byte[] body,ushort actor,IReadOnlySet<ushort>? roster=null)
    {
        // 100 客户端 3ea2ad0 按实际成员写 7 字节行，和 S5A9 的变长行一致。
        // 原生 100 服只接受单人正文，因此保留发送者行和完整统计尾再计算校验。
        if(body.Length<4||body[0]!=0||body[3] is <1 or >4)throw new InvalidDataException("Native result participant count differs");
        int count=body[3],maximumAt=4+7*count,checksumAt=maximumAt+38,logical=checksumAt+4;
        if(body.Length!=(logical+15)/16*16||body.AsSpan(logical).IndexOfAnyExcept((byte)0)>=0||
            BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(checksumAt))!=NativeDeathReport.Fold(body.AsSpan(0,checksumAt)))
            throw new InvalidDataException("Native result checksum or padding differs");
        var reported=new HashSet<ushort>();int own=-1;byte maximum=0;
        for(int i=0;i<count;i++)
        {
            int at=4+7*i;ushort id=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at));
            if(!reported.Add(id))throw new InvalidDataException("Repeated result participant");
            if(id==actor)own=at;
            maximum=Math.Max(maximum,body[at+6]);
        }
        if(own<0||body[maximumAt]!=maximum||count>1&&(roster is null||!roster.SetEquals(reported)))
            throw new InvalidDataException("Native result attribution differs from the admitted party");
        var native=new byte[64];body.AsSpan(0,3).CopyTo(native);native[3]=1;body.AsSpan(own,7).CopyTo(native.AsSpan(4));
        native[11]=native[10];body.AsSpan(maximumAt+1,37).CopyTo(native.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(native.AsSpan(49),NativeDeathReport.Fold(native.AsSpan(0,49)));
        return native;
    }
    internal static byte[] DiagnosticResult(ushort actor){var body=new byte[64];body[3]=1;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),actor);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(49),NativeDeathReport.Fold(body.AsSpan(0,49)));return body;}
    internal static byte[] DiagnosticPartyResult(ushort[] actors)
    {
        if(actors.Length is <2 or >4)throw new ArgumentException("Diagnostic party size differs");
        int checksumAt=42+7*actors.Length;var body=new byte[(checksumAt+4+15)/16*16];body[3]=(byte)actors.Length;
        for(int i=0;i<actors.Length;i++)BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4+i*7),actors[i]);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(checksumAt),NativeDeathReport.Fold(body.AsSpan(0,checksumAt)));return body;
    }
    internal static byte[] ResultRow(byte[] body,ushort actor)
    {
        if(body.Length<16||body[8]!=1||BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(9))!=actor||body.Length-16>=16||body.AsSpan(16).IndexOfAnyExcept((byte)0)>=0)throw new InvalidDataException("Native result row differs");return body.AsSpan(9,7).ToArray();
    }
    internal static byte[] Results(byte[] own,IEnumerable<byte[]> rows){var all=rows.ToArray();using var output=new MemoryStream();output.Write(own.AsSpan(0,8));output.WriteByte(checked((byte)all.Length));foreach(var row in all)output.Write(row);return output.ToArray();}
    internal static Reward Rewards(byte[] body,IReadOnlyDictionary<ushort,ushort> actors)
    {
        if(body.Length<159)throw new InvalidDataException("Truncated native settlement reward");uint count=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(155));if(count>512||159L+count*8>body.Length)throw new InvalidDataException("Native settlement actor count differs");
        int at=159+(int)count*8;var prefix=body.AsSpan(0,at).ToArray();var seen=new HashSet<ushort>();for(int i=0;i<count;i++){int position=159+i*8;uint id=BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(position));if(id>=ushort.MaxValue||!seen.Add((ushort)id)||!actors.TryGetValue((ushort)id,out ushort world))throw new InvalidDataException("Native settlement experience actor is outside this run");BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(position),world);}
        var rows=new byte[8][];for(int i=0;i<8;i++){if(at>=body.Length)throw new InvalidDataException("Truncated native free-card count");int size=1+body[at]*8;if(at>body.Length-size)throw new InvalidDataException("Truncated native free-card rewards");rows[i]=body.AsSpan(at,size).ToArray();at+=size;}
        // The native writer puts its displayed total in a little-endian u32
        // at offset 30. Observed 2.2 values include 180 in dungeon 3 and 371
        // in dungeon 5. This field goes back only to its original recipient.
        // The native service, not this display projection, commits rewards.
        var tail=body.AsSpan(at);
        if(rows.Skip(1).Any(r=>r.Length!=1)||tail.Length<90||tail.Length-90>=16||
            tail.Slice(4,26).IndexOfAnyExcept((byte)0)>=0||tail[34..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException($"Unsupported extended native settlement reward (length={body.Length}, tail={tail.Length})");
        return new(prefix,rows,body.AsSpan(at,90).ToArray());
    }
    internal static byte[] Rewards(Reward own,(byte Slot,Reward Value)[] members){using var output=new MemoryStream();output.Write(own.Prefix);for(byte slot=0;slot<8;slot++){var member=members.SingleOrDefault(m=>m.Slot==slot);output.Write(member.Value is null?new byte[1]:member.Value.FreeRows[0]);}output.Write(own.Tail);return output.ToArray();}
    internal static ushort[] Layout(byte[] body){if(body.Length<17||body[0]!=1||body.Length-17>=16||body.AsSpan(17).IndexOfAnyExcept((byte)0)>=0)throw new InvalidDataException("Native card layout differs");return Enumerable.Range(0,8).Select(i=>BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1+2*i))).ToArray();}
    internal static byte[] Layout((byte Slot,ushort[] Values)[] members){var body=new byte[17];body[0]=1;for(int i=0;i<8;i++)BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1+2*i),ushort.MaxValue);foreach(var member in members){BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1+2*member.Slot),member.Values[0]);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1+2*(member.Slot+4)),member.Values[4]);}return body;}
    internal static (byte[] Header,byte[] Row) Card(byte[] body,byte slot)
    {
        if(body.Length<33||body[0]>1||slot>=4)throw new InvalidDataException("Native card reply differs");int at=body[0]==1?1:3;if(at>body.Length)throw new InvalidDataException("Native card error is truncated");var header=body.AsSpan(0,at).ToArray();byte[]? selected=null;
        for(int i=0;i<8;i++){if(at>body.Length-3)throw new InvalidDataException("Native card row is truncated");int size=4+body[at+2]*8;if(at>body.Length-size)throw new InvalidDataException("Native card reward row is truncated");var row=body.AsSpan(at,size).ToArray();if(i==0){if(row[0] is not (0 or 255)||row[1] is not (0 or 255))throw new InvalidDataException("Native card owner differs");if(row[0]==0)row[0]=slot;if(row[1]==0)row[1]=slot;selected=row;}else if(!row.SequenceEqual(EmptyCard))throw new InvalidDataException("Private native card contains another participant");at+=size;}
        if(body.Length-at>=16||body.AsSpan(at).IndexOfAnyExcept((byte)0)>=0)throw new InvalidDataException("Native card padding differs");return(header,selected!);
    }
    internal static readonly byte[] EmptyCard=[255,255,0,0];
    internal static byte[] Cards(byte[] header,(byte Slot,byte[]? Row)[] members){using var output=new MemoryStream();output.Write(header);for(byte slot=0;slot<8;slot++)output.Write(members.SingleOrDefault(m=>m.Slot==slot).Row??EmptyCard);return output.ToArray();}
}
