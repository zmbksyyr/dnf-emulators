using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Serve100.Game;

/// <summary>一个模式的五张节点图：[0] 最终图螺旋王座，[1..4] 四个常规节点；另有隐藏图吉赛尔实验室（本版暂不替换）。</summary>
public sealed record LocalEvildomWarMode(ushort Mode,byte Capacity,byte MinimumLevel,ImmutableArray<LocalDungeonDefinition> Nodes,
    LocalDungeonDefinition Hidden);
public sealed record LocalEvildomWarRules(ImmutableDictionary<ushort,LocalEvildomWarMode> Modes)
{
    /// <summary>模式 → 该模式要抽的奖励组。空表示资源里没有奖励表。</summary>
    public ImmutableDictionary<ushort,ImmutableArray<ImmutableArray<LocalEvildomWarRewardRow>>> Rewards {get;init;}=
        ImmutableDictionary<ushort,ImmutableArray<ImmutableArray<LocalEvildomWarRewardRow>>>.Empty;
    // gate154 是频道62的入口，5428 是“魔界大战”次数统计的空壳地图。
    public const int Gate=154;
    public const uint CountDungeon=5428;
    public const int LimitSeconds=3000,CountdownSeconds=5;
    public LocalEvildomWarMode? Find(uint dungeon)=>Modes.Values.FirstOrDefault(m=>m.Nodes.Any(n=>n.Id==dungeon));
}

public enum LocalEvildomWarPhase { Recruiting,Countdown,Running,FinalCleared,MovieClosed,Rewarded,Failed }
// 节点类别与 N1659 一致：0 钥匙、1 封印、2 剑、3 盾、4 最终。钥匙和封印都清除后最终图才开放。
public sealed record LocalEvildomWarNode(uint Dungeon,byte Kind,bool Cleared=false);
public sealed record LocalEvildomWarState(Guid Owner,long Epoch,ushort CharacterId,long Generation,ushort Mode,
    LocalEvildomWarPhase Phase,ImmutableArray<LocalEvildomWarNode> Nodes) : IModuleState
{
    public Guid Challenge {get;init;}
    public long StartedAtUnixMilliseconds {get;init;}
    public Guid ActiveRun {get;init;}
    public uint ActiveDungeon {get;init;}
    public uint ClearMilliseconds {get;init;}
    public bool Current(LocalAccountSnapshot account,LocalChannelState? channel)=>Owner==account.OwnerGuid&&Epoch==account.Epoch
        &&CharacterId==account.Selected?.Id&&Generation==(channel?.SelectionGeneration??0);
    public bool FinalOpen=>Nodes.Where(n=>n.Kind is 0 or 1).All(n=>n.Cleared);
    public int RemainingSeconds(DateTimeOffset now)
    {
        if(Phase is LocalEvildomWarPhase.Recruiting)return 0;
        long start=StartedAtUnixMilliseconds+LocalEvildomWarRules.CountdownSeconds*1000L;
        if(Phase==LocalEvildomWarPhase.Countdown)
            return (int)Math.Clamp(Math.Ceiling((start-now.ToUnixTimeMilliseconds())/1000.0),0,LocalEvildomWarRules.CountdownSeconds);
        double left=LocalEvildomWarRules.LimitSeconds-(now.ToUnixTimeMilliseconds()-start)/1000.0;
        return (int)Math.Clamp(Math.Ceiling(left),0,LocalEvildomWarRules.LimitSeconds);
    }
    public bool Selectable(uint dungeon)=>Phase==LocalEvildomWarPhase.Running&&ActiveRun==Guid.Empty
        &&Nodes.SingleOrDefault(n=>n.Dungeon==dungeon) is {Cleared:false} node&&(node.Kind!=4||FinalOpen);
}

public sealed record LocalEvildomWarCreateCommand(ushort Mode,byte Capacity) : SessionCommand;
public sealed record LocalEvildomWarStartCommand : SessionCommand;
/// <summary>队员随队长开始：场次、节点和开始时间取自队长。Commit=false 只检查能否开始。</summary>
public sealed record LocalEvildomWarJoinCommand(LocalEvildomWarState Leader,bool Commit) : SessionCommand;
/// <summary>队员跟随队长进入节点图。</summary>
public sealed record LocalEvildomWarFollowCommand(LocalEvildomWarState Leader,LocalPartyEntry Party) : SessionCommand;
// 倒计时结束或任何协议点上的时间推进；只改阶段，不发放任何东西。
public sealed record LocalEvildomWarTickCommand : SessionCommand;
public sealed record LocalEvildomWarSelectCommand(uint Dungeon) : SessionCommand;
public sealed record LocalEvildomWarEnterCommand(uint Dungeon) : SessionCommand;
// 普通结算确认了当前节点的 Boss 后，按已提交的副本状态标记节点清除。
public sealed record LocalEvildomWarClearedCommand : SessionCommand;
public sealed record LocalEvildomWarMovieClosedCommand : SessionCommand;
public sealed record LocalEvildomWarRewardedCommand : SessionCommand;
public sealed record LocalEvildomWarCloseCommand : SessionCommand;

