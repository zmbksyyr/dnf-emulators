using System.Collections.Immutable;

namespace Serve100.Protocol;

public sealed record LocalDungeonWireMonster(uint Code,byte Level,byte Type);
public sealed record LocalDungeonWireRun(uint Dungeon,byte Maze,byte BossX,byte BossY,byte X,byte Y,uint Map,uint Seed,
    IReadOnlyList<LocalDungeonWireMonster> Monsters,ushort ActorBase=402,bool CreateRoom=true);
public sealed record LocalDungeonDeathEntry(ushort Field0,ushort Field2,ulong Field4,ushort Field12);
/// <summary>The native client's death report. ReportedOwnerKey and the statistics
/// are client data; parsing them does not authenticate a kill or damage event.</summary>
public sealed record LocalDungeonDeathReport(uint ActorKey,ushort ReportedOwnerKey,ulong Field6,uint Field14,
    ulong Field18,uint Field26,ImmutableArray<LocalDungeonDeathEntry> Entries,ImmutableArray<byte> NativeTail,
    ImmutableArray<byte> OpaqueTrailer,ImmutableArray<byte> CompleteBody);
/// <summary>Matched launcher wire layout, distinct from the unpatched native consumer.
/// Protocol owns no business or PVF state.</summary>
public static class LocalDungeonPackets
{
    public static uint ReadSelector(ReadOnlySpan<byte> body)
    {var r=new PacketReader(body);uint target=r.U32();r.End();if(target>int.MaxValue)throw new ProtocolException("Selector target exceeds native signed width");return target;}
    public static bool NormalOptions(EnterDungeonRequest request)=>request.Dungeon<=int.MaxValue
        && request.Difficulty==0 && request.Field5==0 && request.Field7==0 && request.Field8==0
        && request.Field9 is 0 or ushort.MaxValue && request.Field11==0 && request.Field15==0
        && request.Flag==0 && request.NativeExtension is null or 0;
    public static void ReadLoaded(ReadOnlySpan<byte> body)
    {if(body.Length is not (8 or 16))throw new ProtocolException("Load completion must contain 8 or 16 bytes");}
    public static (byte X,byte Y) ReadMove(ReadOnlySpan<byte> body)
    {if(body.Length is not (64 or 100))throw new ProtocolException("Room movement must contain64 or100 bytes");return(body[0],body[1]);}
    public static LocalDungeonDeathReport ReadDeathReport(ReadOnlySpan<byte> body)
    {
        // Matched native sender3CE2680: fixed74 bytes plus14 per entry.
        // The final4 bytes have not been proved to be a checksum; retain them.
        if(body.Length<74 || body.Length!=74+14*body[30])
            throw new ProtocolException("Death report must contain74 plus14 bytes per declared entry");
        var r=new PacketReader(body);
        uint actor=r.U32();ushort owner=r.U16();ulong field6=r.U64();uint field14=r.U32();
        ulong field18=r.U64();uint field26=r.U32();byte count=r.U8();
        var entries=ImmutableArray.CreateBuilder<LocalDungeonDeathEntry>(count);
        for(int i=0;i<count;i++)entries.Add(new(r.U16(),r.U16(),r.U64(),r.U16()));
        var tail=r.Raw(39).ToArray().ToImmutableArray();var trailer=r.Raw(4).ToArray().ToImmutableArray();r.End();
        return new(actor,owner,field6,field14,field18,field26,entries.MoveToImmutable(),tail,trailer,body.ToArray().ToImmutableArray());
    }
    // CMD16 carries native error U16 plus member U8; the four-byte body is
    // already complete and must not use the launcher's two-byte expansion.
    public static byte[] EntryRejected()=>[0,4,0,0];
    public static byte[] EntryAccepted(ushort actor)=>new PacketWriter(4).U8(1).U8(3).U16(actor).Bytes();
    public static byte[] DeathRejected(uint actor)=>new PacketWriter(3).U8(0).U16(actor<ushort.MaxValue?(ushort)actor:ushort.MaxValue).Bytes();
    public static byte[] DeathNotice(ushort actor)=>new PacketWriter(8).U16(actor).U16(0).Raw([0,0,255,0]).Bytes();
    public static byte[] Permissions(IReadOnlyList<uint> ids)
    {if(ids.Count>ushort.MaxValue)throw new ProtocolException("Too many dungeon permissions");var w=new PacketWriter(2+ids.Count*5).U16((ushort)ids.Count);foreach(uint id in ids)w.U32(id).U8(1);return w.Bytes();}
    public static byte[] Info(LocalDungeonWireRun run)=>new PacketWriter(36).U32(run.Dungeon).U8(0).U16(0)
        .U8(run.Maze).U8(run.BossX).U8(run.BossY).U8(255).U8(255).U8(0).U8(0).U16(0).U16(12)
        .Raw(new byte[2]).U32(uint.MaxValue).Raw(new byte[6]).U8(0).U8(0).Raw(new byte[4]).Bytes();
    public static byte[] Start(LocalDungeonWireRun run)
    {
        int count=run.CreateRoom?run.Monsters.Count:0;
        if(count>byte.MaxValue || count>0&&(run.ActorBase<402 || (uint)run.ActorBase+count>ushort.MaxValue))
            throw new ProtocolException("Dungeon actors exceed their reserved native identity range");
        var w=new PacketWriter(23+count*21).U8(run.X).U8(run.Y).U8(0).U32(run.Seed)
            .U8(2).U8(0).U32(1).U8(run.CreateRoom?(byte)1:(byte)0).U32(run.Map).U8((byte)count);
        for(int i=0;i<count;i++)
        {
            var m=run.Monsters[i];
            // Native33E3355 reads an additional U8. The matched SceneCompat
            // AbsentFlag255 stub supplies255 without consuming wire bytes.
            w.U16(0).U32((uint)i).U16(checked((ushort)(run.ActorBase+i))).U32(m.Code).U8(m.Level).U8(m.Type).U8(0).U8(0).U32(0).U8(0);
        }
        return w.Raw(new byte[3]).U8(255).Bytes();
    }
    public static byte[] Loaded(byte level,uint experience,ushort sp=0,ushort tp=0)=>new PacketWriter(87).U8(level).U32(experience).U32(0)
        .U16(sp).U16(sp).U16(tp).U16(tp).Raw(new byte[70]).Bytes();
    public static byte[] State(ushort actor)=>new PacketWriter(4).U8(1).U16(actor).U8(1).Bytes();
}
