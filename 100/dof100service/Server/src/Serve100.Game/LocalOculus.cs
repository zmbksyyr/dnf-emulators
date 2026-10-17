using System.Collections.Immutable;
using System.Diagnostics;

namespace Serve100.Game;

public enum LocalOculusPhase { None, Recruiting, Starting, Running, Cleared, Failed }

/// <summary>The actual local party under this connection's serial owner. Channel
/// positions are projections and never replace the character's durable town.</summary>
public sealed record LocalOculusState(Guid Owner,long Epoch,ushort CharacterId,long SelectionGeneration,
    Guid PartyId,ushort PartyIndex,ushort Mode,LocalOculusPhase Phase,
    byte TitleStyleRaw,ImmutableArray<byte> TitleBytes,byte OptionsRaw,string SourceHash) : IModuleState
{
    public ImmutableArray<ushort> Members { get; init; }=[];
    public long ArmedAtTimestamp { get; init; }
    public static LocalOculusState Empty { get; }=new(Guid.Empty,0,0,0,Guid.Empty,0,0,
        LocalOculusPhase.None,0,[],0,string.Empty);
    public bool Current(LocalAccountSnapshot account,LocalChannelState? channel)=>Owner==account.OwnerGuid
        &&Epoch==account.Epoch&&CharacterId==account.Selected?.Id&&PartyId!=Guid.Empty
        &&channel is {Kind:LocalChannelKind.Oculus,Ready:true}
        &&SelectionGeneration==channel.SelectionGeneration&&Phase!=LocalOculusPhase.None;
}

public sealed record LocalOculusCreateCommand(ushort Mode,byte TitleStyleRaw,
    ImmutableArray<byte> TitleBytes,byte OptionsRaw,bool SupportedOptions) : SessionCommand;
public sealed record LocalOculusStartCommand : SessionCommand;
public sealed record LocalOculusFailCommand : SessionCommand;
public enum LocalOculusStatus { Created,CreateReplay,StartArmed,StartReplay,Failed,FailReplay,Rejected }
public sealed record LocalOculusOutcome(LocalOculusStatus Result,LocalAccountSnapshot Account,
    LocalOculusState? Party,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public LocalDungeonState? ResetSelector { get; init; }
    string IModuleOutcome.Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>!Apply||Party is not {} party?[]:
        ResetSelector is {} selector?[party,selector]:[party];
}

