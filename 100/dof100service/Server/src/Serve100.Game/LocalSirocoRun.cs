using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// The single-player server can visit a multi-party floor one gate at a time.
// Only a committed kill goes into Cleared. Inactive guide lanes are UI state.
public sealed record LocalSirocoRun(bool Single,bool Hard=false)
{
    public const int Gate=190,PhaseSeconds=2400;
    public const uint NormalTicket=10316036,GuideTicket=10316916,HardTicket=490018323;
    public uint Ticket=>Single?GuideTicket:Hard?HardTicket:NormalTicket;
    public ImmutableHashSet<uint> Cleared {get;init;}=ImmutableHashSet<uint>.Empty;
    // 一人开普通团才分配灵魂顺位。入图仅预览，击杀结算提交后才固定本门顺位。
    public ImmutableArray<int> SoloGateRanks {get;init;}=[];
    // 普通 PHASE 的 SET TIMER 7 99999 300 从本次入图起算，切房和重发不续时。
    public const int GateSeconds=300;
    public bool SoloGate(uint dungeon)=>!SoloGateRanks.IsEmpty&&dungeon is >=100000231 and <=100000234;
    public static bool GateExpired(LocalDungeonState run,TimeProvider time)=>
        time.GetElapsedTime(run.StartedAtTimestamp)>=TimeSpan.FromSeconds(GateSeconds);
    public ImmutableArray<int> RanksFor(uint dungeon)
    {
        if(!SoloGate(dungeon)||Cleared.Contains(dungeon))return SoloGateRanks;
        int selected=(int)(dungeon-100000231);
        int next=SoloGateRanks.IndexOf(1+Cleared.Count(id=>id is >=100000231 and <=100000234));
        return SoloGateRanks.SetItem(selected,SoloGateRanks[next]).SetItem(next,SoloGateRanks[selected]);
    }
    public Guid LastRun {get;init;}
    // 困难第一阶段要清完 357、358、374 三张守门图。
    public byte Phase=>(Single?Cleared.Contains(100000401):Hard?Cleared.Contains(100000357)&&Cleared.Contains(100000358)&&Cleared.Contains(100000374)
        :Cleared.Contains(100000245)&&Cleared.Contains(100000246))?(byte)1:(byte)0;
    public bool Finished=>Single?Cleared.Contains(100000411):Cleared.Any(id=>IsCoffin(id)&&IsHard(id)==Hard);
    public static bool IsHard(uint id)=>id is >=100000343 and <=100000372 or 100000374;
    /// <summary>普通和困难的三棺，清掉任意一棺即通关。</summary>
    public static bool IsCoffin(uint id)=>id is >=100000269 and <=100000271 or >=100000367 and <=100000369;
    public static bool SecondPhase(uint id)=>id is >=100000261 and <=100000274 or >=100000359 and <=100000372 or >=100000403 and <=100000416;
    public static bool IsMap(uint id)=>IsHard(id)||id is >=100000231 and <=100000246 or >=100000261 and <=100000274 or >=100000387 and <=100000416;
    public static bool FirstReward(uint id)=>id is 100000245 or 100000246 or 100000401 or 100000357 or 100000358 or 100000374;
    public static bool RewardMap(uint id)=>FirstReward(id)||id==100000411||IsCoffin(id);
    public uint FirstGate=>Single?100000387u:Hard?100000343u:100000231u;
    public static string Key(Guid run)=>$"siroco:clear:v1:{run:N}";
    public static string DailyKey(DateTimeOffset now)
        =>FormattableString.Invariant($"siroco:day:{LocalOculusEntryRules.Periods(now).Day}");
    public static string WeeklyKey(DateTimeOffset now,int ordinal)
        =>FormattableString.Invariant($"siroco:week:{LocalRaid.WeeklyReceiptPeriod(now)}:{ordinal}");

