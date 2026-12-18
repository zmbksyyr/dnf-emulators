using System.Collections.Immutable;

namespace Dnf100.Multiplayer.Raids;

internal class SiroccoGateBattle100(SiroccoGatePlan100 plan)
{
    internal readonly record struct Defeat(int Dungeon,Guid Run,Guid Room,ushort Actor,Guid Reporter);
    internal enum DefeatResult { Rejected, Duplicate, Accepted, Reset, Complete }

    internal SiroccoGatePlan100 Plan {get;}=plan;
    internal ImmutableArray<(uint Symbol,uint Value)> Ranks {get;}=plan.AssignRanks();
    private readonly Dictionary<int,Guid> runs=[];
    private readonly List<Defeat> defeated=[];
    internal DateTimeOffset? Deadline {get;private set;}
    internal DateTimeOffset? AdvanceAt {get;private set;}
    internal bool Advanced {get;private set;}
    internal IReadOnlyList<Defeat> Defeats=>defeated;
    internal bool RevivalRaised {get;set;}

    internal bool IsGate(int dungeon)=>Plan.Doors.Any(door=>door.Dungeon==dungeon);

    internal bool Enter(int dungeon,Guid run,DateTimeOffset now,out bool startClock)
    {
        startClock=false;
        if(!IsGate(dungeon)||run==Guid.Empty||Advanced||AdvanceAt is not null||Deadline is {} end&&now>=end||!runs.TryAdd(dungeon,run))
            return false;
        startClock=Deadline is null;
        Deadline??=now.AddSeconds(Plan.ClearWindowSeconds);
        return true;
    }

    internal DefeatResult Observe(Defeat report,DateTimeOffset now)
    {
        if(report.Run==Guid.Empty||report.Room==Guid.Empty||report.Reporter==Guid.Empty||report.Actor is 0 or ushort.MaxValue||
           Advanced||Deadline is not {} end||runs.GetValueOrDefault(report.Dungeon)!=report.Run)
            return DefeatResult.Rejected;
        int index=defeated.FindIndex(row=>row.Dungeon==report.Dungeon);
        if(index>=0)
        {
            var accepted=defeated[index];
            return accepted.Room==report.Room&&accepted.Actor==report.Actor?DefeatResult.Duplicate:DefeatResult.Rejected;
        }
        if(now>=end||AdvanceAt is not null)return DefeatResult.Rejected;
        var gate=Plan.Doors.Single(door=>door.Dungeon==report.Dungeon);
        uint rank=Ranks.Single(row=>row.Symbol==gate.RankSymbol).Value;
        if(rank!=defeated.Count+1)
        {
            ResetDefeats();
            return DefeatResult.Reset;
        }
        defeated.Add(report);
        if(defeated.Count<Plan.Doors.Length)return DefeatResult.Accepted;
        AdvanceAt=now.AddSeconds(Plan.AdvanceDelaySeconds);
        return DefeatResult.Complete;
    }

    internal bool Leave(int dungeon,Guid run)
    {
        if(run==Guid.Empty||runs.GetValueOrDefault(dungeon)!=run)return false;
        runs.Remove(dungeon);
        bool reset=defeated.Any(row=>row.Run==run);
        if(reset)ResetDefeats();
        if(runs.Count==0)Deadline=null;
        return reset;
    }

    internal bool Expire(DateTimeOffset original,DateTimeOffset now)
    {
        if(Advanced||AdvanceAt is not null||Deadline!=original||now<original)return false;
        runs.Clear();
        Deadline=null;
        ResetDefeats();
        return true;
    }

    internal void ResetDefeats()
    {
        defeated.Clear();
        AdvanceAt=null;
    }

    internal bool Finish(DateTimeOffset scheduled,DateTimeOffset now)
    {
        if(Advanced||AdvanceAt!=scheduled||now<scheduled||defeated.Count!=Plan.Doors.Length)return false;
        Advanced=true;
        Deadline=null;
        AdvanceAt=null;
        runs.Clear();
        return true;
    }
}

internal sealed class SiroccoOpeningBattle100(SiroccoOpeningGates100 plan):SiroccoGateBattle100(plan)
{
    internal SiroccoIntelligenceBattle100 Intelligence {get;}=new(plan.Intelligence);
    internal SiroccoTrialsBattle100 Trials {get;}=new(plan.Trials);
}
