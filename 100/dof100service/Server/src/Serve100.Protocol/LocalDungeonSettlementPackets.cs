using System.Collections.Immutable;
using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalDungeonBossConfirmation(ushort Actor,ImmutableArray<byte> CompleteBody);
public sealed record LocalDungeonPlayResult(byte RankPoint,ImmutableArray<byte> CompleteBody);
public sealed record LocalDungeonSettlementExit(byte Action,byte Option,ImmutableArray<byte> CompleteBody);

/// <summary>Matching100 settlement grammar from fd59e68 and the pinned native
/// 33D3250/3383D92 consumers. Opaque request fields remain in the durable receipt.</summary>
public static class LocalDungeonSettlementPackets
{
    public static LocalDungeonBossConfirmation ReadBossConfirmation(ReadOnlySpan<byte> body)
    {
        if(body.Length!=39 || BinaryPrimitives.ReadUInt32LittleEndian(body[4..])!=0 || body[12]!=0)
            throw new ProtocolException("Boss confirmation requires39 bytes and the confirmed zero fields");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body[2..]),body.ToArray().ToImmutableArray());
    }
    public static LocalDungeonPlayResult ReadPlayResult(ReadOnlySpan<byte> body)
    {
        bool compact=body.Length>=42 && (body.Length-42)%7==0;
        bool optional=body.Length>=46 && (body.Length-46)%7==0;
        if(body.Length>46+7*byte.MaxValue || !compact&&!optional)
            throw new ProtocolException("Play result requires42+7*n or46+7*n native bytes");
        return new(body[10],body.ToArray().ToImmutableArray());
    }
    public static void ReadEmpty(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Settlement card view request must be empty");}
    public static void ReadEmptyFreeCard(ReadOnlySpan<byte> body)
    {
        // 18B176F free sender writes selector0, local party index0;
        // 3383EA0 automatic path writes just local party index0.
        if(!(body.Length==1&&body[0]==0 || body.Length==2&&body[0]==0&&body[1]==0))
            throw new ProtocolException("Only the announced empty local free-card group is supported");
    }
    public static LocalDungeonSettlementExit ReadExit(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (2 or 3) || body[1]>3
            || !(body[0]==1 || body[0]==2 && body.Length==3 && body[2]==1))
            throw new ProtocolException("Settlement exit requires action1 or the three-byte action2 option confirmation with trailer1");
        return new(body[0],body[1],body.ToArray().ToImmutableArray());
    }
    public static byte[] BossConfirmed(ushort actor)=>new PacketWriter(4).U8(1).U8(1).U16(actor).Bytes();
    public static byte[] Entry()=>[0];
    public static byte[] PlayResult(ushort character,uint elapsedMilliseconds,byte rankPoint)
        =>new PacketWriter(16).U8(0).U32(elapsedMilliseconds).U8(0).U8(rankPoint).U8(1).U8(1)
            .U16(character).U32(elapsedMilliseconds).U8(0).Bytes();
    public static byte[] CharacterState(byte level,uint experience,ushort sp,ushort tp)
        =>new PacketWriter(87).U8(level).U32(experience).U32(0).U16(sp).U16(sp).U16(tp).U16(tp).Raw(new byte[70]).Bytes();
    public static byte[] ClearReward(uint normal,uint champion,uint superChampion,uint boss)
    {
        uint monsterTotal=checked(normal+champion+superChampion+boss);
        var w=new PacketWriter(261).U32(0).U32(1).U32(0).U32(0).U8(0);
        for(int i=0;i<22;i++)w.U32(0);
        w.U8(0).U8(0);
        for(int i=0;i<8;i++)w.U32(0);
        w.U32(1).U32(champion).U32(superChampion).U32(boss).U32(0);
        // Eight empty member/card reward groups. No guessed random pool or award.
        for(int i=0;i<8;i++)w.U8(0);
        w.U32(0).Raw(new byte[16]);
        w.U32(0).U32(0).U8(1).U8(0).U32(monsterTotal).U32(0).U32(0).U32(0);
        w.Raw(new byte[8]).Raw(new byte[40]);
        return w.Bytes();
    }
    public static byte[] Scroll()=>[1];
    public static byte[] CardLayout(ushort remainingFatigue)
    {
        var w=new PacketWriter(17).U8(1).U16(remainingFatigue);
        for(int i=1;i<8;i++)w.U16(ushort.MaxValue);
        return w.Bytes();
    }
    public static byte[] EmptyFreeCard()
    {
        // Native337D380..337D4E3 consumes eight complete member groups.
        var w=new PacketWriter(33).U8(1);
        for(int i=0;i<8;i++)w.U8(i==0?(byte)0:(byte)255).U8(255).U8(0).U8(0);
        return w.Bytes();
    }
    public static byte[] Exit(byte action,byte option)=>[1,action,option];
}
