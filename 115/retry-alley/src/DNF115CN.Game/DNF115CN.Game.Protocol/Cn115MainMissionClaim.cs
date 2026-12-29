#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115MainMissionService
{
    public Func<uint,uint,IReadOnlyList<MailAttachment>?>? RewardPlanner { get; set; }
    private static MainMissionRestRules RestRules(Cn115MissionTable daily)
    {
        int Read(string key)
        {
            var t=daily.RawNode?.Child(key)?.Tokens;
            if(t==null || t.Count!=1 || !t[0].IsInteger || t[0].Bits<=0)throw new InvalidDataException("Invalid mission rest count");
            return t[0].Bits;
        }
        return new(Read("max accumulated break count"),Read("using break count bonus"));
    }

    private static int[] CumulativeItems(Cn115MissionTable table,int cycle)
    {
        var reward=table.RawNode?.Child("accumulated point rewards")?.Child("reward");
        if(reward==null || reward.Tokens.Count!=1 || !reward.Tokens[0].IsInteger || reward.Tokens[0].Bits!=cycle)
            throw new InvalidDataException("Missing mission cumulative reward");
        var group=cycle==0?reward.Child("point group"):reward;
        if(cycle==0)
        {
            var threshold=group?.Child("accumulated point")?.Tokens;
            var level=reward.Child("appear condition")?.Child("level");
            if(threshold==null || threshold.Count!=1 || !threshold[0].IsInteger || threshold[0].Bits!=table.MaxPoint ||
               level==null || level.Tokens.Count!=2 || level.Values[0]!=">=" || !level.Tokens[1].IsInteger || level.Tokens[1].Bits!=table.JoinableLevel)
                throw new InvalidDataException("Unexpected daily cumulative gate");
        }
        var items=group?.Child("items")?.Tokens;
        if(items==null || items.Any(t=>!t.IsInteger))throw new InvalidDataException("Missing mission cumulative items");
        return items.Select(t=>t.Bits).ToArray();
    }

    public MainMissionClaimResult Claim(long account,long character,int cycle,int periodKey,int target,bool useRest,Action current)
    {
        var (daily,weekly)=catalog();var planner=RewardPlanner;
        if(cycle is <0 or >1 || daily?.Path!=PvfMainMissionCatalog.DailyPath || weekly?.Path!=PvfMainMissionCatalog.WeeklyPath || planner==null)
            throw new InvalidDataException("Pinned mission rewards are not available");
        var now=Now(account,character);var period=PeriodAt(now);var table=cycle==0?daily:weekly;
        if(periodKey!=(cycle==0?period.Day:period.Week))throw new InvalidDataException("Stale mission claim");
        var refresh=weekly.Missions.SingleOrDefault(m=>m.Index==70)?.RawNode?.Child("clear condition");
        if(refresh==null || refresh.Tokens.Count!=2 || refresh.Values[0]!="use refresh point" || !refresh.Tokens[1].IsInteger)
            throw new InvalidDataException("Missing weekly rest mission");
        MainMissionPayout Plan(int id,int multiplier,int bonusItem,int bonusQuantity)
        {
            var entry=id<0?null:table.Missions.SingleOrDefault(m=>m.Index==id)??throw new InvalidDataException("Unknown assigned mission");
            bool limit=entry?.Category=="Limit";var items=entry?.RewardItems??CumulativeItems(table,cycle);
            if(items.Length==0 || items.Length%2!=0 || items.Any(v=>v<=0) || (multiplier!=1 && (limit || id<0 || cycle!=0 || multiplier!=2)))
                throw new InvalidDataException("Invalid reward list or rest selection");
            var grants=new Dictionary<uint,uint>();
            void Add(int item,int quantity){uint key=checked((uint)item);grants[key]=checked(grants.GetValueOrDefault(key)+(uint)quantity);}
            for(int i=0;i<items.Length;i+=2)Add(items[i],checked(items[i+1]*multiplier));
            if(bonusItem!=0)
            {
                var schedule=LimitPreview(daily,period.Day);
                if(!limit || schedule==null || schedule.Item!=bonusItem || schedule.Quantity!=bonusQuantity)
                    throw new InvalidDataException("Saved daily bonus does not match the schedule");
                Add(bonusItem,bonusQuantity);
            }
            var attachments=new List<MailAttachment>();
            foreach(var (item,count) in grants)
            {
                var part=planner(item,count);
                if(part==null || part.Count==0 || part.Any(a=>a.Item!=item || a.Quantity==0) || part.Sum(a=>(long)a.Quantity)!=count)
                    throw new InvalidDataException("Could not prepare an exact mission reward");
                attachments.AddRange(part);
            }
            return new(entry==null?0:Points(entry),limit,attachments);
        }
        return store.Claim(account,character,period,cycle,target,useRest,now.ToUnixTimeSeconds(),Math.Max(daily.JoinableLevel,weekly.JoinableLevel),
            table.MaxPoint,RestRules(daily),refresh.Tokens[1].Bits,Plan,()=>{current();if(PeriodAt(Now(account,character))!=period)throw new InvalidDataException("Mission day changed during claim");});
    }
}