public sealed record LocalEvildomWarOutcome(LocalAccountSnapshot Account,string Status,LocalEvildomWarState? State,
    LocalDungeonOutcome? Entry=null,bool Remove=false) : IModuleOutcome
{
    public bool Accepted=>Status is not ("Rejected" or "Unavailable");
    public string? Reason {get;init;}
    public bool FinalCleared {get;init;}
    /// <summary>本场实际入包的奖励；入包失败时为空并带 Reason。</summary>
    public ImmutableArray<LocalEvildomWarGrant> Rewards {get;init;}=[];
    public LocalAssetsSnapshot? Assets {get;init;}
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Accepted||State is null)return [];
            var changes=Entry is {Apply:true} entry?entry.StateChanges:[];
            if(Assets is {} assets)changes=changes.Add(Account).Add(assets);
            return changes.Add(State);
        }
    }
}

/// <summary>
/// 魔界大战会话状态。每个节点都是一次普通副本（沿用普通 C37/C45/C39/C117/C46/C72），
/// 这里只负责队伍、开始、节点选择/入场、节点清除记录，以及最终图结算时按 PVF 奖励表发一次奖励。不跨断线保存。
/// </summary>
public sealed class LocalEvildomWarExecutor(LocalEvildomWarRules? rules,ICommandExecutor inner,Func<DateTimeOffset>? clock=null,
    Func<uint>? random=null,ILocalAssetsStore? store=null,ILocalItemTemplates? templates=null) : ICommandExecutor
{
    private readonly Func<DateTimeOffset> _clock=clock??(()=>DateTimeOffset.UtcNow);
    private readonly Func<uint> _random=random??(()=>BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)));

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalEvildomWarCreateCommand or LocalEvildomWarStartCommand or LocalEvildomWarJoinCommand or LocalEvildomWarFollowCommand or LocalEvildomWarTickCommand
            or LocalEvildomWarSelectCommand or LocalEvildomWarEnterCommand or LocalEvildomWarClearedCommand
            or LocalEvildomWarMovieClosedCommand or LocalEvildomWarRewardedCommand or LocalEvildomWarCloseCommand))
            return await inner.ExecuteAsync(command,context,token);
        var snapshot=context.Snapshot;
        var account=snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var channel=snapshot.Get<LocalChannelState>();
        var state=snapshot.Get<LocalEvildomWarState>();
        var now=_clock();
        CommandEffect Done(string status,LocalEvildomWarState? next,LocalDungeonOutcome? entry=null,bool final=false)
            =>new("LocalEvildomWar",new LocalEvildomWarOutcome(account,status,next,entry){FinalCleared=final});
        CommandEffect Reject(string reason)=>new("LocalEvildomWar",new LocalEvildomWarOutcome(account,"Rejected",state){Reason=reason});
        if(rules is null||rules.Modes.IsEmpty)return new("LocalEvildomWar",new LocalEvildomWarOutcome(account,"Unavailable",state){Reason="Resources"});
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {} character||account.Phase!=LocalEntryPhase.TownReady)
            return Reject("Selection");
        var dungeon=snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        bool current=state is not null&&state.Current(account,channel);
        // 节点副本未清除就结束（撤退、放弃）时释放节点，可重新选图。
        if(current&&state!.ActiveRun!=Guid.Empty&&dungeon.RunId!=state.ActiveRun)
            state=state with {ActiveRun=Guid.Empty,ActiveDungeon=0};
        // 倒计时到点后再进入运行阶段；超时只结束挑战，不撤销已提交的副本结果。
        if(current&&state!.Phase==LocalEvildomWarPhase.Countdown&&state.RemainingSeconds(now)==0)
            state=state with {Phase=LocalEvildomWarPhase.Running};
        if(current&&state!.Phase==LocalEvildomWarPhase.Running&&state.RemainingSeconds(now)==0&&state.ActiveRun==Guid.Empty)
            state=state with {Phase=LocalEvildomWarPhase.Failed};
        switch(command)
        {
            case LocalEvildomWarCreateCommand create:
            {
                if(current&&state!.Phase is LocalEvildomWarPhase.Countdown or LocalEvildomWarPhase.Running
                    or LocalEvildomWarPhase.FinalCleared or LocalEvildomWarPhase.MovieClosed)
                    return Reject("ChallengeActive");
                if(!rules.Modes.TryGetValue(create.Mode,out var mode))return Reject("Mode");
                if(create.Capacity!=mode.Capacity)return Reject("Capacity");
                if(character.Level<mode.MinimumLevel||!character.Gameplay.Initialized)return Reject("Level");
                if(dungeon.Phase!=LocalDungeonPhase.Idle||channel is not {Kind:LocalChannelKind.Town})return Reject("Scene");
                var nodes=mode.Nodes.Select((d,i)=>new LocalEvildomWarNode(d.Id,i==0?(byte)4:(byte)(i-1))).ToImmutableArray();
                return Done("Created",new LocalEvildomWarState(account.OwnerGuid,account.Epoch,character.Id,
                    channel.SelectionGeneration,create.Mode,LocalEvildomWarPhase.Recruiting,nodes));
            }
            case LocalEvildomWarStartCommand:
            {
                if(!current)return Reject("NoParty");
                if(state!.Phase!=LocalEvildomWarPhase.Recruiting)
                    return state.Phase is LocalEvildomWarPhase.Countdown or LocalEvildomWarPhase.Running?Done("StartReplay",state):Reject("Phase");
                if(dungeon.Phase!=LocalDungeonPhase.Idle||character.Gameplay.Progression.Hp==0)return Reject("Scene");
                // 本服规则：四个常规节点随机分配钥匙/封印/剑/盾，开局冻结。不声称复现成品服随机流。
                byte[] kinds=[0,1,2,3];uint seed=_random();
                for(int i=kinds.Length-1;i>0;i--)
                {
                    seed^=seed<<13;seed^=seed>>17;seed^=seed<<5;
                    int j=(int)(seed%(uint)(i+1));(kinds[i],kinds[j])=(kinds[j],kinds[i]);
                }
                int at=0;
                var nodes=state.Nodes.Select(n=>n.Kind==4?n with {Cleared=false}:new LocalEvildomWarNode(n.Dungeon,kinds[at++])).ToImmutableArray();
                return Done("Started",state with {Phase=LocalEvildomWarPhase.Countdown,Nodes=nodes,Challenge=Guid.NewGuid(),
                    StartedAtUnixMilliseconds=now.ToUnixTimeMilliseconds(),ActiveRun=Guid.Empty,ActiveDungeon=0,ClearMilliseconds=0});
            }
            case LocalEvildomWarJoinCommand join:
            {
                if(!rules.Modes.TryGetValue(join.Leader.Mode,out var mode))return Reject("Mode");
                if(character.Level<mode.MinimumLevel||!character.Gameplay.Initialized)return Reject("Level");
                if(current&&join.Commit&&state!.Challenge==join.Leader.Challenge)return Done("StartReplay",state);
                if(dungeon.Phase!=LocalDungeonPhase.Idle||channel is not {Kind:LocalChannelKind.Town}||character.Gameplay.Progression.Hp==0)return Reject("Scene");
                var joined=join.Leader with {Owner=account.OwnerGuid,Epoch=account.Epoch,CharacterId=character.Id,
                    Generation=channel.SelectionGeneration,ActiveRun=Guid.Empty,ActiveDungeon=0};
                return join.Commit?Done("Started",joined):Done("Ready",state??joined with {Phase=LocalEvildomWarPhase.Recruiting});
            }
            case LocalEvildomWarFollowCommand follow:
            {
                if(!current||state!.Challenge!=follow.Leader.Challenge||state.Challenge==Guid.Empty)return Reject("Challenge");
                if(dungeon.Phase!=LocalDungeonPhase.Idle||character.Gameplay.Progression.Hp==0||follow.Party.Leader.Definition is not {} map)return Reject("Scene");
                // 节点进度以队长为准：中途撤退过的队员不会卡在自己的旧进度上。
                state=state with {Nodes=follow.Leader.Nodes};
                return state.Selectable(map.Id)?Enter(state,map.Id,follow.Party):Reject("Node");
            }
            case LocalEvildomWarTickCommand:
                return current?Done("Ticked",state):Reject("NoParty");
            case LocalEvildomWarSelectCommand select:
                if(!current)return Reject("NoParty");
                if(dungeon.Phase!=LocalDungeonPhase.Idle||!state!.Selectable(select.Dungeon))return Reject("Node");
                return Done("Selected",state);
            case LocalEvildomWarEnterCommand enter:
            {
                if(!current)return Reject("NoParty");
                if(dungeon.Phase!=LocalDungeonPhase.Idle||!state!.Selectable(enter.Dungeon))return Reject("Node");
                if(character.Gameplay.Progression.Hp==0)return Reject("Dead");
                return Enter(state,enter.Dungeon,null);
            }
            case LocalEvildomWarClearedCommand:
            {
                if(!current||state!.ActiveRun==Guid.Empty)return Reject("NoActiveNode");
                if(dungeon.RunId!=state.ActiveRun||!dungeon.DungeonCleared||dungeon.Definition?.Id!=state.ActiveDungeon)
                    return Reject("NotCleared");
                var node=state.Nodes.Single(n=>n.Dungeon==state.ActiveDungeon);
                var nodes=state.Nodes.Replace(node,node with {Cleared=true});
                bool final=node.Kind==4;
                // 节点 run 仍留在原副本里，直到普通退出；这里只记录事实，下一步由 Host 退出或播动画。
                var next=state with {Nodes=nodes,ActiveRun=Guid.Empty,ActiveDungeon=0,
                    Phase=final?LocalEvildomWarPhase.FinalCleared:state.Phase,
                    ClearMilliseconds=final?(uint)Math.Clamp(now.ToUnixTimeMilliseconds()-state.StartedAtUnixMilliseconds
                        -LocalEvildomWarRules.CountdownSeconds*1000L,0,3600000):0};
                return Done("NodeCleared",next,final:final);
            }
            case LocalEvildomWarMovieClosedCommand:
                if(!current)return Reject("NoParty");
                if(state!.Phase==LocalEvildomWarPhase.MovieClosed)return Done("MovieReplay",state);
                return state.Phase==LocalEvildomWarPhase.FinalCleared?Done("MovieClosed",state with {Phase=LocalEvildomWarPhase.MovieClosed}):Reject("Phase");
            case LocalEvildomWarRewardedCommand:
                if(!current||state!.Phase!=LocalEvildomWarPhase.MovieClosed)return Reject("Phase");
                return await RewardAsync(account,character,state,snapshot.Get<LocalAssetsSnapshot>(),now,token);
            case LocalEvildomWarCloseCommand:
                if(!current)return Reject("NoParty");
                if(state!.Phase is LocalEvildomWarPhase.Running or LocalEvildomWarPhase.Countdown&&state.ActiveRun!=Guid.Empty)
                    return Reject("NodeActive");
                // 回到招募状态，保留模式；可再次开始。
                return Done("Closed",state with {Phase=LocalEvildomWarPhase.Recruiting,Nodes=state.Nodes.Select(n=>n with {Cleared=false}).ToImmutableArray(),
                    Challenge=Guid.Empty,StartedAtUnixMilliseconds=0,ActiveRun=Guid.Empty,ActiveDungeon=0,ClearMilliseconds=0});
        }
        return Reject("Command");

        CommandEffect Enter(LocalEvildomWarState before,uint target,LocalPartyEntry? party)
        {
            var definition=rules.Modes[before.Mode].Nodes.Single(n=>n.Id==target);
            uint seed=party is null?_random():0;
            var actors=(snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId)).Reserve(context.SessionId,definition);
            var run=new LocalDungeonState(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Loading,
                LocalEvildomWarRules.Gate,[],definition,seed)
            {
                RunId=Guid.NewGuid(),RequestedDungeon=definition.Id,Room=definition.Start,ActorFirst=actors.First,
                RewardLevel=character.Level,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                Visited=ImmutableHashSet.Create((definition.Start.X,definition.Start.Y))
            };
            if(party is not null)run=party.Share(run);
            var entry=new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,account,run,true){ActorSpace=party is null?actors.Next:null};
            return Done("Entered",before with {ActiveRun=run.RunId,ActiveDungeon=definition.Id},entry);
        }
    }

    private async ValueTask<CommandEffect> RewardAsync(LocalAccountSnapshot account,LocalCharacter character,LocalEvildomWarState state,
        LocalAssetsSnapshot? assets,DateTimeOffset now,CancellationToken token)
    {
        var next=state with {Phase=LocalEvildomWarPhase.Rewarded};
        // 发不进背包也要让结算走完，否则玩家卡在终图；原因交给 Host 提示。
        CommandEffect Empty(string? reason)=>new("LocalEvildomWar",new LocalEvildomWarOutcome(account,"Rewarded",next){Reason=reason});
        if(store is null||templates is null||rules!.Rewards.GetValueOrDefault(state.Mode) is not {IsDefaultOrEmpty:false} groups)return Empty(null);
        try
        {
            var rewards=LocalEvildomWarRewards.Roll(groups,_random);
            if(rewards.IsEmpty)return Empty(null);
            if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
            var planned=LocalEvildomWarRewards.Plan(account,assets,state.Challenge,rewards,templates,now);
            var nextCharacter=character with {Revision=checked(character.Revision+1)};
            var write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,planned);
                var success=new CommandEffect("LocalEvildomWar",new LocalEvildomWarOutcome(write.ProposedAccount,"Rewarded",next)
                    {Rewards=rewards,Assets=write.ProposedAssets});
                return new("LocalEvildomWar",Prepared:new LocalDungeonPreparedEffect(write,success,Empty("Persistence")));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException ex){return Empty(ex.Message);}
        catch(LocalEntryPersistenceException ex){return Empty(ex.Phase);}
    }
}
