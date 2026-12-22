using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalWeiyangTicketKind { Solo,Broken,Bound,Party,PartyBound,PartyTrial,Trial }

/// <summary>
/// 未央幻境司南。编号规则来自 compassdata.etc 的 [upgrade info]：每五个编号一组，依次是
/// 单人、损坏、单人绑定、组队、组队绑定；1..5 阶每阶 20 张，6 阶起每阶 40 张；每阶另有一张组队试炼和一张单人试炼。
/// 载入资源时会逐行核对，表变了就停用玩法，不会按旧规则发票。
/// </summary>
public readonly record struct LocalWeiyangTicket(uint Item,byte Floor,LocalWeiyangTicketKind Kind,uint Dungeon)
{
    public const uint First=490015175,Last=490015794,FirstPartyTrial=490016004,FirstTrial=490016481;
    public const int Floors=18;
    private static readonly byte[] OptionCounts=[2,2,3,3,4,4,5,5,5,6,6,6,7,7,7,8,8,8];
    private static readonly byte[] AltarCounts=[0,0,0,0,0,1,1,1,1,1,2,2,2,2,3,3,3,4];
    private static readonly ushort[] Powers=[0,1,10,30,80,120,150,200,250,300,400,500,600,650,700,750,800,900];
    private static readonly byte[] ExtraCommon=[32,38,45,47,49,52,53,56,57,58,59,61,64,67,70,73,76,79];
    private static readonly byte[] PowerPerMonster=[1,1,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16];
    // [miang devil palace monster count]，同一阶的 20/40 个副本一致。
    private static readonly (byte Common,byte Follower)[] Counts=
        [(21,0),(25,0),(28,0),(31,0),(31,0),(31,0),(34,0),(34,1),(36,1),(38,1),(39,1),(39,2),(39,2),(40,2),(40,3),(41,3),(41,3),(100,4)];

    public int OptionCount=>OptionCounts[Floor-1];
    public int Altars=>AltarCounts[Floor-1];
    public int RequiredPower=>Powers[Floor-1];
    public int ExtraCommonLimit=>ExtraCommon[Floor-1];
    public int PowerStep=>PowerPerMonster[Floor-1];
    public int PowerLimit=>ExtraCommonLimit*PowerStep;
    public (byte Common,byte Follower) BaseCount=>Special?((byte)0,(byte)0):Counts[Floor-1];
    public bool Party=>Kind is LocalWeiyangTicketKind.Party or LocalWeiyangTicketKind.PartyBound or LocalWeiyangTicketKind.PartyTrial;
    public bool Broken=>Kind==LocalWeiyangTicketKind.Broken;
    public bool Special=>Kind is LocalWeiyangTicketKind.PartyTrial or LocalWeiyangTicketKind.Trial;
    public bool Tradable=>Kind is LocalWeiyangTicketKind.Solo or LocalWeiyangTicketKind.Party;
    public bool Bound=>Kind is LocalWeiyangTicketKind.Bound or LocalWeiyangTicketKind.PartyBound;
    /// <summary>挑战失败时退回的票；损坏司南和单人试炼是最后一次机会，不再退。</summary>
    public uint Returned=>Kind switch
    {
        LocalWeiyangTicketKind.Broken or LocalWeiyangTicketKind.Trial=>0,
        LocalWeiyangTicketKind.PartyTrial=>FirstTrial+(uint)Floor-1,
        _=>Item-(Item-First)%5+1
    };

    public static LocalWeiyangTicket? Find(uint item)
    {
        if(item is >=First and <=Last)
        {
            uint n=item-First;
            byte floor=(byte)(n<100?n/20+1:(n-100)/40+6);
            return new(item,floor,(LocalWeiyangTicketKind)(n%5),400000187+n+(n>=198?23u:0u));
        }
        if(item is >=FirstPartyTrial and <FirstPartyTrial+Floors)
            return new(item,(byte)(item-FirstPartyTrial+1),LocalWeiyangTicketKind.PartyTrial,400000839+item-FirstPartyTrial);
        if(item is >=FirstTrial and <FirstTrial+Floors)
            return new(item,(byte)(item-FirstTrial+1),LocalWeiyangTicketKind.Trial,400000879+item-FirstTrial);
        return null;
    }
    public static bool IsDungeon(uint? id)=>id is >=400000187 and <=400000384 or >=400000408 and <=400000829
        or >=400000839 and <=400000856 or >=400000879 and <=400000896;
    /// <summary>同阶、同类型的可用编号：绑定票转换从这里抽。</summary>
    public static ImmutableArray<uint> Same(int floor,LocalWeiyangTicketKind kind)
    {
        uint start=First+(uint)(floor<=5?(floor-1)*20:100+(floor-6)*40);
        return Enumerable.Range(0,floor<=5?4:8).Select(i=>start+(uint)(i*5)+(uint)kind).ToImmutableArray();
    }
}

/// <summary>司南实例尾部的 12 字节：8 条词条，随从数、普通怪数、累计融合魔化值。没有融合过的票后四字节为零。</summary>
public static class LocalWeiyangCompassCore
{
    public static (byte Common,byte Follower,ushort Power) Population(LocalWeiyangTicket ticket,ReadOnlySpan<byte> core)
    {
        if(core.Length!=153)throw new InvalidDataException("Invalid compass item core");
        if(ticket.Special)return default;
        ushort power=BinaryPrimitives.ReadUInt16LittleEndian(core[138..]);
        var (common,follower)=ticket.BaseCount;
        if(ticket.Broken&&(core[136]|core[137])!=0)return (core[137],core[136],power);
        return ((byte)(common+Math.Min(power,ticket.PowerLimit)/ticket.PowerStep),follower,power);
    }
    public static void WritePopulation(Span<byte> core,byte common,byte follower,int power)
    {
        core[136]=follower;core[137]=common;
        BinaryPrimitives.WriteUInt16LittleEndian(core[138..],(ushort)power);
    }
    public static ulong Options(ReadOnlySpan<byte> core)=>BinaryPrimitives.ReadUInt64LittleEndian(core[128..]);
    public static IEnumerable<byte> Lines(ulong options)
    {
        for(int i=0;i<8;i++)if((byte)(options>>(8*i)) is not 0 and var id)yield return id;
    }
}
