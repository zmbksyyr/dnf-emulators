using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalPartyLeaveCommand(uint Raw) : SessionCommand;
public sealed record LocalPartyLeaveOutcome(bool Accepted,LocalAccountSnapshot Account,ushort? PartyIndex=null,
    LocalOculusState? Retired=null,LocalChannelState? Channel=null,string? Reason=null,
    LocalOrdinaryPartyState? Ordinary=null) : IModuleOutcome
{
    public string Status=>Accepted?"Left":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>!Accepted?[]:Ordinary is not null?[Ordinary]
        :Retired is null?[]:Channel is null?[Retired]:[Retired,Channel];
}

public static class LocalPartyLeave
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalEntryStore store,ILocalOculusCatalog? catalog,
        LocalPartyLeaveCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason)=>new("LocalPartyLeave",new LocalPartyLeaveOutcome(false,account,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var durable=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)
            throw new LocalEntryLeaseException();
        if(command.Raw!=0)return Reject("Unsupported party leave form");
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {} character
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account))
            return Reject("Leave requires a ready town without an active dungeon or recovery");
        if(channel is null||channel.Kind==LocalChannelKind.Town)
        {
            var ordinary=context.Snapshot.Get<LocalOrdinaryPartyState>();
            bool active=ordinary?.Current(account,channel)==true;
            return new("LocalPartyLeave",new LocalPartyLeaveOutcome(true,account,active?character.Id:null,
                Ordinary:active?ordinary! with {Active=false}:null));
        }
        if(LocalRaid.IsLobby(channel.Kind)&&channel.Ready&&channel.Position is {Area:0 or 1})
            return new("LocalPartyLeave",new LocalPartyLeaveOutcome(true,account));
        if(channel is not {Kind:LocalChannelKind.Oculus,Ready:true,Position:{}})
            return Reject("Party leave is unavailable in this channel");
        var party=context.Snapshot.Get<LocalOculusState>();
        bool identity=party is not null&&party.Owner==account.OwnerGuid&&party.Epoch==account.Epoch
            &&party.CharacterId==character.Id&&party.SelectionGeneration==channel.SelectionGeneration;
        if(!identity||party!.Phase==LocalOculusPhase.None)
            return new("LocalPartyLeave",new LocalPartyLeaveOutcome(true,account,identity&&party!.PartyIndex!=0?party.PartyIndex:null));
        if(!party.Current(account,channel)||party.Phase is LocalOculusPhase.Starting or LocalOculusPhase.Running
            ||!(party.Members is [var self]&&self==character.Id
                ||party is {Mode:0,Phase:LocalOculusPhase.Failed or LocalOculusPhase.Cleared,Members.Length:4}
                    &&party.Members.Distinct().Count()==4&&party.Members.Contains(character.Id)))
            return Reject("End the active Oculus challenge before leaving its party");
        var point=LocalOculusLobbyRules.RecruitPoint(catalog);
        if(point is null)return Reject("Oculus recruiting area is unavailable");
        // Keep the connection's party-index high water; a later create must
        // never inherit or alias the retired party, scene or admission.
        var retired=LocalOculusState.Empty with {Owner=party.Owner,Epoch=party.Epoch,CharacterId=party.CharacterId,
            SelectionGeneration=party.SelectionGeneration,PartyIndex=party.PartyIndex};
        var moved=channel.Position.Town==point.Town&&channel.Position.Area==point.Area?null
            :channel with {Position=point,LastTransition=null};
        return new("LocalPartyLeave",new LocalPartyLeaveOutcome(true,account,party.PartyIndex,retired,moved));
    }
}
