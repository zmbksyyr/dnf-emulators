using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// A dungeon clear and its stage mail share the death commit. Normal and guide
// boards have separate map sets, and never grant permissions to one another.
public sealed partial record LocalOzmaRun
{
    public const uint Fork=400001551,Terror=400001552,AlternateFork=400001553,Tower=400001554,Throne=400001555;
    public bool Normal {get;init;}
    public bool Alternate {get;init;}
    public uint Entrance=>Alternate?AlternateFork:Fork;
    public ImmutableHashSet<uint> Cleared {get;init;}=ImmutableHashSet<uint>.Empty;
    public byte Phase=>Cleared.Contains(Normal?100000601u:Terror)?(byte)1:(byte)0;
    public bool Finished=>Normal?Cleared.Any(IsThrone):Cleared.Contains(Throne);
    public static ImmutableArray<uint> NormalThrones {get;}=[100000610,100000611,100000612];
    public static bool IsThrone(uint id)=>NormalThrones.Contains(id);
    public ImmutableArray<uint> ThroneDamage {get;init;}=[0,0,0];
    public uint PatternHp=>Math.Max(1u,LifeLeft);
    private uint LifeLeft=>Battle.InitialHp-ThroneDamage[0]-ThroneDamage[1]-ThroneDamage[2];
    public bool Deathless=>Normal&&Phase==1&&!Cleared.Contains(100000608)&&PatternHp<=5000;

    // C654 的 234..236 按攻坚小队编号累计，和实际进入的三个王座编号无关。
    public LocalOzmaRun? ReportThrone(LocalDungeonState run,int squad,uint symbol,uint value,int elapsed=0,long? counterMs=null)
    {
        if(!Normal||Phase!=1||Finished||squad is <1 or >3||value>10000||elapsed<0||elapsed>=Limit
            ||run is not {Gate:LocalOzmaGuide.Gate,Phase:LocalDungeonPhase.Ready,Death:null,DungeonCleared:false,
                Definition:{} map,Room:{} room}||!IsThrone(map.Id)||!map.IsBossRoom(room)
            ||!run.InitializedRooms.Contains((room.X,room.Y))||!room.Monsters.Any(m=>m is {Type:3,Dummy:false,Code:109010898})
            ||DeadBoss(run,room))return null;
        if(symbol!=233+squad)return ReportPattern(squad,symbol,value,elapsed,run.CharacterId,counterMs);
        int i=squad-1;
        uint next=Math.Min(value,ThroneDamage[i]+LifeLeft);
        if(next<=ThroneDamage[i])return this;
        return this with {ThroneDamage=ThroneDamage.SetItem(i,next),
            Battle=Battle with {Support=Battle.Support||LifeLeft-(next-ThroneDamage[i])<=7000}};
    }
    public static bool StageReward(uint id)=>id is Terror or Throne or 100000601||IsThrone(id);
    public int AuxiliaryReset {get;init;}
    public DateTimeOffset RetryAfter {get;init;}
    public bool RetryPending(DateTimeOffset now)=>now<RetryAfter;
    public Guid LastRun {get;init;}
    public static string Key(Guid run)=>$"ozma-guide:clear:v1:{run:N}";
    private static readonly uint[] Maps=[Tower,Fork,AlternateFork,Terror,Throne];
    private static readonly uint[] NormalMaps=Enumerable.Range(100000592,21).Select(i=>(uint)i).ToArray();
    public IEnumerable<uint> Available(int elapsed)=>(Normal?NormalMaps:Maps).Where(id=>Open(id,elapsed));
    public int Limit=>Normal?(Phase==0?1800:1200):LocalRaidTimer.Duration;
    public bool Open(uint id,int elapsed)=>elapsed>=0&&elapsed<Limit&&!Finished&&(Normal?NormalOpen(id,elapsed):id switch
    {
        Fork or AlternateFork=>id==Entrance&&Phase==0&&!Cleared.Contains(Entrance),
        Terror=>Phase==0&&Cleared.Contains(Entrance),
        Tower=>Phase==0&&elapsed-AuxiliaryReset>=300,
        Throne=>Phase==1&&Cleared.Contains(Entrance),
        _=>false
    });

