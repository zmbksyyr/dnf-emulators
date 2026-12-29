#nullable enable
using System;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115MainMissionService
{
    public void AttachActivityCompletion(Func<long,long,string,int,int,long,ActivityStateGrant?> builder)
        => store.AttachActivityCompletion(builder);

    public void AttachActivityCompletion(Func<long,long,string,int,int,long,ActivityStateGrant?> builder,
        Func<long,long,string,int,int,long,ActivityStateGrant?> pass)
        => store.AttachActivityCompletion(builder,pass);

    // Internal business hooks supply facts after their own validation. This is never a C2S progress setter.
    public MainMissionProgressResult Record(long account,long character,MainMissionSignal signal,Action ensureCurrent)
        =>RecordCore(account,character,signal,ensureCurrent,null);

    internal MainMissionProgressResult RecordWarp(long account,long character,string key,MainMissionWarp move,Action ensureCurrent)
        =>RecordCore(account,character,new MainMissionSignal(key,"use warp gate"),ensureCurrent,move);

    private MainMissionProgressResult RecordCore(long account,long character,MainMissionSignal signal,Action ensureCurrent,MainMissionWarp? move)
    {
        var (daily,weekly)=catalog();
        if(daily?.Path!=PvfMainMissionCatalog.DailyPath || weekly?.Path!=PvfMainMissionCatalog.WeeklyPath)
            throw new InvalidDataException("Pinned mission event catalog unavailable");
        var now=Now(account,character);var period=PeriodAt(now);
        var bonus=LimitPreview(daily,period.Day);
        var receipt=store.Record(account,character,period,now.ToUnixTimeMilliseconds(),Math.Max(daily.JoinableLevel,weekly.JoinableLevel),signal,
            (cycle,id,fact)=>Evaluate((cycle==0?daily:weekly).Missions.Single(m=>m.Index==id),fact),
            ()=>{ensureCurrent();if(PeriodAt(Now(account,character))!=period)throw new InvalidDataException("Mission period changed");},
            bonus==null?null:new MainMissionLimitEntitlement(bonus.Item,bonus.Quantity),move);
        StampTour?.Business(account,character,signal,ensureCurrent);
        IndependentWeekly?.Business(account,character,signal,ensureCurrent);
        return receipt;
    }

    public static MainMissionDelta Evaluate(Cn115MissionEntry mission,MainMissionSignal signal)
    {
        var conditions=mission.RawNode?.All("clear condition").ToArray();
        if(conditions==null || conditions.Length is <1 or >2)throw new InvalidDataException("Invalid authored mission bars");
        var goals=new int[conditions.Length];var increments=new int[conditions.Length];
        for(int i=0;i<conditions.Length;i++)
        {
            var condition=conditions[i];var t=condition.Tokens;
            if(t.Count<2 || !t[^1].IsInteger || t[^1].Bits<=0)throw new InvalidDataException("Invalid authored mission goal");
            goals[i]=t[^1].Bits;string kind=condition.Values[0];
            bool same=kind==signal.Kind;
            if(kind=="proper dungeon")same=signal.Kind=="dungeon clear" && signal.Proper;
            if(kind=="clear dungeon rank")
            {
                // [SERVER_POLICY V5-MM-5] The PVF grade ladder is descending. Daily 300 accepts
                // indices 0..3 (A and up). Unreported grades have no index.
                int index=signal.ClearGrade switch {99=>0,90=>1,80=>2,60=>3,50=>4,30=>5,20=>6,10=>7,_=>-1};
                same=signal.Kind=="dungeon clear" && index>=0 && t.Skip(3).Take(t.Count-4).Any(v=>v.IsInteger && v.Bits==index);
            }
            // [SERVER_POLICY V5-MM-6] Table 20 labels 003/004 distinguish bosses from ordinary
            // monsters. These mission selectors differ from the room's actor rank byte.
            if(kind=="kill proper monster")same=signal.Kind=="monster kill" && signal.Proper &&
                ((t[1].Bits==2 && signal.MonsterRank==3) || (t[1].Bits==0 && signal.MonsterRank==0));
            if(kind is "use skill" or "get item in dungeon")same=same && signal.Proper && signal.Dungeon!=0;
            if(kind=="dungeon")same=signal.Kind=="dungeon clear" && t.Skip(3).Take(t.Count-4).Any(v=>v.IsInteger && unchecked((uint)v.Bits)==signal.Dungeon);
            // [SERVER_POLICY V5-MM-1] Authored party conditions count validated clears with at least two participants.
            if(kind=="clear party")same=(signal.Kind is "dungeon clear" or "legion" or "raid") && signal.PartySize>=2;
            if(kind=="higher dungeon")same=signal.Kind=="dungeon clear" && signal.Higher;
            increments[i]=same?signal.Amount:0;
        }
        return new(increments[0],increments.Length==2?increments[1]:0,goals[0],goals.Length==2?goals[1]:0,mission.Category=="Limit");
    }
}