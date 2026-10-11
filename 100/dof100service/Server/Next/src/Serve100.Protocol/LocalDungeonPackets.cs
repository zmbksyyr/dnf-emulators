namespace Serve100.Protocol;

public sealed record LocalDungeonWireMonster(uint Code,byte Level,byte Type);
public sealed record LocalDungeonWireRun(uint Dungeon,byte Maze,byte BossX,byte BossY,byte X,byte Y,uint Map,uint Seed,
    IReadOnlyList<LocalDungeonWireMonster> Monsters);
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
    // CMD16 carries native error U16 plus member U8; the four-byte body is
    // already complete and must not use the launcher's two-byte expansion.
    public static byte[] EntryRejected()=>[0,4,0,0];
    public static byte[] EntryAccepted(ushort actor)=>new PacketWriter(4).U8(1).U8(3).U16(actor).Bytes();
    public static byte[] Permissions(IReadOnlyList<uint> ids)
    {if(ids.Count>ushort.MaxValue)throw new ProtocolException("Too many dungeon permissions");var w=new PacketWriter(2+ids.Count*5).U16((ushort)ids.Count);foreach(uint id in ids)w.U32(id).U8(1);return w.Bytes();}
    public static byte[] Info(LocalDungeonWireRun run)=>new PacketWriter(36).U32(run.Dungeon).U8(0).U16(0)
        .U8(run.Maze).U8(run.BossX).U8(run.BossY).U8(255).U8(255).U8(0).U8(0).U16(0).U16(12)
        .Raw(new byte[2]).U32(uint.MaxValue).Raw(new byte[6]).U8(0).U8(0).Raw(new byte[4]).Bytes();
    public static byte[] Start(LocalDungeonWireRun run)
    {
        if(run.Monsters.Count>byte.MaxValue)throw new ProtocolException("Too many dungeon actors");
        var w=new PacketWriter(24+run.Monsters.Count*23).U8(run.X).U8(run.Y).U8(0).U32(run.Seed)
            .U8(2).U8(0).U32(1).U8(1).U32(run.Map).U8((byte)run.Monsters.Count);
        for(int i=0;i<run.Monsters.Count;i++)
        {
            var m=run.Monsters[i];
            // Native33E3355 reads an additional U8. The matched SceneCompat
            // AbsentFlag255 stub supplies255 without consuming wire bytes.
            w.U16(0).U32((uint)i).U16(checked((ushort)(402+i))).U32(m.Code).U8(m.Level).U8(m.Type).U8(0).U8(0).U32(0).U8(0);
        }
        return w.Raw(new byte[3]).U8(255).Bytes();
    }
    public static byte[] Loaded(byte level,uint experience)=>new PacketWriter(87).U8(level).U32(experience).U32(0)
        .U16(0).U16(0).U16(0).U16(0).Raw(new byte[70]).Bytes();
    public static byte[] State(ushort actor)=>new PacketWriter(4).U8(1).U16(actor).U8(1).Bytes();
}