/// <summary>Native party creation and the pre-entry animation under the existing
/// serial owner. Arming does not consume entry limits or fatigue; those must be
/// committed together when a dungeon entry is admitted.</summary>
public sealed class LocalOculusExecutor(ILocalEntryStore store,ILocalOculusCatalog catalog,
    ICommandExecutor inner,bool enabled,Func<DateTimeOffset>? clock=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        // A special-channel projection must never open an ordinary selector at
        // the character's unrelated saved town. Native C15 acknowledges the
        // already prepared client selection; C16 owns the eventual durable entry.
        if(command is LocalDungeonSelectCommand or LocalDungeonEnterCommand
            &&context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus)
        {
            var state=context.Snapshot.Get<LocalAccountSnapshot>();
            if(state?.Selected is not {} selected||!LocalEntryRules.Owns(state,context.SessionId))throw new LocalEntryLeaseException();
            var durable=await store.ReadLocalEntryAsync(context.SessionId,state.Epoch,token);token.ThrowIfCancellationRequested();
            if(durable.Selected?.Id!=selected.Id||durable.Selected.Revision!=selected.Revision)throw new LocalEntryLeaseException();
            if(command is LocalDungeonSelectCommand select)return Select(select,context,state);
            return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,state,
                context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty,
                Reason:"Oculus requires its dedicated committed dungeon admission"));
        }
        if(command is not (LocalOculusCreateCommand or LocalOculusStartCommand or LocalOculusFailCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var channel=context.Snapshot.Get<LocalChannelState>();var party=context.Snapshot.Get<LocalOculusState>();
        CommandEffect Result(LocalOculusStatus result,LocalOculusState? next=null,bool apply=false,string? reason=null,LocalDungeonState? reset=null)
            =>new("LocalOculus",new LocalOculusOutcome(result,account,next??party,apply,reason){ResetSelector=reset});
        CommandEffect Reject(string reason)=>Result(LocalOculusStatus.Rejected,reason:reason);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var current=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
        token.ThrowIfCancellationRequested();
        if(current.Selected?.Id!=account.Selected?.Id||current.Selected?.Revision!=account.Selected?.Revision)
            throw new LocalEntryLeaseException();
        if(account.Selected is not {} character)return Reject("Oculus party requires a selected character");
        if(!enabled||account.Phase!=LocalEntryPhase.TownReady
            ||channel is not {Kind:LocalChannelKind.Oculus,Ready:true,Position:{}}
            ||!LocalOculusLobbyRules.Eligible(character)||character.Gameplay.Progression.Hp==0
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle} active
                &&!OwnsSelector(active,account,party,channel)
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account))
            return Reject("Oculus party requires the qualified current character in its ready channel lobby");
        bool owns=party?.Current(account,channel)==true;
        switch(command)
        {
            case LocalOculusCreateCommand create:
                var definition=catalog.Get(create.Mode);
                if(!create.SupportedOptions||create.Mode is not (0 or 2 or 6)||definition is null
                    ||definition.SourceCoinLimit is <1 or >byte.MaxValue
                    ||create.TitleBytes.IsDefault||create.TitleBytes.Length>128||(create.OptionsRaw&0xF8)!=0
                    ||definition.SourceHash.Length!=64||!definition.SourceHash.All(Uri.IsHexDigit))
                    return Reject("Unsupported Oculus creation options or unavailable prepared mode");
                if(!SameArea(channel.Position,LocalOculusLobbyRules.RecruitPoint(catalog)))
                    return Reject("Oculus parties can only be created at the prepared recruiting point");
                if(owns&&party!.Phase is not (LocalOculusPhase.Failed or LocalOculusPhase.Cleared))
                    return party.Mode==create.Mode&&party.TitleStyleRaw==create.TitleStyleRaw
                        &&party.OptionsRaw==create.OptionsRaw&&party.TitleBytes.AsSpan().SequenceEqual(create.TitleBytes.AsSpan())
                        &&party.SourceHash==definition.SourceHash
                        ?Result(LocalOculusStatus.CreateReplay):Reject("A different Oculus party is already active");
                // The index cannot alias a previous party during this connection,
                // even after a same-character selection generation has expired.
                bool priorIndex=party?.Owner==context.SessionId;
                if(priorIndex&&party!.PartyIndex==ushort.MaxValue)return Reject("Reconnect before creating another Oculus party");
                ushort index=priorIndex?checked((ushort)(party!.PartyIndex+1)):(ushort)1;
                return Result(LocalOculusStatus.Created,new(context.SessionId,account.Epoch,character.Id,
                    channel.SelectionGeneration,Guid.NewGuid(),index,create.Mode,LocalOculusPhase.Recruiting,
                    create.TitleStyleRaw,create.TitleBytes,create.OptionsRaw,definition.SourceHash){Members=[character.Id]},true);
            case LocalOculusStartCommand:
                if(!owns)return Reject("No current Oculus party");
                var mode=catalog.Get(party!.Mode);
                if(mode is null||mode.SourceHash!=party.SourceHash||!SameArea(channel.Position,LocalOculusLobbyRules.WaitingPoint(catalog,party.Mode)))
                    return Reject("Oculus start requires its unchanged prepared waiting area");
                if(party.Phase==LocalOculusPhase.Starting)return Result(LocalOculusStatus.StartReplay);
                if(party.Phase!=LocalOculusPhase.Recruiting||party.Members.IsDefaultOrEmpty
                    ||party.Members.Distinct().Count()!=party.Members.Length||!party.Members.Contains(character.Id)
                    ||party.Members.Length<mode.Rules.MinimumMembers)
                    return Reject("Oculus party does not have the resource-required real members");
                var progression=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,(clock??(()=>DateTimeOffset.UtcNow))());
                if(progression.Fatigue<mode.Rules.NeedFatigue)return Reject("Insufficient fatigue for Oculus entry");
                return Result(LocalOculusStatus.StartArmed,party with {Phase=LocalOculusPhase.Starting,
                    ArmedAtTimestamp=Stopwatch.GetTimestamp()},true);
            case LocalOculusFailCommand:
                if(!owns)return Reject("No current Oculus party");
                if(party!.Phase==LocalOculusPhase.Failed)return Result(LocalOculusStatus.FailReplay);
                if(party.Phase is not (LocalOculusPhase.Recruiting or LocalOculusPhase.Starting))
                    return Reject("An admitted Oculus run must be ended by its dungeon owner");
                return Result(LocalOculusStatus.Failed,party with {Phase=LocalOculusPhase.Failed,ArmedAtTimestamp=0},true,
                    reset:OwnsSelector(context.Snapshot.Get<LocalDungeonState>(),account,party,channel)?LocalDungeonState.Empty:null);
            default:throw new InvalidOperationException("Unregistered Oculus party command");
        }
    }
    private static bool SameArea(LocalTownPoint? actual,LocalTownPoint? expected)=>actual is {} a&&expected is {} b
        &&a.Town==b.Town&&a.Area==b.Area;
    private const int OculusSelectorGate=-63; // Internal owner tag; never a native gate/port.
    private static bool OwnsSelector(LocalDungeonState? run,LocalAccountSnapshot account,LocalOculusState? party,LocalChannelState? channel)
        =>party?.Current(account,channel)==true&&party.Phase==LocalOculusPhase.Starting
            &&run is {Phase:LocalDungeonPhase.Selecting,Gate:OculusSelectorGate}
            &&run.Current(account)&&run.RunId==party.PartyId;
    private CommandEffect Select(LocalDungeonSelectCommand command,CommandContext context,LocalAccountSnapshot account)
    {
        var channel=context.Snapshot.Get<LocalChannelState>();var party=context.Snapshot.Get<LocalOculusState>();
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        CommandEffect Reject()=>new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,run,
            Reason:"Oculus selector requires its current armed party and exact native mode dungeon"));
        if(!enabled||account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {} character
            ||!LocalOculusLobbyRules.Eligible(character)||character.Gameplay.Progression.Hp==0
            ||party?.Current(account,channel)!=true||party.Phase!=LocalOculusPhase.Starting
            ||!SameArea(channel!.Position,LocalOculusLobbyRules.WaitingPoint(catalog,party.Mode)))return Reject();
        var mode=catalog.Get(party.Mode);
        if(mode is null||mode.SourceHash!=party.SourceHash||command.Target!=mode.Dungeon.Id
            ||party.Members.IsDefaultOrEmpty||party.Members.Length<mode.Rules.MinimumMembers
            ||party.Members.Distinct().Count()!=party.Members.Length||!party.Members.Contains(character.Id))return Reject();
        if(run.Phase!=LocalDungeonPhase.Idle)
            return OwnsSelector(run,account,party,channel)&&run.Permissions.AsSpan().SequenceEqual(new[]{command.Target})
                ?new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.SelectorAcknowledged,account,run)):Reject();
        // The native025CEBB0 has already prepared its common selection object
        // and sendsC16 immediately. N27 here would reset that prepared scene.
        var grant=new LocalDungeonState(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Selecting,
            OculusSelectorGate,[mode.Dungeon.Id],mode.Dungeon){RunId=party.PartyId};
        return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.SelectorAcknowledged,account,grant,true));
    }
}
