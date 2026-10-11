using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public enum LocalDungeonPhase { Idle, Selecting, Loading, Ready }
public sealed record LocalDungeonMonster(uint Code, byte Level, byte Type);
public sealed record LocalDungeonRoom(byte X, byte Y, uint MapId, ImmutableArray<LocalDungeonMonster> Monsters);
public sealed record LocalDungeonDefinition(uint Id, byte MinimumLevel, byte MazeIndex, byte BossX, byte BossY, LocalDungeonRoom Start);
public interface ILocalDungeonCatalog
{
    ImmutableArray<uint> Available(int gate, byte level);
    LocalDungeonDefinition? Get(int gate, uint id, byte level);
}
public sealed record LocalDungeonState(Guid Owner, long Epoch, ushort CharacterId, LocalDungeonPhase Phase,
    int Gate, ImmutableArray<uint> Permissions, LocalDungeonDefinition? Definition=null, uint Seed=0) : IModuleState
{
    public static LocalDungeonState Empty { get; } = new(Guid.Empty,0,0,LocalDungeonPhase.Idle,-1,[]);
    public bool Current(LocalAccountSnapshot account) => Owner == account.OwnerGuid && Epoch == account.Epoch
        && CharacterId == account.Selected?.Id && account.Phase == LocalEntryPhase.TownReady && Phase != LocalDungeonPhase.Idle;
}
public enum LocalDungeonStatus { SelectorOpened, EntryStarted, EntryReplay, Loaded, LoadReplay, Sync, Rejected }
public sealed record LocalDungeonOutcome(LocalDungeonStatus Result, LocalAccountSnapshot Account,
    LocalDungeonState Run, bool Apply=false, string? Reason=null) : IModuleOutcome
{
    public string Status => Result.ToString();
    public ImmutableArray<IModuleState> StateChanges => Apply ? [Run] : [];
}
public sealed record LocalDungeonSelectCommand(uint Target) : SessionCommand;
public sealed record LocalDungeonEnterCommand(uint Dungeon, bool NormalOptions, uint QuestHint) : SessionCommand;
public sealed record LocalDungeonLoadedCommand : SessionCommand;

/// <summary>Transient run owned by the existing serial session. Town is the durable reconnect point;
/// no inventory, fatigue, quest, combat or reward mutation is performed by entry.</summary>
public sealed class LocalDungeonExecutor(ILocalEntryStore store, ILocalTownRoutes towns,
    ILocalDungeonCatalog catalog, ICommandExecutor entry) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var run=context.Snapshot.Get<LocalDungeonState>() ?? LocalDungeonState.Empty;
        bool current=account is not null && run.Current(account);
        bool dungeonCommand=command is LocalDungeonSelectCommand or LocalDungeonEnterCommand or LocalDungeonLoadedCommand;
        bool loading=current && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready;
        if (!dungeonCommand && !(loading && command is LocalTownSyncCommand or LocalPositionCommand or LocalMotionCommand))
            return await entry.ExecuteAsync(command,context,token);
        if(account?.Selected is not { } character || !LocalEntryRules.Owns(account,context.SessionId))
            throw new LocalEntryLeaseException();
        // The shared account lease is checked even though this entry changes no durable asset.
        var durable=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
        token.ThrowIfCancellationRequested();
        if(durable.Selected?.Id != character.Id || durable.Selected.Revision != character.Revision)
            throw new LocalEntryLeaseException();
        CommandEffect Result(LocalDungeonStatus status, LocalDungeonState state, bool apply=false, string? reason=null)
            => new("LocalDungeon",new LocalDungeonOutcome(status,account,state,apply,reason));
        if(loading && command is LocalTownSyncCommand)return Result(LocalDungeonStatus.Sync,run);
        if(loading && command is LocalPositionCommand or LocalMotionCommand)
            return new("LocalDungeonMotion",new LocalEntryOutcome(LocalEntryStatus.DungeonMotionObserved,account));
        if(account.Phase != LocalEntryPhase.TownReady)return Result(LocalDungeonStatus.Rejected,run,reason:"Character is not ready in town");
        switch(command)
        {
            case LocalDungeonSelectCommand select:
                if(loading)return Result(LocalDungeonStatus.Rejected,run,reason:"A run is already active");
                int? gate=towns.DungeonGate(character.Town,character.Area);
                if(gate is null)return Result(LocalDungeonStatus.Rejected,run,reason:"Current area is not a supported dungeon gate");
                var permissions=catalog.Available(gate.Value,character.Level);
                if(select.Target!=0 && !permissions.Contains(select.Target))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Target is not permitted by this gate and level");
                return Result(LocalDungeonStatus.SelectorOpened,new(context.SessionId,account.Epoch,character.Id,
                    LocalDungeonPhase.Selecting,gate.Value,permissions),true);
            case LocalDungeonEnterCommand enter:
                if(!current || !enter.NormalOptions || !run.Permissions.Contains(enter.Dungeon))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Unsupported options or no current selector permission");
                if(loading)
                    return run.Phase==LocalDungeonPhase.Loading && run.Definition?.Id==enter.Dungeon
                        ? Result(LocalDungeonStatus.EntryReplay,run)
                        : Result(LocalDungeonStatus.Rejected,run,reason:"Conflicting entry during an active run");
                var definition=catalog.Get(run.Gate,enter.Dungeon,character.Level);
                if(definition is null)return Result(LocalDungeonStatus.Rejected,run,reason:"No ordinary PVF maze is available");
                // Quest hints are advisory. No quest state exists here, so only the ordinary
                // maze selected from server resources can be granted, never a quest maze.
                var started=run with {Phase=LocalDungeonPhase.Loading,Definition=definition,
                    Seed=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4))};
                return Result(LocalDungeonStatus.EntryStarted,started,true);
            case LocalDungeonLoadedCommand:
                if(!current || run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"No run is awaiting load completion");
                return run.Phase==LocalDungeonPhase.Ready ? Result(LocalDungeonStatus.LoadReplay,run)
                    : Result(LocalDungeonStatus.Loaded,run with {Phase=LocalDungeonPhase.Ready},true);
            default:throw new InvalidOperationException("Unexpected dungeon command");
        }
    }
}