    // 困难另有每周一次的限制，同时占用普通的每日和每周次数。
    public static string HardWeeklyKey(DateTimeOffset now)
        =>HardWeeklyKey(now,1);
    public static string HardWeeklyKey(DateTimeOffset now,int ordinal)
        =>FormattableString.Invariant($"siroco:hard-week:{LocalRaid.WeeklyReceiptPeriod(now)}{(ordinal==1?"":":"+ordinal)}");
    // siroco.etc [WEEKLY CLEAR COUNT]/[HARD WEEKLY CLEAR COUNT]，由 LocalDungeonCatalog.PrepareSiroco 解析。
    public static byte WeeklyLimit {get;private set;}=2;
    public static byte HardWeeklyLimit {get;private set;}=1;
    public static void SetWeeklyLimits(long weekly,long hard)
    {
        if(weekly is <1 or >255||hard is <1 or >255)throw new InvalidDataException("Siroco weekly clear limits are outside 1..255");
        WeeklyLimit=(byte)weekly;HardWeeklyLimit=(byte)hard;
    }
    public static int NextWeeklyOrdinal(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        for(int n=1;n<WeeklyLimit;n++)if(!assets.Receipts.ContainsKey(WeeklyKey(now,n)))return n;
        return WeeklyLimit;
    }
    public static int NextHardWeeklyOrdinal(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        for(int n=1;n<HardWeeklyLimit;n++)if(!assets.Receipts.ContainsKey(HardWeeklyKey(now,n)))return n;
        return HardWeeklyLimit;
    }
    public bool CanClear(LocalAssetsSnapshot assets,DateTimeOffset now)=>!assets.Receipts.ContainsKey(DailyKey(now))
        &&!assets.Receipts.ContainsKey(WeeklyKey(now,WeeklyLimit))&&!(Hard&&assets.Receipts.ContainsKey(HardWeeklyKey(now,HardWeeklyLimit)));

    private uint[] Floor()
    {
        bool Done(uint id)=>Cleared.Contains(id);
        if(Finished)return [];
        if(Single)
        {
            // SINGLE RAID TYPE 0. Do not unlock the parallel route on a retry.
            if(!Done(100000387))return [100000387];
            if(!Done(100000394))return [100000391,100000392,100000393,100000394];
            if(!Done(100000397))return [100000395,100000397];
            if(!Done(100000401))return [100000395,100000399,100000401];
            if(!Done(100000403))return [100000403];
            if(!Done(100000409))return [100000407,100000409];
            if(!Done(100000414))return [100000414,100000415];
            if(!Done(100000416))return [100000415,100000416];
            return [100000411,100000415];
        }
        if(Hard)
        {
            // 第三层必打 353、354，351、352 是支援；第四层必打 357、358、374，355、356 是支援。
            if(!Done(100000343)||!Done(100000344)||!Done(100000345)||!Done(100000346))
                return [100000343,100000344,100000345,100000346];
            if(!Done(100000350))return [100000347,100000348,100000349,100000350];
            if(!Done(100000353)||!Done(100000354))return [100000351,100000352,100000353,100000354];
            if(Phase==0)return [100000351,100000352,100000355,100000356,100000357,100000358,100000374];
            if(!Done(100000359)||!Done(100000360)||!Done(100000361)||!Done(100000362))
                return [100000359,100000360,100000361,100000362];
            if(!Done(100000365)||!Done(100000366))return [100000363,100000364,100000365,100000366];
            return [100000367,100000368,100000369,100000370,100000371,100000372];
        }
        if(!Done(100000231)||!Done(100000232)||!Done(100000233)||!Done(100000234))
            return [100000231,100000232,100000233,100000234];
        if(!Done(100000238))return [100000235,100000236,100000237,100000238];
        if(!Done(100000239)||!Done(100000240))return [100000239,100000240,100000241,100000242];
        if(Phase==0)return [100000241,100000242,100000243,100000244,100000245,100000246];
        if(!Done(100000261)||!Done(100000262)||!Done(100000263)||!Done(100000264))
            return [100000261,100000262,100000263,100000264];
        if(!Done(100000267)||!Done(100000268))return [100000265,100000266,100000267,100000268];
        // 成品服抓包：第二阶段第三层 269–274 一次全开（状态 0），直接进 271 打倒希洛克即通关。
        return [100000269,100000270,100000271,100000272,100000273,100000274];
    }

    public IEnumerable<uint> Available(int elapsed)=>elapsed is >=0 and <PhaseSeconds?Floor().Where(id=>!Cleared.Contains(id)):[];
    // 测试开关：dist\Server\runtime\siroco-fast.flag 存在（或环境变量 SERVE100_SIROCO_FAST=1）时，
    // 普通攻坚同一层并列的门打通一扇即整层通关。只缩短单人测试，奖励仍按阶段各发一次。
    public static Func<bool> FastTest {get;set;}=()=>Environment.GetEnvironmentVariable("SERVE100_SIROCO_FAST")=="1"
        ||File.Exists(Path.Combine(Environment.CurrentDirectory,"runtime","siroco-fast.flag"));
    public static uint[] Siblings(bool single,uint id)
    {
        if(single)return [id];
        foreach(var group in (uint[][])[[100000231,100000232,100000233,100000234],[100000239,100000240],[100000245,100000246],
            [100000261,100000262,100000263,100000264],[100000267,100000268],
            [100000343,100000344,100000345,100000346],[100000353,100000354],[100000357,100000358,100000374],
            [100000359,100000360,100000361,100000362],[100000365,100000366]])
            if(group.Contains(id))return group;
        return [id];
    }

