using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalArcadeCreateCommand(byte Difficulty,bool Supported,ImmutableArray<byte> Body) : SessionCommand;
public sealed record LocalArcadeLeaveCommand(byte Seat,byte State) : SessionCommand;
public sealed record LocalArcadeRoundCommand(byte Phase,uint Opponent,byte TotalRounds,byte Round,uint Elapsed,
    byte Opaque,bool Won,ushort AttackMetric,uint Metric) : SessionCommand;
public enum LocalArcadeStatus { Created,CreateReplay,RoundStarted,RoundFinished,Completed,ReportReplay,Left,LeaveReplay,Rejected }
public sealed record LocalArcadeState(Guid Owner,long Epoch,ushort CharacterId,ushort RoomId,ushort Map,
    LocalArcadeDefinition Definition,ImmutableArray<byte> CreateBody,int CompletedRounds=0,
    LocalArcadeRoundCommand? Start=null,LocalArcadeRoundCommand? LastCompletion=null,bool Closed=false) : IModuleState
{
    public static LocalArcadeState Empty { get; }=new(Guid.Empty,0,0,0,0,new(0,0,0,ImmutableHashSet<uint>.Empty,string.Empty),[],Closed:true);
    public bool Finished=>Start is null && (CompletedRounds==Definition.Rounds || LastCompletion is {Won:false});
    public bool BelongsTo(LocalAccountSnapshot account)=>Owner==account.OwnerGuid && Epoch==account.Epoch && CharacterId==account.Selected?.Id;
}
public sealed record LocalArcadeOutcome(LocalArcadeStatus Result,LocalAccountSnapshot Account,LocalArcadeState? Run,
    bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public LocalArcadeState? ReplacedRoom { get; init; }
    string IModuleOutcome.Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply && Run is {} run?[run]:[];
}

/// <summary>One transient, reward-free Arcade run under the existing local owner.
/// Combat and APC actions use the explicitly enabled local client delegation policy.</summary>
public sealed class LocalArcadeExecutor(ILocalEntryStore store,ILocalArcadeCatalog catalog,ICommandExecutor inner,
    bool delegatedCombat) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalArcadeCreateCommand or LocalArcadeLeaveCommand or LocalArcadeRoundCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalArcadeState>();
        CommandEffect Result(LocalArcadeStatus result,LocalArcadeState? next=null,bool apply=false,string? reason=null,LocalArcadeState? replaced=null)=>
            new("LocalArcade",new LocalArcadeOutcome(result,account,next??run,apply,reason){ReplacedRoom=replaced});
        CommandEffect Reject(string reason)=>Result(LocalArcadeStatus.Rejected,reason:reason);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var current=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
        token.ThrowIfCancellationRequested();
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(!delegatedCombat || account.Selected is not {} character || account.Phase!=LocalEntryPhase.Selected
            || channel is not {Kind:LocalChannelKind.RankedDuel,Ready:true,Position:{Town:10,Area:4}}
            || character.Level<LocalDuelEntryRules.MinimumLevel
            || context.Snapshot.Get<LocalDungeonState>()?.Phase is not (null or LocalDungeonPhase.Idle))
            return Reject("Arcade requires the current local delegated-combat owner at the ranked Arcade entrance");
        if(current.Selected?.Id!=character.Id || current.Selected.Revision!=character.Revision)
            throw new LocalEntryLeaseException();
        bool ownsRun=run is not null && run.Owner==context.SessionId && run.Epoch==account.Epoch && run.CharacterId==character.Id;
        switch(command)
        {
            case LocalArcadeCreateCommand create:
                if(!create.Supported || create.Difficulty>2 || create.Body.IsDefault || create.Body.Length is <10 or >138)
                    return Reject("Unsupported Arcade creation options");
                if(ownsRun && !run!.Closed && !run.Finished)
                    return run.CreateBody.AsSpan().SequenceEqual(create.Body.AsSpan())
                        ?Result(LocalArcadeStatus.CreateReplay):Reject("An Arcade room is already active");
                var definition=catalog.Get(character,create.Difficulty);
                if(definition is null)return Reject("The selected Arcade definition is unavailable");
                if(ownsRun && run!.RoomId==ushort.MaxValue)return Reject("Reconnect before allocating another Arcade room");
                ushort roomId=ownsRun?checked((ushort)(run!.RoomId+1)):(ushort)1;
                // Resource-backed pub map; temporary room/map never replaces saved town.
                return Result(LocalArcadeStatus.Created,new(context.SessionId,account.Epoch,character.Id,roomId,50036,
                    definition,create.Body),true,replaced:ownsRun && !run!.Closed?run:null);
            case LocalArcadeLeaveCommand leave:
                if(!ownsRun || leave.Seat!=0 || leave.State!=254)return Reject("Invalid Arcade leave seat or state");
                if(run!.Closed)return Result(LocalArcadeStatus.LeaveReplay);
                return Result(LocalArcadeStatus.Left,run with {Closed=true,Start=null},true);
            case LocalArcadeRoundCommand report:
                if(!ownsRun || run!.Closed)return Reject("No active Arcade room");
                if(report.Phase>1 || report.Round==0 || report.TotalRounds!=run.Definition.Rounds
                    || report.Round>run.Definition.Rounds || !run.Definition.Opponents.Contains(report.Opponent))
                    return Reject("Arcade report does not match the admitted resource definition");
                if(report==run.Start || report==run.LastCompletion)return Result(LocalArcadeStatus.ReportReplay);
                if(report.Round!=run.CompletedRounds+1)return Reject("Arcade round is out of order");
                if(report.Phase==0)
                {
                    if(run.Start is not null || report.Won)return Reject("Invalid Arcade round start");
                    return Result(LocalArcadeStatus.RoundStarted,run with {Start=report},true);
                }
                if(run.Start is not {} started || started.Opponent!=report.Opponent || started.Round!=report.Round)
                    return Reject("Arcade completion has no matching start");
                int completed=run.CompletedRounds+(report.Won?1:0);
                var finished=run with {Start=null,LastCompletion=report,CompletedRounds=completed};
                return Result(completed==run.Definition.Rounds?LocalArcadeStatus.Completed:LocalArcadeStatus.RoundFinished,finished,true);
            default:throw new InvalidOperationException("Unregistered Arcade command");
        }
    }
}
