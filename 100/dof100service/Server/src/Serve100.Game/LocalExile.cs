using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Serve100.Game;

/// <summary>一个模式的五张节点图，按资源顺序；类别固定为 0/0/0/1/2，[4] 是终图。CountDungeon 是 N537 次数组。</summary>
public sealed record LocalExileMode(ushort Mode,byte Capacity,byte MinimumLevel,uint CountDungeon,ImmutableArray<LocalDungeonDefinition> Nodes);
public sealed record LocalExileRules(ImmutableDictionary<ushort,LocalExileMode> Modes)
{
    // gate192 是流放频道（71 号，类型 72）的入口。挑战总时长成品服来自模式资源，本服未找到对应资源，暂按 3000 秒。
    public const int Gate=192;
    public const int LimitSeconds=3000,CountdownSeconds=3;
    public static readonly ImmutableArray<byte> Kinds=[0,0,0,1,2];
}

public enum LocalExilePhase { Recruiting,Countdown,Running,FinalCleared,MovieClosed,Failed }
// 原生门控（sub_140AC24A0）：类别0且角色0清除后开放类别1；类别1清除后开放类别2终图。角色1/2是被动/主动增益图，可选。
public sealed record LocalExileNode(uint Dungeon,byte Kind,byte Role,bool Cleared=false);
public sealed record LocalExileState(Guid Owner,long Epoch,ushort CharacterId,long Generation,ushort Mode,
    LocalExilePhase Phase,ImmutableArray<LocalExileNode> Nodes) : IModuleState
{
    public Guid Challenge {get;init;}
    public long StartedAtUnixMilliseconds {get;init;}
    public Guid ActiveRun {get;init;}
    public uint ActiveDungeon {get;init;}
    public bool Current(LocalAccountSnapshot account,LocalChannelState? channel)=>Owner==account.OwnerGuid&&Epoch==account.Epoch
        &&CharacterId==account.Selected?.Id&&Generation==(channel?.SelectionGeneration??0);
    public bool Open(LocalExileNode node)=>node.Kind switch
    {
        0=>true,
        1=>Nodes.Any(n=>n.Kind==0&&n.Role==0&&n.Cleared),
        _=>Nodes.Any(n=>n.Kind==1&&n.Cleared)
    };
    public int RemainingSeconds(DateTimeOffset now)
    {
        if(Phase is LocalExilePhase.Recruiting)return 0;
        long start=StartedAtUnixMilliseconds+LocalExileRules.CountdownSeconds*1000L;
        if(Phase==LocalExilePhase.Countdown)
            return (int)Math.Clamp(Math.Ceiling((start-now.ToUnixTimeMilliseconds())/1000.0),0,LocalExileRules.CountdownSeconds);
        double left=LocalExileRules.LimitSeconds-(now.ToUnixTimeMilliseconds()-start)/1000.0;
        return (int)Math.Clamp(Math.Ceiling(left),0,LocalExileRules.LimitSeconds);
    }
    public bool Selectable(uint dungeon)=>Phase==LocalExilePhase.Running&&ActiveRun==Guid.Empty
        &&Nodes.SingleOrDefault(n=>n.Dungeon==dungeon) is {Cleared:false} node&&Open(node);
}

public sealed record LocalExileCreateCommand(ushort Mode,byte Capacity) : SessionCommand;
public sealed record LocalExileStartCommand : SessionCommand;
public sealed record LocalExileTickCommand : SessionCommand;
public sealed record LocalExileSelectCommand(uint Dungeon) : SessionCommand;
public sealed record LocalExileEnterCommand(uint Dungeon) : SessionCommand;
public sealed record LocalExileClearedCommand : SessionCommand;
public sealed record LocalExileMovieClosedCommand : SessionCommand;
public sealed record LocalExileCloseCommand : SessionCommand;

public sealed record LocalExileOutcome(LocalAccountSnapshot Account,string Status,LocalExileState? State,LocalDungeonOutcome? Entry=null) : IModuleOutcome
{
    public bool Accepted=>Status is not ("Rejected" or "Unavailable");
    public string? Reason {get;init;}
    public bool FinalCleared {get;init;}
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Accepted||State is null)return [];
            var changes=Entry is {Apply:true} entry?entry.StateChanges:[];
            return changes.Add(State);
        }
    }
}

