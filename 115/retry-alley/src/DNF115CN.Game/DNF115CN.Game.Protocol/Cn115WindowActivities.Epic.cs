#nullable enable
using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Persistence;
using Session=DNF115CN.Persistence.SqliteWindowActivityStore.Session;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115WindowActivities
{
    // [SERVER_POLICY V5-EPIC-1] Retain PVF mission goals/rewards. Reset0 uses the
    // existing local game-day boundary, reset1 is cumulative in this local epoch.
    public const string EpicEpoch="local-epiccollect-v1";
    public Func<long,long,DateTimeOffset?>? IsolatedFixtureUtc { get; init; }
    private DateTimeOffset EpicNow(long account,long character)=>IsolatedFixtureUtc?.Invoke(account,character) ?? (clock??TimeProvider.System).GetUtcNow();
    private static string EpicDay(DateTimeOffset moment)=>Cn115LocalActivityCalendar.NextDailyReset(moment)
        .AddDays(-1).ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    public WindowOutcome EpicLogin(long account,long character,Action selected)
    {
        var moment=EpicNow(account,character);
        return store.Run(account,character,selected,s=>
        {
            s.EpicLogin(EpicDay(moment),moment.ToUnixTimeSeconds());
            return new(true,"史诗活动登录已记录");
        });
    }
    public void AttachEpicSettlements(SqliteCharacterStore characterStore)
    {
        characterStore.EpicClearProjection=(db,tx,account,character,run,dungeon)=>
        {
            // [SERVER_POLICY V5-EPIC-2] Missing CN event maps use committed local dungeon clears.
            var moment=EpicNow(account,character);
            store.CreditEpicClear(db,tx,character,run,dungeon,EpicDay(moment),moment.ToUnixTimeSeconds());
        };
    }
    public static int RouletteIndex(int roll,System.Collections.Generic.IReadOnlyList<PvfWindowActivities.RouletteReward> rows)
    {
        if(roll<0 || rows.Count==0 || rows.Any(r=>r.Weight<=0))
            throw new InvalidDataException("Invalid roulette selection input");
        
        long pick=roll;
        foreach(var row in rows)if((pick-=row.Weight)<0)return row.Index;
        throw new InvalidDataException("Roulette selection overflow");
    }
    private static bool ValidRouletteKey(string key)=>!string.IsNullOrWhiteSpace(key) && key.Length<=128
        && key.All(c=>char.IsLetterOrDigit(c)||c is '-' or '_' or '.');
    private WindowOutcome EpicRoulette(Session s,string[] args,DateTimeOffset moment)
    {
        if(args.Length==2)
            return new(true,$"[史诗转盘] 消耗 {catalog.RouletteCostItem} × {catalog.RouletteCostCount}；已有增益 {s.RouletteBuffCharges()} 层；确认：!epic roulette spin 请求键");
        if(args.Length!=4 || args[1]!="roulette" || args[2]!="spin" || !ValidRouletteKey(args[3]))
            return new(false,"史诗转盘操作无效");
        string requestKey=args[3];
        if(s.RouletteReceipt(requestKey) is { } replay)
            return new(true,replay.Message,false,requestKey,replay.RewardIndex);
        int totalWeight=checked((int)catalog.RouletteRewards.Sum(r=>(long)r.Weight));
        int index=RouletteIndex(RandomNumberGenerator.GetInt32(totalWeight),catalog.RouletteRewards);
        var row=catalog.RouletteRewards.Single(r=>r.Index==index);
        var cost=Enumerable.Repeat(catalog.RouletteCostItem,checked((int)catalog.RouletteCostCount)).ToArray();
        if(!s.Consume(cost,options.ShopMaterialFirstSlot,options.ShopMaterialLastSlot))
            return new(false,"史诗转盘材料不足，未扣除");
        int buffCharges=row.Kind==1?checked((int)row.Count):0;
        string message;
        if(row.Kind==0)
        {
            if(!Deliver(s,$"epic-roulette:{requestKey}",row.Object,row.Count))return new(false,"史诗转盘奖励无法放入背包，未扣除");
            message=$"[史诗转盘] {row.Index} 获得物品 {row.Object} × {row.Count}";
        }
        else
        {
            if(!s.AddRouletteBuff(row.Object,row.Count))return new(false,"史诗转盘增益无法登记，未扣除");
            message=$"[史诗转盘] {row.Index} 获得增益 {row.Object} × {row.Count}，下次成功副本结算额外计入史诗进度";
        }
        if(!s.RecordRoulette(requestKey,row.Index,row.Kind,row.Object,row.Count,buffCharges,message,moment.ToUnixTimeSeconds()))
            throw new InvalidDataException("史诗转盘请求收据写入失败");
        return new(true,message,row.Kind==0,requestKey,row.Index);
    }
    private WindowOutcome EpicMission(Session s,string[] args,DateTimeOffset moment)
    {
        string day=EpicDay(moment);long now=moment.ToUnixTimeSeconds();
        // The current authenticated town session supplies the daily-connect fact.
        s.EpicLogin(day,now);
        string Scope(PvfWindowActivities.EpicMission m)=>m.ResetType==0?EpicEpoch+"/"+day:EpicEpoch;
        int Progress(PvfWindowActivities.EpicMission m)=>m.Type switch
        {
            "daily connect"=>s.EpicLoginDays(day),
            "acculate attendance"=>s.EpicLoginDays(null),
            // [SERVER_POLICY V5-EPIC-3] A roulette charge grants one additional
            // progress projection only when a committed local dungeon settlement exists.
            "dungeon clear"=>s.EpicCommittedClears(m.ResetType==0?day:null)+s.EpicBonusClears(m.ResetType==0?day:null),
            _=>throw new InvalidOperationException("Unsupported pinned epic mission")
        };
        if(args.Length==2 && args[1]=="missions")
            return new(true,"[史诗任务] 周期 "+day+" | "+string.Join(" | ",catalog.EpicMissions.Values.OrderBy(m=>m.Index).Select(m=>$"{m.Index} {Math.Min(Progress(m),m.Goal)}/{m.Goal} 已领 {(s.EpicMissionClaimed(m.Index,Scope(m))?1:0)}")));
        if(args.Length!=4 || args[1]!="mission" || args[2]!="claim" || !catalog.EpicMissions.TryGetValue(Number(args[3]),out var mission))
            return new(false,"史诗任务操作无效");
        if(Progress(mission)<mission.Goal)return new(false,"史诗任务进度未达成");
        if(!s.EpicMissionAward(mission.Index,Scope(mission),mission.Reward,mission.Count,now))return new(false,"史诗任务奖励已领取");
        if(!Deliver(s,$"epic-mission:{Scope(mission)}:{mission.Index}",mission.Reward,mission.Count))
            return new(false,"背包空间或奖励条件不满足，未领取");
        return new(true,$"[史诗任务] {mission.Index} 已领取 {mission.Reward} × {mission.Count}",true);
    }
}