    public static bool DeadBoss(LocalDungeonState run,LocalDungeonRoom room)
    {
        if(run.Definition is not {} map||!IsMap(map.Id)||map.BossX!=room.X||map.BossY!=room.Y)return false;
        int first=LocalDungeonNavigation.ActorBase(run);
        return room.Monsters.Select((m,i)=>(m,i)).Any(row=>row.m is {Type:3,Dummy:false,BlocksRoom:true}
            &&run.DeadActors.Contains(checked((ushort)(first+row.i))));
    }

    public static (LocalRaidState Raid,LocalCharacter Character,LocalAssetsSnapshot Assets,long Mail) Complete(
        LocalRaidState? raid,LocalDungeonState run,LocalCharacter character,LocalAssetsSnapshot assets,string death,TimeProvider time)
    {
        if(raid is not {ValidSiroco:true,Siroco:{} current,Timer:{Running:true} timer}
            ||run is not {Gate:Gate,Phase:LocalDungeonPhase.Ready,Death:null,DungeonCleared:true,Definition:{} map,Room:{} room}
            ||run.CharacterId!=character.Id||run.RunId==Guid.Empty||!run.InitializedRooms.Contains((room.X,room.Y))
            ||!DeadBoss(run,room)||!LocalDungeonCombatRules.RoomCleared(run,room)||!assets.Receipts.ContainsKey(death))
            throw new InvalidDataException("Missing Siroco boss clear");
        var now=time.GetUtcNow();
        int elapsed=timer.Elapsed(time);
        string key=Key(run.RunId);
        // 小队共用一个副本编号：队友先结算时，本人已经随攻坚队记过这次通关和奖励。
        if(current.LastRun==run.RunId&&assets.Receipts.ContainsKey(key))return (raid,character,assets,0);
        string weekly=WeeklyKey(now,NextWeeklyOrdinal(assets,now));
        if(!current.Available(elapsed).Contains(map.Id)||assets.Receipts.ContainsKey(key)||!LocalRaid.CanClear(raid,assets,now)
            ||current.LastRun!=Guid.Empty&&!assets.Receipts.ContainsKey(Key(current.LastRun)))
            throw new InvalidDataException("Unavailable Siroco clear");
        var next=current with {Cleared=current.Cleared.Union(FastTest()?Siblings(current.Single,map.Id):[map.Id]),
            SoloGateRanks=current.RanksFor(map.Id),LastRun=run.RunId};
        bool first=current.Phase!=next.Phase;
        string slot=first?weekly+":first":weekly;
        long mail=0;
        if((first||next.Finished)&&!assets.Receipts.ContainsKey(slot))
        {
            if(map.SirocoRewards is not {} rewards||rewards.Dungeon!=map.Id)
                throw new InvalidDataException("Missing Siroco reward plan");
            var delivery=LocalMailboxRules.DeliverSiroco(character.Id,character.Gameplay.Mailbox,key,rewards,run.RunId,now);
            if(!delivery.Created)throw new InvalidDataException("Duplicate Siroco reward");
            mail=delivery.MailId;
            character=character with {Gameplay=character.Gameplay with {Mailbox=delivery.Next}};
        }
        string input=JsonSerializer.Serialize(new{run.Owner,run.Epoch,run.CharacterId,run.RunId,Dungeon=map.Id,map.ResourceHash,
            Raid=raid.Key,current.Single,Previous=current.LastRun,Death=death,RewardHash=map.SirocoRewards?.ResourceHash});
        string result=JsonSerializer.Serialize(new{next.Phase,next.Finished,Elapsed=elapsed,MailId=mail});
        assets=LocalReceiptAdditions.Append(assets,new(key,input,result));
        if(mail!=0)assets=LocalReceiptAdditions.Append(assets,new(slot,input,result));
        if(next.Finished)
        {
            string day=DailyKey(now);
            assets=LocalReceiptAdditions.Append(assets,new(day,input,result));
            if(current.Hard)assets=LocalReceiptAdditions.Append(assets,new(HardWeeklyKey(now,NextHardWeeklyOrdinal(assets,now)),input,result));
            if(mail!=0&&!current.Single&&map.SirocoRewards?.TrophyPool is {} pool)
                assets=pool.Credit(assets,raid.PaidEntry,map.Id,run.RunId,key,now);
        }
        if(first)timer=new(time.GetTimestamp(),checked((uint)now.ToUnixTimeSeconds()),0);
        return (raid with {Siroco=next,Timer=timer},character,assets,mail);
    }
}