/// <summary>
/// 流放者山脉会话状态。每个节点是一次普通副本，结算、翻牌、回等候区都沿用普通处理器；
/// 这里只负责队伍、开始、选图/入场门控和节点清除记录。不跨断线保存，不限次数，不发增益。
/// </summary>
public sealed class LocalExileExecutor(LocalExileRules? rules,ICommandExecutor inner,Func<DateTimeOffset>? clock=null,
    Func<uint>? random=null) : ICommandExecutor
{
    private readonly Func<DateTimeOffset> _clock=clock??(()=>DateTimeOffset.UtcNow);
    private readonly Func<uint> _random=random??(()=>BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)));

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalExileCreateCommand or LocalExileStartCommand or LocalExileTickCommand or LocalExileSelectCommand
            or LocalExileEnterCommand or LocalExileClearedCommand or LocalExileMovieClosedCommand or LocalExileCloseCommand))
            return await inner.ExecuteAsync(command,context,token);
        var snapshot=context.Snapshot;
        var account=snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var channel=snapshot.Get<LocalChannelState>();
        var state=snapshot.Get<LocalExileState>();
        var now=_clock();
        CommandEffect Done(string status,LocalExileState? next,LocalDungeonOutcome? entry=null,bool final=false)
            =>new("LocalExile",new LocalExileOutcome(account,status,next,entry){FinalCleared=final});
        CommandEffect Reject(string reason)=>new("LocalExile",new LocalExileOutcome(account,"Rejected",state){Reason=reason});
        if(rules is null||rules.Modes.IsEmpty)return new("LocalExile",new LocalExileOutcome(account,"Unavailable",state){Reason="Resources"});
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {} character||account.Phase!=LocalEntryPhase.TownReady)
            return Reject("Selection");
        var dungeon=snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        bool current=state is not null&&state.Current(account,channel);
        // 节点副本未清除就结束（撤退、放弃）时释放节点，可重新选图。
        if(current&&state!.ActiveRun!=Guid.Empty&&dungeon.RunId!=state.ActiveRun)
            state=state with {ActiveRun=Guid.Empty,ActiveDungeon=0};
        if(current&&state!.Phase==LocalExilePhase.Countdown&&state.RemainingSeconds(now)==0)
            state=state with {Phase=LocalExilePhase.Running};
        if(current&&state!.Phase==LocalExilePhase.Running&&state.RemainingSeconds(now)==0&&state.ActiveRun==Guid.Empty)
            state=state with {Phase=LocalExilePhase.Failed};
        switch(command)
        {
            case LocalExileCreateCommand create:
            {
                if(current&&state!.Phase is LocalExilePhase.Countdown or LocalExilePhase.Running or LocalExilePhase.FinalCleared)
                    return Reject("ChallengeActive");
                if(!rules.Modes.TryGetValue(create.Mode,out var mode))return Reject("Mode");
                if(create.Capacity!=mode.Capacity)return Reject("Capacity");
                if(character.Level<mode.MinimumLevel||!character.Gameplay.Initialized)return Reject("Level");
                if(dungeon.Phase!=LocalDungeonPhase.Idle||channel is not {Kind:LocalChannelKind.Town})return Reject("Scene");
                var nodes=mode.Nodes.Select((d,i)=>new LocalExileNode(d.Id,LocalExileRules.Kinds[i],0)).ToImmutableArray();
                return Done("Created",new LocalExileState(account.OwnerGuid,account.Epoch,character.Id,
                    channel.SelectionGeneration,create.Mode,LocalExilePhase.Recruiting,nodes));
            }
            case LocalExileStartCommand:
            {
                if(!current)return Reject("NoParty");
                if(state!.Phase!=LocalExilePhase.Recruiting)
                    return state.Phase is LocalExilePhase.Countdown or LocalExilePhase.Running?Done("StartReplay",state):Reject("Phase");
                if(dungeon.Phase!=LocalDungeonPhase.Idle||character.Gameplay.Progression.Hp==0)return Reject("Scene");
                // 本服规则：三张类别0图随机分配开门/被动/主动角色，开局冻结。不声称复现成品服随机流。
                byte[] roles=[0,1,2];uint seed=_random();
                for(int i=roles.Length-1;i>0;i--)
                {
                    seed^=seed<<13;seed^=seed>>17;seed^=seed<<5;
                    int j=(int)(seed%(uint)(i+1));(roles[i],roles[j])=(roles[j],roles[i]);
                }
                int at=0;
                var nodes=state.Nodes.Select(n=>n.Kind==0?n with {Role=roles[at++],Cleared=false}:n with {Role=0,Cleared=false}).ToImmutableArray();
                return Done("Started",state with {Phase=LocalExilePhase.Countdown,Nodes=nodes,Challenge=Guid.NewGuid(),
                    StartedAtUnixMilliseconds=now.ToUnixTimeMilliseconds(),ActiveRun=Guid.Empty,ActiveDungeon=0});
            }
            case LocalExileTickCommand:
                return current?Done("Ticked",state):Reject("NoParty");
            case LocalExileSelectCommand select:
                if(!current)return Reject("NoParty");
                if(dungeon.Phase!=LocalDungeonPhase.Idle||!state!.Selectable(select.Dungeon))return Reject("Node");
                return Done("Selected",state);
            case LocalExileEnterCommand enter:
            {
                if(!current)return Reject("NoParty");
                if(dungeon.Phase!=LocalDungeonPhase.Idle||!state!.Selectable(enter.Dungeon))return Reject("Node");
                if(character.Gameplay.Progression.Hp==0)return Reject("Dead");
                var definition=rules.Modes[state.Mode].Nodes.Single(n=>n.Id==enter.Dungeon);
                uint seed=_random();
                var actors=(snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId)).Reserve(context.SessionId,definition);
                var run=new LocalDungeonState(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Loading,
                    LocalExileRules.Gate,[],definition,seed)
                {
                    RunId=Guid.NewGuid(),RequestedDungeon=definition.Id,Room=definition.Start,ActorFirst=actors.First,
                    RewardLevel=character.Level,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                    Visited=ImmutableHashSet.Create((definition.Start.X,definition.Start.Y))
                };
                var entry=new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,account,run,true){ActorSpace=actors.Next};
                return Done("Entered",state with {ActiveRun=run.RunId,ActiveDungeon=definition.Id},entry);
            }
            case LocalExileClearedCommand:
            {
                if(!current||state!.ActiveRun==Guid.Empty)return Reject("NoActiveNode");
                if(dungeon.RunId!=state.ActiveRun||!dungeon.DungeonCleared||dungeon.Definition?.Id!=state.ActiveDungeon)
                    return Reject("NotCleared");
                var node=state.Nodes.Single(n=>n.Dungeon==state.ActiveDungeon);
                bool final=node.Kind==2;
                var next=state with {Nodes=state.Nodes.Replace(node,node with {Cleared=true}),ActiveRun=Guid.Empty,ActiveDungeon=0,
                    Phase=final?LocalExilePhase.FinalCleared:state.Phase};
                return Done("NodeCleared",next,final:final);
            }
            case LocalExileMovieClosedCommand:
                if(!current)return Reject("NoParty");
                if(state!.Phase==LocalExilePhase.MovieClosed)return Done("MovieReplay",state);
                return state.Phase==LocalExilePhase.FinalCleared?Done("MovieClosed",state with {Phase=LocalExilePhase.MovieClosed}):Reject("Phase");
            case LocalExileCloseCommand:
                if(!current)return Reject("NoParty");
                if(state!.ActiveRun!=Guid.Empty&&state.Phase is LocalExilePhase.Running)return Reject("NodeActive");
                if(dungeon.Phase!=LocalDungeonPhase.Idle)return Reject("Scene");
                return Done("Closed",state with {Phase=LocalExilePhase.Recruiting,Nodes=state.Nodes.Select(n=>n with {Role=0,Cleared=false}).ToImmutableArray(),
                    Challenge=Guid.Empty,StartedAtUnixMilliseconds=0,ActiveRun=Guid.Empty,ActiveDungeon=0});
        }
        return Reject("Command");
    }
}
