using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>半团本频道登录后进招募区。只由主机按频道号下发，客户端不能指定坐标。</summary>
public sealed record LocalSemiRaidLobbyCommand(LocalGmSelection Target,LocalTownPoint Point) : SessionCommand;

public sealed class LocalSemiRaidLobbyExecutor(ILocalEntryStore store,ILocalTownRoutes towns,ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalSemiRaidLobbyCommand lobby)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(LocalEntryStatus status)=>new("LocalEntry",new LocalEntryOutcome(status,account));
        if(!LocalEntryRules.Owns(account,context.SessionId)||account is not {Phase:LocalEntryPhase.TownReady,Selected:{} character}
            ||!lobby.Target.Matches(context.SessionId,context.Snapshot)||LocalTutorialRules.Pending(character)
            ||context.Snapshot.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Town}
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})return Result(LocalEntryStatus.InvalidPhase);
        if(!towns.AllowsPosition(character,lobby.Point))return Result(LocalEntryStatus.Invalid);
        if(LocalTownRules.Point(character)==lobby.Point)return Result(LocalEntryStatus.TownAreaReplay);
        var arrived=character with {Town=lobby.Point.Town,Area=lobby.Point.Area,X=lobby.Point.X,Y=lobby.Point.Y,
            Direction=lobby.Point.Direction,State=0,Revision=checked(character.Revision+1)};
        var next=account with {Selected=arrived,LastSceneTransition=null,
            Characters=account.Characters.Select(c=>c.Id==arrived.Id?arrived:c).ToImmutableArray()};
        try{return new("LocalEntry",Prepared:new Move(await store.PrepareSaveAsync(account,next,false,token),Result(LocalEntryStatus.PersistenceFailure)));}
        catch(LocalEntryPersistenceException){return Result(LocalEntryStatus.PersistenceFailure);}
    }
    private sealed class Move(IPreparedLocalEntryWrite write,CommandEffect failure) : IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.TownAreaChanged,
            write.Proposed with {LastSceneTransition=null},ApplyState:true));
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){return failure;}}
        public void Dispose()=>write.Dispose();
    }
}
