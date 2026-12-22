namespace Serve100.Game;

// Server-side hand-off only. A client cannot select a challenge, a start time,
// a set of cleared nodes, or an already paid entry receipt.
public sealed record LocalExileReconnectCommand(LocalGmSelection Target,LocalExileState Previous,DateTimeOffset Disconnected)
    : SessionCommand
{
    public static readonly LocalTownPoint Waiting=new(93,2,700,260,5);
    public static bool CanReturn(LocalExileState state,DateTimeOffset disconnected,DateTimeOffset now)
    {
        if(state.Mode is not (2 or 6)||state.Challenge==Guid.Empty||state.Rewarded||state.ClearMilliseconds!=0
            ||state.Phase is not (LocalExilePhase.Countdown or LocalExilePhase.Running)
            ||state.StartedAtUnixMilliseconds<=0||state.StartedAtUnixMilliseconds>disconnected.ToUnixTimeMilliseconds()
            ||now<disconnected||now-disconnected>=TimeSpan.FromSeconds(300))return false;
        // Countdown.RemainingSeconds is the *countdown*, not the challenge deadline.
        return now.ToUnixTimeMilliseconds()-state.StartedAtUnixMilliseconds
            <(state.Rule.LimitSeconds+(long)LocalExileRules.CountdownSeconds)*1000;
    }
}

public sealed class LocalExileReconnectExecutor(LocalExileRules? rules,ILocalAssetsStore store,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalExileReconnectCommand reconnect)return await inner.ExecuteAsync(command,context,token);
        var snapshot=context.Snapshot;
        var account=snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var old=reconnect.Previous;
        CommandEffect Denied(string reason)=>new("LocalExileReconnect",new LocalExileOutcome(account,"Rejected",null){Reason=reason});
        if(!reconnect.Target.Matches(context.SessionId,snapshot)||account is not {Phase:LocalEntryPhase.TownReady,Selected:{} c}
            ||account.Epoch<=old.Epoch||old.Owner==context.SessionId||old.CharacterId!=c.Id||!c.Gameplay.Initialized
            ||c.Gameplay.Progression.Hp==0||LocalTownRules.Point(c)!=LocalExileReconnectCommand.Waiting
            ||snapshot.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Town} channel
            ||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||snapshot.Get<LocalExileState>()?.Current(account,channel)==true)return Denied("Selection");
        if(rules?.Modes.GetValueOrDefault(old.Mode) is not {Capacity:1} mode||mode.Entry!=old.Rule
            ||c.Level<mode.MinimumLevel||old.Nodes.Length!=5||old.Nodes[4].Cleared
            ||!old.Nodes.Select(n=>n.Dungeon).SequenceEqual(mode.Nodes.Select(d=>d.Id))
            ||!old.Nodes.Select(n=>n.Kind).SequenceEqual(LocalExileRules.Kinds)
            ||!old.Nodes.Take(3).Select(n=>n.Role).Order().SequenceEqual(new byte[]{0,1,2})
            ||old.Nodes.Any(n=>n.Cleared&&!old.Open(n)))return Denied("Mode");

        LocalAssetsSnapshot assets;
        try{assets=await store.ReadAssetsAsync(account,token);}
        catch(LocalEntryLeaseException){return Denied("Lease");}
        catch(LocalEntryPersistenceException){return Denied("Persistence");}
        var now=clock?.Invoke()??DateTimeOffset.UtcNow;
        if(!LocalExileReconnectCommand.CanReturn(old,reconnect.Disconnected,now))return Denied("Expired");
        var start=DateTimeOffset.FromUnixTimeMilliseconds(old.StartedAtUnixMilliseconds);
        var key=LocalExileCounts.Key(old.Challenge,start);
        // Accept a later entry-credit receipt from the separate ticket feature as a cancellation.
        const string restore="exile-entry-ticket:";
        if(!assets.Current(account)||!assets.Receipts.TryGetValue(key,out var entry)||entry.Key!=key||entry.Input!=$"mode={old.Mode}"
            ||entry.Result!="admitted"||entry.Revision<=0||entry.Revision>assets.Revision
            ||assets.Receipts.Any(p=>p.Value.Revision>entry.Revision
                &&(p.Key.StartsWith("exile-entry:",StringComparison.Ordinal)||p.Key.StartsWith(restore,StringComparison.Ordinal))
                ||p.Key.StartsWith("exile-card:",StringComparison.Ordinal)&&p.Key.EndsWith($":{old.Challenge:N}",StringComparison.Ordinal)))
            return Denied("Admission");
        // Keep the original real-time deadline, frozen roles, cleared nodes and
        // challenge identity. Neither the dungeon instance nor drops are replayed.
        var state=old with {Owner=context.SessionId,Epoch=account.Epoch,Generation=channel.SelectionGeneration,
            ActiveRun=Guid.Empty,ActiveDungeon=0,Counts=LocalExileCounts.Read(assets,now),
            Phase=old.Phase==LocalExilePhase.Countdown&&old.RemainingSeconds(now)>0?LocalExilePhase.Countdown:LocalExilePhase.Running};
        return new("LocalExileReconnect",new LocalExileOutcome(account,"Resumed",state){Assets=assets});
    }
}