    private bool NormalOpen(uint id,int elapsed)
    {
        if(Phase==1)return id switch
        {
            100000608=>Battle.Support&&!Cleared.Contains(id),
            100000609=>Battle.Started&&(GardenAt<0||elapsed-GardenAt>=GardenCooldown),
            _=>IsThrone(id)
        };
        if(id==100000607)return elapsed-AuxiliaryReset>=300;
        if(Cleared.Contains(id))return false;
        return id switch
        {
            100000592 or 100000593 or 100000594 or 100000595=>!Cleared.Contains(100000596),
            100000596=>Cleared.Contains(100000594),
            100000602 or 100000604 or 100000605 or 100000606=>!Cleared.Contains(100000603),
            100000603=>Cleared.Contains(100000604),
            100000597 or 100000598 or 100000599 or 100000600=>Cleared.Contains(100000596)&&Cleared.Contains(100000603),
            100000601=>Cleared.Contains(100000599),
            _=>false
        };
    }

    // 原生中转门携带 1..3。首入仍只认 0/4，过门和重发分别核对实际出口、当前加载局。
    public static bool NormalDifficulty(LocalDungeonState run,LocalDungeonEnterCommand enter)
        =>enter.Difficulty is 0 or 4||enter.Difficulty is >=1 and <=3&&run.Gate==LocalOzmaGuide.Gate
            &&(run is {Phase:LocalDungeonPhase.Ready,Definition:{} map,Room:{} room}&&Exit(map.Id,room.MapId,enter.Dungeon)
                ||run is {Phase:LocalDungeonPhase.Loading,Definition:not null}
                    &&run.RequestedDungeon==enter.Dungeon&&run.Definition.Id==enter.Dungeon&&run.InitializedRooms.IsEmpty);

    // 引导 400001553：(4,0) 400004362 失败回 (1,0)，成功进 (5,0)。
    // 普通团本 100000603（安息之墓）：(1,0) 100002874 失败回 (0,0)，成功进 Boss 房 (2,0)。
    // 转移包括倒地角色，不生成死亡或复活。
    internal static bool ChariotTransfer(LocalDungeonState run,byte x,byte y)
        =>run is {Gate:LocalOzmaGuide.Gate,Phase:LocalDungeonPhase.Ready,InCinematicLayer:false,DungeonCleared:false}
            &&(run is {Definition.Id:AlternateFork,Room:{MapId:400004362,X:4,Y:0,Monsters:[{Code:109012550}]}}
                    &&run.InitializedRooms.Contains((4,0))&&(x,y) is (1,0) or (5,0)
                ||run is {Definition.Id:100000603,Room:{MapId:100002874,X:1,Y:0}}
                    &&run.Room.Monsters.Any(m=>m.Code==109012553)
                    &&run.InitializedRooms.Contains((1,0))&&(x,y) is (0,0) or (2,0));

    // 反向图的 DGN 源格可能与领主不一致，王座的源格甚至越界。返回只认本次传送的原房。
    internal static bool EgoWarp(LocalDungeonState run,byte x,byte y)
    {
        if(run is not {Gate:LocalOzmaGuide.Gate,Phase:LocalDungeonPhase.Ready,InCinematicLayer:false,DungeonCleared:false,
            Definition:{Id:>=100000592 and <=100000612} map,Room:{} room}
            ||!run.InitializedRooms.Contains((room.X,room.Y))||Boss(map.Id)==0)return false;
        if(map.Warps.Any(w=>w.DestinationX==room.X&&w.DestinationY==room.Y))
            return (x,y)==(run.OzmaEgoOrigin??(map.BossX,map.BossY));
        return map.Warps.Any(w=>w.DestinationX==x&&w.DestinationY==y
            &&((room.X,room.Y)==(w.SourceX,w.SourceY)||(room.X,room.Y)==(map.BossX,map.BossY)));
    }

