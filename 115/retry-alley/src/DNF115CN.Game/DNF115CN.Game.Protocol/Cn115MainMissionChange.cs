#nullable enable
using System;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115MainMissionService
{
    public MainMissionChangeResult Change(long account,long character,int cycle,int position,int mission,string key,Action check)
    {
        var (daily,weekly)=catalog();
        if(daily?.Path!=PvfMainMissionCatalog.DailyPath || weekly?.Path!=PvfMainMissionCatalog.WeeklyPath)
            throw new InvalidDataException("Pinned mission replacement catalog unavailable");
        if(cycle is <0 or >1 || position is <0 or >3)throw new ArgumentException("Invalid mission replacement position");
        var table=cycle==0?daily:weekly;var now=Now(account,character);var period=PeriodAt(now);
        var facts=Eligibility?.Invoke(account,character)??new(0,false);
        var categories=DailyCategories(daily);
        var fees=daily.RawNode?.Child("change mission gold")?.Tokens;
        if(fees==null || fees.Count==0 || fees.Count%2!=0 || fees.Any(t=>!t.IsInteger || t.Bits<=0))throw new InvalidDataException("Invalid mission replacement fee table");
        int Price(int paidChange)
        {
            // [SERVER_POLICY V5-MM-2] Highest authored threshold at or below the paid change number.
            // The pinned table charges 1000 at every threshold. Weekly changes use the same table.
            int value=fees[1].Bits,previous=0;
            for(int i=0;i<fees.Count;i+=2){int threshold=fees[i].Bits;if(threshold<=previous)throw new InvalidDataException("Unordered change fee table");previous=threshold;if(paidChange>=threshold)value=fees[i+1].Bits;}
            return value;
        }
        bool Eligible(int level,int previous,int target)
        {
            var old=table.Missions.SingleOrDefault(m=>m.Index==previous);
            var next=EligiblePool(table,level,facts).SingleOrDefault(m=>m.Index==target);
            // [SERVER_POLICY V5-MM-4] Only the two unreferenced, authored weekly alternatives
            // are manual choices. Never draw them automatically or override a Base replacement link.
            if (cycle==1 && next==null && target is 90 or 110 && level>=table.JoinableLevel &&
                !table.Missions.Any(m=>m.Type=="Base" && m.TypeTokens.Count>1 && m.TypeTokens[1].IsInteger && m.TypeTokens[1].Bits==target))
            {
                next=table.Missions.SingleOrDefault(m=>m.Index==target && m.Type=="Replacement" && Appears(m,level,facts));
                if(next!=null)_=Points(next);
            }
            if(old==null || next==null)return false;
            // [SERVER_POLICY V5-MM-2] Initial slots retain authored categories. Explicit changes
            // may select System tasks in any ordinary slot, making the authored System pool playable.
            return cycle==1 || next.Category==categories[position] || (position<3 && next.Category=="System");
        }
        return store.Change(account,character,period,now.ToUnixTimeMilliseconds(),Math.Max(daily.JoinableLevel,weekly.JoinableLevel),
            cycle,position,mission,key,table.FreeChangeCount,Price,Eligible,
            ()=>{check();if(PeriodAt(Now(account,character))!=period)throw new InvalidDataException("Mission change period changed");});
    }
}