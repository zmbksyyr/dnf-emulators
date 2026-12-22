using System.Collections.Immutable;
using System.Diagnostics;

namespace Serve100.Game;

// The key comes from the login hook, never from a client packet. Re-read it
// inside the new owner, including the admission and any subsequent credits.
public sealed record LocalSemiRaidReconnectCommand(LocalGmSelection Target,string Key):SessionCommand;
public sealed record LocalSemiRaidReconnectOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,
    IModuleState State):IModuleOutcome
{
    public string Status=>"Resumed";
    public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,State];
}

public sealed class LocalSemiRaidReconnectExecutor(ILocalAssetsStore store,LocalExileRules? exile,LocalEvildomWarRules? war,
    LocalBlackCrowRules? crow,ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalSemiRaidReconnectCommand request)return await inner.ExecuteAsync(command,context,token);
        var s=context.Snapshot;
        var denied=new CommandEffect("LocalSemiRaidReconnectRejected");
        if(!request.Target.Matches(context.SessionId,s)||s.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} c} a
            ||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0||s.Get<LocalTownRecovery>()?.Current(a)==true
            ||s.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Town} channel
            ||s.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||s.Get<LocalExileState>()?.Current(a,channel)==true||s.Get<LocalEvildomWarState>()?.Current(a,channel)==true
            ||s.Get<LocalBlackCrowState>()?.Current(a,channel)==true)return denied;
        try
        {
            var assets=await store.ReadAssetsAsync(a,token);
            var now=clock?.Invoke()??DateTimeOffset.UtcNow;
            if(LocalSemiRaidCheckpoint.Pending(a,assets,now).FirstOrDefault(t=>t.Key==request.Key) is not {} h
                ||h.Due<=now.ToUnixTimeMilliseconds()||LocalTownRules.Point(c)!=h.Waiting)return denied;
            long elapsed=now.ToUnixTimeMilliseconds()-h.Started;
            long generation=channel.SelectionGeneration;
            IModuleState? state=null;
            switch(h.Gate)
            {
                case LocalExileRules.Gate when h.Mode is 0 or 2 or 6&&exile?.Modes.GetValueOrDefault(h.Mode) is {} mode:
                {
                    var nodes=h.Exile;
                    if(c.Level<mode.MinimumLevel||nodes.IsDefault||nodes.Length!=5||nodes.Any(n=>n is null)||nodes[4].Cleared
                        ||!nodes.Select(n=>n.Dungeon).SequenceEqual(mode.Nodes.Select(d=>d.Id))
                        ||!nodes.Select(n=>n.Kind).SequenceEqual(LocalExileRules.Kinds)
                        ||!nodes.Take(3).Select(n=>n.Role).Order().SequenceEqual(new byte[]{0,1,2}))return denied;
                    var phase=elapsed<LocalExileRules.CountdownSeconds*1000?LocalExilePhase.Countdown:LocalExilePhase.Running;
                    var x=new LocalExileState(a.OwnerGuid,a.Epoch,c.Id,generation,h.Mode,phase,nodes)
                        {SoloAdmission=true,Challenge=h.Challenge,StartedAtUnixMilliseconds=h.Started,Rule=mode.Entry,Counts=LocalExileCounts.Read(assets,now)};
                    if(nodes.Any(n=>n.Cleared&&!x.Open(n))||x.RemainingSeconds(now)<=0)return denied;
                    state=x;
                    break;
                }
                case LocalEvildomWarRules.Gate when h.Mode is 0 or 1 or 2 or 6&&war?.Modes.GetValueOrDefault(h.Mode) is {} mode:
                {
                    var nodes=h.War;
                    if(c.Level<mode.MinimumLevel||nodes.IsDefault||nodes.Length!=5||nodes.Any(n=>n is null)
                        ||nodes[0] is not {Kind:4,Cleared:false}||nodes[0].Dungeon!=mode.Nodes[0].Id
                        ||!nodes.Skip(1).Select(n=>n.Kind).Order().SequenceEqual(new byte[]{0,1,2,3})
                        ||nodes.Count(n=>n.Dungeon==mode.Hidden.Id)>1
                        ||nodes.Where((n,i)=>n.Dungeon!=mode.Nodes[i].Id&&n.Dungeon!=mode.Hidden.Id).Any())return denied;
                    var phase=elapsed<LocalEvildomWarRules.CountdownSeconds*1000?LocalEvildomWarPhase.Countdown:LocalEvildomWarPhase.Running;
                    var w=new LocalEvildomWarState(a.OwnerGuid,a.Epoch,c.Id,generation,h.Mode,phase,nodes)
                        {SoloAdmission=true,Challenge=h.Challenge,StartedAtUnixMilliseconds=h.Started,Counts=LocalEvildomWarAdmission.Read(assets,now),
                         SwordRate=mode.SwordRate,ShieldRate=mode.ShieldRate};
                    if(w.RemainingSeconds(now)<=0)return denied;
                    state=w;
                    break;
                }
                case LocalBlackCrowRules.Gate when h.Mode is 0 or 2 or 5 or 6&&crow?.For(h.Mode) is {} mode&&h.Crow is {} b:
                {
                    if(elapsed>=LocalBlackCrowRules.LimitSeconds*1000||b.Maze<0||b.Maze>mode.Alternates.Length
                        ||b.CoinsUsed<0||b.SkillResets<0||b.NextGroundSlot<1||b.Visited.IsDefaultOrEmpty||b.Cleared.IsDefault
                        ||b.ApcUses is null||b.ApcUses.Values.Any(v=>v<0))return denied;
                    var rules=mode.Maze(b.Maze);
                    var map=rules.Dungeon;
                    var cells=map.Rooms.Select(r=>LocalCrowCheckpoint.Pack((r.X,r.Y))).ToHashSet();
                    if(!rules.FixApcs.Contains(b.FixApc)||!cells.IsSupersetOf(b.Visited)||!b.Visited.Contains(b.Position)
                        ||b.Cleared.Except(b.Visited).Any()||map.Rooms.FirstOrDefault(r=>r.MapId==b.MapId
                            &&(r.X,r.Y)==LocalCrowCheckpoint.Unpack(b.Position)) is not {} room)return denied;
                    var parked=new LocalDungeonState(a.OwnerGuid,a.Epoch,c.Id,LocalDungeonPhase.Ready,h.Gate,[],map,b.Seed)
                    {
                        RunId=Guid.NewGuid(),RequestedDungeon=map.Id,Room=room,RewardLevel=c.Level,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                        ClearedRooms=b.Cleared.Select(LocalCrowCheckpoint.Unpack).ToImmutableHashSet(),
                        Visited=b.Visited.Select(LocalCrowCheckpoint.Unpack).ToImmutableHashSet(),NextGroundSlot=b.NextGroundSlot
                    };
                    state=new LocalBlackCrowState(a.OwnerGuid,a.Epoch,c.Id,generation,LocalBlackCrowPhase.Running)
                    {
                        SoloAdmission=true,Mode=h.Mode,Challenge=h.Challenge,StartedAtUnixMilliseconds=h.Started,ActiveRun=parked.RunId,Parked=parked,
                        MazeIndex=b.Maze,FixApc=b.FixApc,ApcReadyUnixMs=b.ApcReadyUnixMs,ApcUses=b.ApcUses,
                        Leaves=b.Leaves,LeftAtUnixSeconds=b.LeftAtUnixSeconds,CoinsUsed=b.CoinsUsed,SkillResets=b.SkillResets,
                        Elites=h.Mode==LocalBlackCrowRules.SquadMode?await LocalBlackCrowEliteTeam.PrepareAsync(store,a,token):null
                    };
                    break;
                }
                default:return denied;
            }
            var next=LocalAssetMutations.PlanChange(a,assets,[],[],new(),new(h.ResumedKey,h.Key,"resumed"));
            var write=await store.PrepareGameplayChangeAsync(a,assets,c,next,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,a,assets,c,next);
                var success=new CommandEffect("LocalSemiRaidResumed",new LocalSemiRaidReconnectOutcome(write.ProposedAccount,write.ProposedAssets,state));
                return new("LocalSemiRaidReconnect",Prepared:new LocalDungeonPreparedEffect(write,success,denied));
            }
            catch{write.Dispose();throw;}
        }
        catch(Exception e) when(e is LocalEntryLeaseException or LocalEntryPersistenceException or InvalidDataException){return denied;}
    }
}