    // ozma.etc CHECK ENTER DUNGEON is keyed by the actual exit MAP,
    // not just the parent area or a client-supplied destination.
    public bool CanSwitch(LocalDungeonState run,uint destination,int elapsed)
    {
        if(!Normal||run is not {Gate:LocalOzmaGuide.Gate,Phase:LocalDungeonPhase.Ready,DungeonCleared:false,
            Definition:{} dungeon,Room:{} room}||!Open(destination,elapsed))return false;
        if(IsThrone(dungeon.Id))return Exit(dungeon.Id,room.MapId,destination);
        if(run.Death is not null||!run.InitializedRooms.Contains((room.X,room.Y))
            ||room.Monsters.Any(m=>m.BlocksRoom)&&!run.ClearedRooms.Contains((room.X,room.Y)))return false;
        return Exit(dungeon.Id,room.MapId,destination);
    }

    private static bool Exit(uint dungeon,uint map,uint destination)
        =>(dungeon,map,destination) is
            (>=100000610 and <=100000612,_,100000608 or 100000609) or
            (100000592,100002960,100000593) or (100000592,100002966,100000594)
            or (100000592,100002968,100000595) or (100000592,100002964,100000596)
            or (100000597,100003126,100000598) or (100000597,100003130,100000599)
            or (100000597,100003125,100000600) or (100000597,100003121,100000601)
            or (100000602,100002250,100000604) or (100000602,100002247,100000605)
            or (100000602,100002237,100000606) or (100000602,100002243,100000603);

    public static uint Boss(uint dungeon)=>dungeon switch
    {
        Fork or 100000596=>109012547,Terror or 100000601=>109012541,Tower or 100000607=>109012561,
        Throne or >=100000610 and <=100000612=>109010898,
        100000593=>109012551,100000594=>109012549,100000595=>109012552,100000598=>109012545,
        100000599=>109012543,100000600=>109012546,AlternateFork or 100000603=>109012554,100000604=>109012556,
        100000605=>109012559,100000606=>109012560,100000608=>109012564,100000609=>109012570,_=>0
    };
    public static bool DeadBoss(LocalDungeonState run,LocalDungeonRoom room)
    {
        if(run.Definition is not {} map||map.BossX!=room.X||map.BossY!=room.Y||Boss(map.Id)==0)return false;
        int first=LocalDungeonNavigation.ActorBase(run);
        return room.Monsters.Select((m,i)=>(m,i)).Any(row=>row.m.Type==3&&!row.m.Dummy&&row.m.Code==Boss(map.Id)
            &&run.DeadActors.Contains(checked((ushort)(first+row.i))));
    }

