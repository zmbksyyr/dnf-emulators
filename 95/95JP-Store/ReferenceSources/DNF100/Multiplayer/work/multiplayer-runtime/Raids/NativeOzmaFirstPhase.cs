using System.Collections.Immutable;

namespace Dnf100.Multiplayer.Raids;

internal sealed record NativeOzmaClearEffects(RaidDungeonState State,int[] Opened,NativeOzmaRelief? Relief=null,
    NativeOzmaPhaseClear? Phase=null,(uint Symbol,uint Value)[]? Symbols=null,OzmaAreaBuffWindow? Buff=null);
internal sealed record OzmaAreaBuffWindow(OzmaAreaBuff Rule,DateTimeOffset Started,Guid Source);

internal sealed class NativeOzmaFirstPhase(NativeRaidEntryReceipt receipt,NativeOzmaBattleLedger ledger,OzmaRaidDefinition definition,
    ImmutableDictionary<(int Dungeon,int Maze),NativeRaidLayout> layouts)
{
    private sealed class ChaosArea(OzmaChaosRoute100 route)
    {
        internal readonly OzmaChaosRoute100 Route=route;
        internal Guid ApproachRun,SwitchRun,MainRun,ClearSource;
        internal bool SwitchHidden;
        internal bool Reserved=>SwitchRun!=Guid.Empty||ClearSource!=Guid.Empty;
    }

    private readonly HashSet<int> cleared=[];
    private readonly OzmaRaidPhase phase=definition.Phases[0];
    private readonly ChaosArea[] chaos=definition.ChaosRoutes.Select(route=>new ChaosArea(route)).ToArray();
    internal OzmaKhazanRules Khazan=>definition.Khazan;
    internal int RejoinSeconds=>definition.RejoinSeconds;
    internal NativeOzmaRelief? CurrentRelief=>Result is null?relief:null;
    internal OzmaSanityStart100 SanityStart=>definition.SanityStart;
    internal uint ChaosSymbol=>definition.ChaosSymbol;
    private NativeOzmaRelief? relief;
    private readonly Dictionary<int,OzmaAreaBuffWindow> areaBuffs=[];
    internal bool CurrentBuff(OzmaAreaBuffWindow window)=>Result is null&&areaBuffs.GetValueOrDefault(window.Rule.Dungeon)==window;
    internal NativeOzmaPhaseClear? Result {get;private set;}
    internal NativeOzmaFinalClear? FinalResult {get;private set;}
    internal bool SecondReady {get;private set;}
    internal DateTimeOffset? SecondStarted {get;private set;}
    internal OzmaRaidPhase Second=>definition.Phases[1];
    internal OzmaThrone100 Throne {get;}=new(definition.Throne);
    internal int PhaseBreakSeconds=>definition.PhaseBreakSeconds;
    internal int FirstMovieSeconds=>definition.FirstMovieSeconds;
    internal int FinalMovieSeconds=>definition.FinalMovieSeconds;

    internal bool SupportsRouteBoss(int dungeon)=>SecondStarted is null?
        phase.ClearPrerequisites.ContainsKey(dungeon)||definition.AreaBuffs.ContainsKey(dungeon)||dungeon==Khazan.ReliefDungeon||chaos.Any(area=>area.Route.Switch==dungeon):
        FinalResult is null&&(Second.CompletionDungeons.Contains(dungeon)||Throne.OwnsSupportDungeon(dungeon));
    internal bool CanDefeat(NativeOzmaBossRun run,DateTimeOffset now)=>run.Phase==1?
        run.Dungeon!=Khazan.BossDungeon||relief?.AllowsDefeat(now)==true:
        FinalResult is null&&(Throne.OwnsSupportDungeon(run.Dungeon)||Throne.CanDefeat(run));
    internal bool HasCurrentRelief(NativeOzmaRelief window)=>Result is null&&relief==window;
    internal bool ActiveAt(DateTimeOffset initial,DateTimeOffset now)=>SecondStarted is {} next?
        FinalResult is null&&now<next.AddSeconds(Second.Seconds):Result is null&&now<initial.AddSeconds(phase.Seconds);

    internal void PrepareSecondPhase()
    {
        if(Result is not null&&SecondStarted is null)SecondReady=true;
    }

    internal async Task<bool> StartSecondPhase(CancellationToken token)
    {
        if(!SecondReady||SecondStarted is not null)return false;
        SecondStarted=await ledger.StartSecondPhase(receipt.Instance,receipt.Battle.Id,token);
        return SecondStarted is not null;
    }

    internal bool TrySelect(int dungeon,out NativeRaidLayout? layout,out int squadLimit)
    {
        var row=(SecondStarted is null?phase:Second).Dungeons.SingleOrDefault(candidate=>candidate.Id==dungeon);
        squadLimit=row?.SquadLimit??0;
        bool open=row is not null&&(SecondStarted is not null?FinalResult is null&&(row.InitialState==RaidDungeonState.Open||Throne.SupportOpen(dungeon)):
            Result is null&&IsOpen(row)&&(dungeon!=Khazan.ReliefDungeon||relief is null||DateTimeOffset.UtcNow>=relief.ReopensAt)&&
            (!areaBuffs.TryGetValue(dungeon,out var buff)||DateTimeOffset.UtcNow>=buff.Started.AddSeconds(buff.Rule.Reopen.Seconds)));
        layout=open?layouts.GetValueOrDefault((dungeon,0)):null;
        return layout is not null;
    }

    internal async Task<NativeOzmaBossRun?> BindBoss(NativeRaidLayout layout,Guid source,NativeDungeonRoom entrance,
        NativeDungeonRoom boss,ushort[] squad,CancellationToken token,ushort[]? currentRoomActors=null)
    {
        if(!SupportsRouteBoss(layout.Dungeon))return null;
        var run=ledger.IdentifyLoadedBoss(receipt.Instance,receipt.Battle.Id,source,SecondStarted is null?(byte)1:(byte)2,
            layout.Dungeon,layout.Maze,entrance,boss,squad);
        return run is not null&&await ledger.BindLoadedBossRun(run,token,currentRoomActors)?run:null;
    }

    internal LateRaidBoardChanges100? EnterFirstRoute(int dungeon,Guid run)
    {
        var effects=new LateRaidBoardChanges100();
        if(SecondStarted is not null)return effects;
        if(!TrySelect(dungeon,out _,out _))return null;
        if(Area(dungeon) is not {} area)return effects;
        var before=AreaBoard(area);
        var route=area.Route;
        if(dungeon==route.Switch)
        {
            area.SwitchRun=run;
            effects.Symbols.AddRange([(route.Reserved,1),(route.Entered,1),(ChaosSymbol,ReservedCount())]);
        }
        else if(dungeon==route.Approach)
        {
            area.ApproachRun=run;
            if(!area.Reserved)area.SwitchHidden=true;
        }
        else
        {
            area.MainRun=run;
            area.SwitchHidden=true;
        }
        AppendAreaChanges(area,before,effects);
        return effects;
    }

    internal async Task<LateRaidBoardChanges100?> LeaveFirstRoute(int dungeon,Guid run,bool completed,CancellationToken token)
    {
        var effects=new LateRaidBoardChanges100();
        if(Result is not null||Area(dungeon) is not {} area)return effects;
        var before=AreaBoard(area);
        var route=area.Route;
        if(dungeon==route.Approach&&area.ApproachRun==run)
        {
            area.ApproachRun=Guid.Empty;
            if(!completed&&!area.Reserved)area.SwitchHidden=false;
        }
        else if(dungeon==route.Switch&&area.SwitchRun==run)
        {
            area.SwitchRun=Guid.Empty;
            if(!completed)effects.Symbols.AddRange([(route.Reserved,0),(route.Entered,0),(ChaosSymbol,ReservedCount())]);
        }
        else if(dungeon==route.Main&&area.MainRun==run)
        {
            if(!completed&&area.ClearSource!=Guid.Empty)
            {
                if(!await ledger.RevokeChaosSwitch(receipt.Instance,area.ClearSource,token))return null;
                area.ClearSource=Guid.Empty;
                area.SwitchHidden=false;
                effects.Symbols.AddRange([(route.Reserved,0),(route.Completed,0),(route.SwitchHealth,0),(ChaosSymbol,ReservedCount())]);
            }
            area.MainRun=Guid.Empty;
        }
        AppendAreaChanges(area,before,effects);
        return effects;
    }

    internal async Task<NativeOzmaClearEffects?> CommitClear(NativeOzmaBossRun run,Guid roomRun,CancellationToken token)
    {
        if(run.Phase!=1)return null;
        if(definition.AreaBuffs.TryGetValue(run.Dungeon,out var rule))
        {
            if(await ledger.ConfirmAreaBuff(run,rule,token) is not {} started)return null;
            var window=new OzmaAreaBuffWindow(rule,started,run.Source);
            areaBuffs[run.Dungeon]=window;
            (uint,uint)[] symbols=rule.SanityMaximum==0?[(rule.Symbol,1)]:[(rule.Symbol,1),(rule.ExpandedSymbol,1),(rule.MaximumSymbol,(uint)rule.SanityMaximum)];
            return new(RaidDungeonState.Close,[],Symbols:symbols,Buff:window);
        }
        if(Area(run.Dungeon) is {} chaosArea&&run.Dungeon==chaosArea.Route.Switch)
        {
            if(chaosArea.SwitchRun!=roomRun||!await ledger.ConfirmChaosSwitch(run,token))return null;
            chaosArea.ClearSource=run.Source;
            chaosArea.SwitchRun=Guid.Empty;
            int main=chaosArea.Route.Main;
            return new(RaidDungeonState.Clear,IsOpen(phase.Dungeons.Single(row=>row.Id==main))?[main]:[],
                Symbols:[(chaosArea.Route.Entered,0),(chaosArea.Route.Completed,1)]);
        }
        if(run.Dungeon==Khazan.ReliefDungeon)
        {
            var window=await ledger.ConfirmReliefClear(receipt.Instance,run.Source,run.BossMap,run.BossTargets,token);
            if(window is null)return null;
            relief=window;
            return new(RaidDungeonState.Close,[],Relief:window);
        }
        if(run.Dungeon==Khazan.BossDungeon)
        {
            var result=await ledger.ConfirmBossClear(receipt.Instance,run.Source,run.BossMap,run.BossTargets,token);
            if(result is null)return null;
            Result=result;
            return new(RaidDungeonState.Clear,[],Phase:result);
        }
        if(!await ledger.ConfirmRouteClear(receipt.Instance,run.Source,run.BossMap,run.BossTargets,token))return null;
        var before=phase.Dungeons.Where(IsOpen).Select(row=>row.Id).ToHashSet();
        cleared.Add(run.Dungeon);
        var opened=phase.Dungeons.Where(row=>IsOpen(row)&&!before.Contains(row.Id)).Select(row=>row.Id).ToArray();
        return new(RaidDungeonState.Clear,opened);
    }

    internal Task<bool> CommitSupport(NativeOzmaBossRun run,CancellationToken token)=>ledger.ConfirmSecondPhaseSupport(run,token);

    internal async Task<NativeOzmaFinalClear?> CommitFinal(NativeOzmaBossRun run,Guid[] thrones,CancellationToken token)
    {
        if(FinalResult is not null||run.Phase!=2||!Throne.CanDefeat(run))return null;
        FinalResult=await ledger.ConfirmFinalBossClear(run,thrones,token);
        return FinalResult;
    }

    internal Task<bool> Retire(NativeOzmaBossRun run,CancellationToken token)=>ledger.RetireBossRun(receipt.Instance,run.Source,token);

    private ChaosArea? Area(int dungeon)=>chaos.SingleOrDefault(area=>
        dungeon==area.Route.Approach||dungeon==area.Route.Switch||dungeon==area.Route.Main);
    private uint ReservedCount()=>(uint)chaos.Count(area=>area.Reserved);

    private bool IsOpen(OzmaRaidDungeon row)=>IsBaseOpen(row)&&
        (Area(row.Id) is not {} area||row.Id==area.Route.Approach||
         (row.Id==area.Route.Switch?!area.SwitchHidden&&!area.Reserved:area.SwitchRun==Guid.Empty));

    private (RaidDungeonState Switch,RaidDungeonState Main) AreaBoard(ChaosArea area)
    {
        var route=area.Route;
        var toggle=phase.Dungeons.Single(row=>row.Id==route.Switch);
        var main=phase.Dungeons.Single(row=>row.Id==route.Main);
        return (area.ClearSource!=Guid.Empty?RaidDungeonState.Clear:
                !area.SwitchHidden&&IsBaseOpen(toggle)?RaidDungeonState.Open:RaidDungeonState.Hide,
            cleared.Contains(main.Id)?RaidDungeonState.Clear:IsOpen(main)?RaidDungeonState.Open:RaidDungeonState.Hide);
    }

    private void AppendAreaChanges(ChaosArea area,(RaidDungeonState Switch,RaidDungeonState Main) before,LateRaidBoardChanges100 effects)
    {
        var after=AreaBoard(area);
        if(after.Switch!=before.Switch)effects.Board.Add((area.Route.Switch,after.Switch));
        if(after.Main!=before.Main)effects.Board.Add((area.Route.Main,after.Main));
    }

    private bool IsBaseOpen(OzmaRaidDungeon row)=>!cleared.Contains(row.Id)&&(row.InitialState==RaidDungeonState.Open||
        ClearedGate(phase.ClearPrerequisites,row.Id)||ClearedGate(phase.OpenAfterClears,row.Id));

    private bool ClearedGate(ImmutableDictionary<int,ImmutableArray<int>> gates,int dungeon)=>
        gates.TryGetValue(dungeon,out var required)&&!required.IsEmpty&&required.All(cleared.Contains);
}
