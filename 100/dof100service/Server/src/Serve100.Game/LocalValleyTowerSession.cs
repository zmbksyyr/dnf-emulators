using System.Collections.Immutable;

namespace Serve100.Game;

public readonly record struct LocalValleyPrize(uint Item,uint Count);
public sealed record LocalAltarEnemy(byte Index,ushort Actor,uint Code,byte Rank,byte Level,ushort Time,ushort X,ushort Y,ushort Z);

/// <summary>一局亡者峡谷塔的进度。副本场景仍由 LocalDungeonState 承载，RunId 不一致即作废。</summary>
public sealed record LocalValleySession(LocalValleyTowerKind Kind,uint Dungeon,Guid Owner,long Epoch,ushort Character,Guid Run):IModuleState
{
    public bool Loaded {get;init;}
    public long StartedAt {get;init;}
    public long LoadedAt {get;init;}
    /// <summary>通关事实已经入账。之后的死亡报告不再改变本局。</summary>
    public bool Finished {get;init;}
    public long FinishedAt {get;init;}
    /// <summary>结算页已经下发。</summary>
    public bool Shown {get;init;}
    public uint ElapsedMs {get;init;}
    public uint BestMs {get;init;}
    public ImmutableArray<LocalValleyPrize> Prizes {get;init;}=[];

    // 祭坛
    public ImmutableArray<uint> Maps {get;init;}=[];
    public int Room {get;init;}
    public int Round {get;init;}
    public bool RoomDone {get;init;}
    public bool Prepared {get;init;}
    /// <summary>本轮间歇开始的时刻，下发 0/215 时起算。</summary>
    public long IntervalAt {get;init;}
    public byte Choice {get;init;}
    public ushort LastActor {get;init;}=401;
    public ImmutableDictionary<ushort,LocalAltarEnemy> Living {get;init;}=ImmutableDictionary<ushort,LocalAltarEnemy>.Empty;
    public bool Ultimate=>Kind==LocalValleyTowerKind.UltimateAltar;
    public bool Altar=>Kind is LocalValleyTowerKind.EndlessAltar or LocalValleyTowerKind.UltimateAltar;
    public int MaxRounds=>Ultimate?7:15;
    /// <summary>奖励金币用的击杀权重：普通 1、精英 2、领主 4。</summary>
    public uint KillWeight {get;init;}
    public bool PrizeShown {get;init;}
    /// <summary>排名页播完后客户端自己打开奖励窗口，奖励数据在通关 8 秒后下发。</summary>
    public bool PrizeDue(TimeProvider clock)=>Altar&&Finished&&!PrizeShown&&clock.GetElapsedTime(FinishedAt)>=TimeSpan.FromSeconds(8);
    public bool Waiting=>Altar&&Loaded&&!Finished&&!RoomDone&&Living.IsEmpty&&Round<MaxRounds;
    public bool NeedChoice=>Ultimate&&Round is >=1 and <=5;
    /// <summary>当前这一轮是不是本房间最后一轮。</summary>
    public bool LastWave=>Round==MaxRounds-1||!Ultimate&&Round%5==4;
    public uint IntervalMs=>NeedChoice?5000u:3000u;
    /// <summary>客户端只在第一轮请求开始（C1/258），之后各轮由服务端在间歇结束时刷怪。</summary>
    public bool WaveDue(TimeProvider clock)=>Waiting&&IntervalAt!=0&&clock.GetElapsedTime(IntervalAt)>=TimeSpan.FromMilliseconds(IntervalMs);

    // 冥灵之塔
    public long Week {get;init;}
    public int Floor {get;init;}
    public int Cleared {get;init;}
    public bool Bonus {get;init;}
    public bool BonusSeen {get;init;}
    public uint Monster {get;init;}
    public ImmutableArray<int> Rank {get;init;}=[0,0,0,0,0,0];

    // 眩惑之塔
    public long Day {get;init;}
    public int Depth {get;init;}

    public bool Current(LocalAccountSnapshot account,LocalDungeonState run)=>Owner==account.OwnerGuid&&Epoch==account.Epoch
        &&Character==account.Selected?.Id&&run.Current(account)&&Run!=Guid.Empty&&run.RunId==Run;
    public static LocalValleySession? Of(SessionSnapshot snapshot)
        =>snapshot.Get<LocalValleySession>() is {} session&&snapshot.Get<LocalAccountSnapshot>() is {} account
            &&snapshot.Get<LocalDungeonState>() is {} run&&session.Current(account,run)?session:null;

    /// <summary>客户端收到结算页后未必再请求离场，服务端到点补发。通关后没有请求结算时先补结算页。</summary>
    public bool ResultDue(TimeProvider clock)=>Finished&&!Shown&&Kind!=LocalValleyTowerKind.Grave
        &&clock.GetElapsedTime(FinishedAt)>=TimeSpan.FromSeconds(5);
    public bool ReturnDue(TimeProvider clock)=>Finished&&(Shown||Kind==LocalValleyTowerKind.Grave)
        &&clock.GetElapsedTime(FinishedAt)>=TimeSpan.FromSeconds(Kind switch
        {
            LocalValleyTowerKind.Grief=>10,
            LocalValleyTowerKind.Grave=>Shown?10:30,
            LocalValleyTowerKind.Dazzlement=>30,
            _=>22,
        });

    /// <summary>生成本轮怪物。条件不齐时返回 null，等客户端的另一半请求。</summary>
    public (LocalValleySession Next,ImmutableArray<LocalAltarEnemy> Wave)? StartRound()
    {
        if(!Waiting||!Prepared||NeedChoice&&Choice==0)return null;
        var rows=LocalAltarWaves.Maps[Maps[Room]][Ultimate?Round:Round%5];
        var wave=ImmutableArray.CreateBuilder<LocalAltarEnemy>();
        var groups=new Dictionary<byte,int>();
        int last=0;ushort actor=LastActor;
        foreach(var row in rows.Where(r=>r.Choice==0||r.Choice==Choice))
        {
            // 组内各行同时计时，下一组接在上一组开始之后。
            if(!groups.TryGetValue(row.Group,out int start))groups[row.Group]=last=start=last+row.Delay;
            for(int n=0;n<row.Copies;n++)
                wave.Add(new(row.Index,++actor,row.Code,row.Rank,(byte)(Ultimate?70:60),
                    checked((ushort)(start+row.Gap*n)),row.X,row.Y,row.Z));
        }
        if(wave.Count==0)throw new InvalidDataException("Altar round has no wave");
        var list=wave.ToImmutable();
        return (this with {LastActor=actor,Living=list.ToImmutableDictionary(e=>e.Actor)},list);
    }
    public LocalValleySession Kill(ushort actor)
    {
        uint weight=Living.TryGetValue(actor,out var enemy)?enemy.Rank switch{0=>1u,1 or 2=>2u,_=>4u}:0;
        var next=this with {Living=Living.Remove(actor),KillWeight=KillWeight+weight};
        if(!next.Living.IsEmpty)return next;
        int round=Round+1;
        return next with {Round=round,Prepared=false,Choice=0,RoomDone=round==MaxRounds||!Ultimate&&round%5==0};
    }
}