    public static (LocalRaidState Raid,LocalCharacter Character,LocalAssetsSnapshot Assets,long Mail) Complete(
        LocalRaidState? raid,LocalDungeonState run,LocalCharacter character,LocalAssetsSnapshot assets,
        string death,TimeProvider time)
    {
        if(raid is not {Timer:{Running:true} timer,ValidOzma:true}
            ||run.Gate!=LocalOzmaGuide.Gate||run.Phase!=LocalDungeonPhase.Ready||run.CharacterId!=character.Id
            ||run.RunId==Guid.Empty||run.Death!=null||!run.DungeonCleared||run.Definition is not {} map
            ||run.Room is not {} room||!run.InitializedRooms.Contains((room.X,room.Y))
            ||!DeadBoss(run,room)||!LocalDungeonCombatRules.RoomCleared(run,room)||!assets.Receipts.ContainsKey(death))
            throw new InvalidDataException("Ozma guide requires a committed terminal room");
        var elapsed=timer.Elapsed(time);
        var key=Key(run.RunId);
        // 小队共用一个副本编号：队友先结算时，本人已经随攻坚队记过这次通关和奖励。
        if(raid.Guide.LastRun==run.RunId&&assets.Receipts.ContainsKey(key))return (raid,character,assets,0);
        if(!raid.Guide.Open(map.Id,elapsed)||assets.Receipts.ContainsKey(key)
            ||raid.Guide.LastRun!=Guid.Empty&&!assets.Receipts.ContainsKey(Key(raid.Guide.LastRun)))
            throw new InvalidDataException("Ozma guide stage unavailable or already cleared");
        var progress=raid.Guide.ClearSupport(map.Id,elapsed) with {Cleared=raid.Guide.Cleared.Add(map.Id),LastRun=run.RunId,
            AuxiliaryReset=map.Id is Tower or 100000607?elapsed:map.Id==100000601?0:raid.Guide.AuxiliaryReset};
        long mail=0;
        var now=time.GetUtcNow();
        // Keep first-phase grants bound to the next *completed* raid slot.
        // A second-phase timeout or disconnect can spend another ticket but
        // must not mint a fresh first-phase mail for that slot.
        string weekly=WeeklyKey(now,NextWeeklyOrdinal(assets,now));
        string stageKey=weekly+":first";
        if(!LocalRaid.CanClear(raid,assets,now))
            throw new InvalidDataException("Ozma clear limit reached");
        bool first=progress.Phase!=raid.Guide.Phase;
        if(StageReward(map.Id)&&(!first||!assets.Receipts.ContainsKey(stageKey)))
        {
            if(map.OzmaRewards is not {} rewards||rewards.Dungeon!=map.Id||rewards.ResourceHash.Length!=64)
                throw new InvalidDataException("Missing confirmed Ozma stage reward");
            var delivery=LocalMailboxRules.Deliver(character.Id,character.Gameplay.Mailbox,key,
                rewards.Plan(run.RunId),checked((uint)now.ToUnixTimeSeconds()));
            if(!delivery.Created)throw new InvalidDataException("Duplicate Ozma reward");
            mail=delivery.MailId;
            character=character with {Gameplay=character.Gameplay with {Mailbox=delivery.Next}};
        }
        var input=JsonSerializer.Serialize(new{run.Owner,run.Epoch,run.CharacterId,run.RunId,Dungeon=map.Id,map.ResourceHash,
            Raid=raid.Key,Previous=raid.Guide.LastRun,Death=death,RewardHash=map.OzmaRewards?.ResourceHash});
        var result=JsonSerializer.Serialize(new{progress.Phase,progress.Finished,Elapsed=elapsed,MailId=mail});
        assets=LocalReceiptAdditions.Append(assets,new(key,input,result));
        if(first&&mail!=0)assets=LocalReceiptAdditions.Append(assets,new(stageKey,input,result));
        if(progress.Finished)
        {
            string day=DailyKey(now);
            assets=LocalReceiptAdditions.Append(assets,new(weekly,input,result));
            assets=LocalReceiptAdditions.Append(assets,new(day,input,result));
            if(mail!=0&&progress.Normal&&map.OzmaRewards?.TrophyPool is {} pool)
                assets=pool.Credit(assets,raid.PaidEntry,map.Id,run.RunId,key,now);
        }
        if(map.Id==100000601)timer=new(time.GetTimestamp(),checked((uint)now.ToUnixTimeSeconds()),0);
        var next=raid with {Guide=progress,Timer=timer};
        if(first||map.Id==100000609)next=next with {Sanity=next.SanityLimit};
        return (next,character,assets,mail);
    }

    public static string DailyKey(DateTimeOffset now)
        =>FormattableString.Invariant($"ozma-normal:day:{LocalOculusEntryRules.Periods(now).Day}");
    public static string WeeklyKey(DateTimeOffset now,int ordinal)
        =>FormattableString.Invariant($"ozma-normal:week:{LocalRaid.WeeklyReceiptPeriod(now)}:{ordinal}");
    // ozma.etc [WEEKLY CLEAR COUNT]，由 LocalDungeonCatalog.PrepareNormalOzma 解析。
    public static byte WeeklyLimit {get;private set;}=2;
    public static void SetWeeklyLimit(long value)
    {
        if(value is <1 or >255)throw new InvalidDataException("Ozma weekly clear limit is outside 1..255");
        WeeklyLimit=(byte)value;
    }
    public static int NextWeeklyOrdinal(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        for(int n=1;n<WeeklyLimit;n++)if(!assets.Receipts.ContainsKey(WeeklyKey(now,n)))return n;
        return WeeklyLimit;
    }
}
