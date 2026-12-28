using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Serve100.Game;

/// <summary>一个模式的五张节点图，按资源顺序；类别固定为 0/0/0/1/2，[4] 是终图。CountDungeon 是 N537 次数组。</summary>
public sealed record LocalExileMode(ushort Mode,byte Capacity,byte MinimumLevel,uint CountDungeon,ImmutableArray<LocalDungeonDefinition> Nodes,
    LocalExileEntryRule Entry)
{
    /// <summary>资源读不出来时为 null，只影响发奖。</summary>
    public LocalExileRewards? Rewards {get;init;}
}
/// <summary>mtrangeofexile.cos 的 [play time]、[need fatigue]、[limit daily/weekly enter count]。</summary>
public sealed record LocalExileBuffRule(int PassivePercent,int ActivePercent,int MaxUses,int CooldownMs);
public sealed record LocalExileEntryRule(int LimitSeconds,ushort Fatigue,byte Daily,byte Weekly)
{
    public LocalExileBuffRule? Buff {get;init;}
}
public readonly record struct LocalExileCounts(byte DailyUsed,byte WeeklyUsed)
{
    private const string Prefix="exile-entry:";
    public byte BossUsed {get;init;}
    // 三个模式共用同一份次数（推断：普通与单人共用 N537 次数组，N1947 也不分模式）。日界 6 点、周界周四，与其它周常一致。
    public static LocalExileCounts Read(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        var period=LocalOculusEntryRules.Periods(now);
        string week=$"{Prefix}{period.Week}:",restored=$"{LocalExileTicketRules.Entry}{period.Week}:";
        var daily=new LocalReceiptCount($"{week}{period.Day}:",$"{restored}{period.Day}:");
        var weekly=new LocalReceiptCount(week,restored);
        var bosses=LocalExileRewardRules.Bosses(period.Week);
        foreach(string key in assets.Receipts.Keys)
        {
            daily.Observe(key);weekly.Observe(key);bosses.Observe(key);
        }
        return new(daily.Bounded(),weekly.Bounded()){BossUsed=bosses.Bounded()};
    }
    public static string Key(Guid challenge,DateTimeOffset now)
    {
        var period=LocalOculusEntryRules.Periods(now);
        return $"{Prefix}{period.Week}:{period.Day}:{challenge:N}";
    }
}
public sealed record LocalExileRules(ImmutableDictionary<ushort,LocalExileMode> Modes)
{
    /// <summary>次数追加券：物品 → 恢复哪一项。</summary>
    public ImmutableDictionary<uint,LocalExileTicketKind> Tickets {get;init;}=ImmutableDictionary<uint,LocalExileTicketKind>.Empty;
    // gate192 是流放频道（71 号，类型 72）的入口。
    public const int Gate=192;
    public const int CountdownSeconds=3;
    public static readonly ImmutableArray<byte> Kinds=[0,0,0,1,2];
}

public enum LocalExilePhase { Recruiting,Countdown,Running,FinalCleared,MovieClosed,Failed }
// 原生门控（sub_140AC24A0）：类别0且角色0清除后开放类别1；类别1清除后开放类别2终图。角色1/2是被动/主动增益图，可选。
public sealed record LocalExileNode(uint Dungeon,byte Kind,byte Role,bool Cleared=false);
public sealed record LocalExileState(Guid Owner,long Epoch,ushort CharacterId,long Generation,ushort Mode,
    LocalExilePhase Phase,ImmutableArray<LocalExileNode> Nodes) : IModuleState
{
    public Guid Challenge {get;init;}
    // Frozen when the entry is charged. A party that loses all other
    // members must not turn into an eligible solo disconnect.
    public bool SoloAdmission {get;init;}
    public required LocalExileEntryRule Rule {get;init;}
    public LocalExileCounts Counts {get;init;}
    // N1948 carries the native per-node flags. Never turn these into permanent
    // character stats, or grant the active effect simply for clearing the room.
    public bool PassiveUnlocked=>Nodes.Any(n=>n is {Kind:0,Role:1,Cleared:true});
    public bool ActiveUnlocked=>Nodes.Any(n=>n is {Kind:0,Role:2,Cleared:true});
    public long StartedAtUnixMilliseconds {get;init;}
    public Guid ActiveRun {get;init;}
    public uint ActiveDungeon {get;init;}
    public uint SelectedDungeon {get;init;}
    public bool SelectorPrepared {get;init;}
    // 从正式开打（倒计时结束）到终图清除的毫秒数，N1948 state3 带给结算界面。
    public int ClearMilliseconds {get;init;}
    // 终图奖励已处理（发放、次数用完或背包放不下都算），Rewards 是结算界面要展示的内容。
    public bool Rewarded {get;init;}
    public ImmutableArray<LocalExileGrant> Rewards {get;init;}=[];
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
        double left=Rule.LimitSeconds-(now.ToUnixTimeMilliseconds()-start)/1000.0;
        return (int)Math.Clamp(Math.Ceiling(left),0,Rule.LimitSeconds);
    }
    public bool Selectable(uint dungeon)=>Phase==LocalExilePhase.Running&&ActiveRun==Guid.Empty
        &&Nodes.SingleOrDefault(n=>n.Dungeon==dungeon) is {Cleared:false} node&&Open(node);
}

public sealed record LocalExileCreateCommand(ushort Mode,byte Capacity) : SessionCommand;
public sealed record LocalExileStartCommand(bool Solo=true) : SessionCommand;
/// <summary>队员随队长开始：场次、节点和开始时间取自队长，疲劳和次数仍按自己的角色扣。Commit=false 只检查能否开始。</summary>
public sealed record LocalExileJoinCommand(LocalExileState Leader,bool Commit) : SessionCommand;
/// <summary>队员跟随队长进入节点图。</summary>
public sealed record LocalExileFollowCommand(LocalExileState Leader,LocalPartyEntry Party) : SessionCommand;
public sealed record LocalExileTickCommand : SessionCommand
{
    public Guid Challenge {get;init;}
}
public sealed record LocalExileSelectCommand(uint Dungeon) : SessionCommand;
public sealed record LocalExileEnterCommand(uint Dungeon) : SessionCommand;
public sealed record LocalExileClearedCommand : SessionCommand;
public sealed record LocalExileMovieClosedCommand : SessionCommand;
/// <summary>终图翻牌前发放本周奖励。</summary>
public sealed record LocalExileRewardCommand : SessionCommand;
public sealed record LocalExileCloseCommand : SessionCommand;

public sealed record LocalExileOutcome(LocalAccountSnapshot Account,string Status,LocalExileState? State,LocalDungeonOutcome? Entry=null) : IModuleOutcome
{
    public bool Accepted=>Status is not ("Rejected" or "Unavailable");
    public string? Reason {get;init;}
    public bool FinalCleared {get;init;}
    public long MailId {get;init;}
    /// <summary>开始时扣了疲劳和次数、或发了终图奖励才有值，随新角色状态一起提交。</summary>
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
/// 流放者山脉会话状态。每个节点是一次普通副本，结算、翻牌、回等候区都沿用普通处理器；
/// 开始时一次扣除疲劳和次数；断线恢复由 LocalExileReconnectExecutor 单独检查。
/// </summary>
public sealed class LocalExileExecutor(LocalExileRules? rules,ICommandExecutor inner,Func<DateTimeOffset>? clock=null,
    Func<uint>? random=null,ILocalAssetsStore? store=null,ILocalItemTemplates? templates=null) : ICommandExecutor
{
    private readonly Func<DateTimeOffset> _clock=clock??(()=>DateTimeOffset.UtcNow);
    private readonly Func<uint> _random=random??(()=>BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)));

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalExileCreateCommand or LocalExileStartCommand or LocalExileJoinCommand or LocalExileFollowCommand or LocalExileTickCommand or LocalExileSelectCommand
            or LocalExileEnterCommand or LocalExileClearedCommand or LocalExileMovieClosedCommand or LocalExileRewardCommand or LocalExileCloseCommand))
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
        bool conflicting=snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||snapshot.Get<LocalEvildomWarState>() is {Phase:not (LocalEvildomWarPhase.Recruiting or LocalEvildomWarPhase.Failed)} war&&war.Current(account,channel)
            ||snapshot.Get<LocalBlackCrowState>() is {Active:true} crow&&crow.Current(account,channel);
        if(conflicting&&command is LocalExileCreateCommand or LocalExileStartCommand or LocalExileJoinCommand or LocalExileEnterCommand or LocalExileFollowCommand)
            return Reject("Scene");
        // 节点副本未清除就结束（撤退、放弃）时释放节点，可重新选图。
        if(current&&state!.ActiveRun!=Guid.Empty&&dungeon.RunId!=state.ActiveRun)
            state=state with {ActiveRun=Guid.Empty,ActiveDungeon=0};
        if(current&&state!.Phase==LocalExilePhase.Countdown&&state.RemainingSeconds(now)==0)
            state=state with {Phase=LocalExilePhase.Running};
        if(current&&state!.Phase==LocalExilePhase.Running&&state.RemainingSeconds(now)==0)
            state=state with {Phase=LocalExilePhase.Failed};
        switch(command)
        {
            case LocalExileCreateCommand create:
            {
                if(current&&state!.Phase is not (LocalExilePhase.Recruiting or LocalExilePhase.Failed))
                    return Reject("ChallengeActive");
                if(!rules.Modes.TryGetValue(create.Mode,out var mode))return Reject("Mode");
                if(create.Capacity!=mode.Capacity)return Reject("Capacity");
                if(character.Level<mode.MinimumLevel||!character.Gameplay.Initialized)return Reject("Level");
                if(dungeon.Phase!=LocalDungeonPhase.Idle||channel is not {Kind:LocalChannelKind.Town})return Reject("Scene");
                var nodes=mode.Nodes.Select((d,i)=>new LocalExileNode(d.Id,LocalExileRules.Kinds[i],0)).ToImmutableArray();
                var counts=store is null?default:LocalExileCounts.Read(await Assets(),now);
                return Done("Created",new LocalExileState(account.OwnerGuid,account.Epoch,character.Id,
                    channel.SelectionGeneration,create.Mode,LocalExilePhase.Recruiting,nodes){Rule=mode.Entry,Counts=counts});
            }
            case LocalExileStartCommand start:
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
                var started=state with {SoloAdmission=start.Solo,Phase=LocalExilePhase.Countdown,Nodes=nodes,Challenge=Guid.NewGuid(),ClearMilliseconds=0,Rewarded=false,Rewards=[],
                    StartedAtUnixMilliseconds=now.ToUnixTimeMilliseconds(),ActiveRun=Guid.Empty,ActiveDungeon=0};
                return store is null?Done("Started",started):await Admit(started);
            }
            case LocalExileJoinCommand join:
            {
                if(!rules.Modes.TryGetValue(join.Leader.Mode,out var mode))return Reject("Mode");
                if(join.Leader.Rule!=mode.Entry||!join.Leader.Nodes.Select(n=>n.Dungeon).SequenceEqual(mode.Nodes.Select(n=>n.Id)))
                    return Reject("Route");
                if(join.Commit&&(join.Leader.Challenge==Guid.Empty||join.Leader.Phase is not (LocalExilePhase.Countdown or LocalExilePhase.Running)
                    ||(join.Leader with {Phase=LocalExilePhase.Running}).RemainingSeconds(now)==0))return Reject("Challenge");
                if(character.Level<mode.MinimumLevel||!character.Gameplay.Initialized)return Reject("Level");
                if(current&&join.Commit&&state!.Challenge==join.Leader.Challenge)return Done("StartReplay",state);
                if(current&&state!.Phase is not (LocalExilePhase.Recruiting or LocalExilePhase.Failed))return Reject("ChallengeActive");
                if(dungeon.Phase!=LocalDungeonPhase.Idle||channel is not {Kind:LocalChannelKind.Town}||character.Gameplay.Progression.Hp==0)return Reject("Scene");
                var joined=join.Leader with {SoloAdmission=false,Owner=account.OwnerGuid,Epoch=account.Epoch,CharacterId=character.Id,
                    Generation=channel.SelectionGeneration,ActiveRun=Guid.Empty,ActiveDungeon=0,Rewarded=false,Rewards=[]};
                if(!join.Commit)
                    return (store is null?null:Refusal(await Assets(),joined,out _))is {} refusal?Reject(refusal):Done("Ready",state??joined with {Phase=LocalExilePhase.Recruiting});
                return store is null?Done("Started",joined):await Admit(joined);
            }
            case LocalExileTickCommand tick:
                if(tick.Challenge!=Guid.Empty&&tick.Challenge!=state?.Challenge)return Reject("StaleChallenge");
                return current?Done("Ticked",state):Reject("NoParty");
            case LocalExileSelectCommand select:
                if(!current)return Reject("NoParty");
                // C15(0) 从等候区打开选图，随后可先确认目标，也可直接 C16。
                // 选图状态由本场持有，不创建会阻塞节点入场的普通副本 Selecting。
                if(dungeon.Phase!=LocalDungeonPhase.Idle||!(select.Dungeon==0
                    ?state!.Nodes.Any(n=>state.Selectable(n.Dungeon)):state!.Selectable(select.Dungeon)))return Reject("Node");
                return Done(select.Dungeon!=0&&state.SelectorPrepared?"SelectionAcknowledged":"Selected",
                    state with {SelectedDungeon=select.Dungeon,SelectorPrepared=true});
            case LocalExileEnterCommand enter:
            {
                if(!current)return Reject("NoParty");
                if(dungeon.Phase!=LocalDungeonPhase.Idle||!state!.Selectable(enter.Dungeon))return Reject("Node");
                if(character.Gameplay.Progression.Hp==0)return Reject("Dead");
                return Enter(state,enter.Dungeon,null);
            }
            case LocalExileFollowCommand follow:
            {
                if(!current||state!.Challenge!=follow.Leader.Challenge||state.Challenge==Guid.Empty)return Reject("Challenge");
                if(dungeon.Phase!=LocalDungeonPhase.Idle||character.Gameplay.Progression.Hp==0||follow.Party.Leader.Definition is not {} map)return Reject("Scene");
                if(follow.Leader.Mode!=state.Mode||follow.Leader.Phase!=LocalExilePhase.Running||follow.Leader.ActiveDungeon!=map.Id
                    ||follow.Leader.ActiveRun!=follow.Party.Leader.RunId||follow.Party.Leader.Gate!=LocalExileRules.Gate)return Reject("Party");
                // 节点进度以队长为准：中途撤退过的队员不会卡在自己的旧进度上。
                state=state with {Nodes=follow.Leader.Nodes};
                return state.Selectable(map.Id)?Enter(state,map.Id,follow.Party):Reject("Node");
            }
            case LocalExileClearedCommand:
            {
                if(!current||state!.Phase!=LocalExilePhase.Running||state.ActiveRun==Guid.Empty)return Reject("NoActiveNode");
                if(dungeon.RunId!=state.ActiveRun||!dungeon.DungeonCleared||dungeon.Definition?.Id!=state.ActiveDungeon)
                    return Reject("NotCleared");
                var node=state.Nodes.Single(n=>n.Dungeon==state.ActiveDungeon);
                bool final=node.Kind==2;
                var next=state with {Nodes=state.Nodes.Replace(node,node with {Cleared=true}),ActiveRun=Guid.Empty,ActiveDungeon=0,
                    Phase=final?LocalExilePhase.FinalCleared:state.Phase,
                    ClearMilliseconds=final?(int)Math.Clamp(now.ToUnixTimeMilliseconds()-state.StartedAtUnixMilliseconds-LocalExileRules.CountdownSeconds*1000L,1,int.MaxValue):0};
                return Done("NodeCleared",next,final:final);
            }
            case LocalExileMovieClosedCommand:
                if(!current)return Reject("NoParty");
                if(state!.Phase==LocalExilePhase.MovieClosed)return Done("MovieReplay",state);
                return state.Phase==LocalExilePhase.FinalCleared?Done("MovieClosed",state with {Phase=LocalExilePhase.MovieClosed}):Reject("Phase");
            case LocalExileRewardCommand:
                if(!current)return Reject("NoParty");
                if(state!.Rewarded)return Done("RewardReplay",state);
                return state.Phase==LocalExilePhase.MovieClosed?await Reward(state):Reject("Phase");
            case LocalExileCloseCommand:
                if(!current)return Reject("NoParty");
                if(state!.ActiveRun!=Guid.Empty&&state.Phase is LocalExilePhase.Running)return Reject("NodeActive");
                if(dungeon.Phase!=LocalDungeonPhase.Idle)return Reject("Scene");
                // 成品服通关回城即解散队伍；失败后仍留在队伍里，可以重新开始。
                return Done("Closed",state with {Owner=state.Phase==LocalExilePhase.MovieClosed?Guid.Empty:state.Owner,Phase=LocalExilePhase.Recruiting,Nodes=state.Nodes.Select(n=>n with {Role=0,Cleared=false}).ToImmutableArray(),
                    Challenge=Guid.Empty,StartedAtUnixMilliseconds=0,ClearMilliseconds=0,ActiveRun=Guid.Empty,ActiveDungeon=0,
                    SelectedDungeon=0,SelectorPrepared=false,Rewarded=false,Rewards=[]});
        }
        return Reject("Command");

        CommandEffect Enter(LocalExileState before,uint target,LocalPartyEntry? party)
        {
            var definition=rules.Modes[before.Mode].Nodes.Single(n=>n.Id==target);
            uint seed=party is null?_random():0;
            var actors=(snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId)).Reserve(context.SessionId,definition);
            var run=new LocalDungeonState(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Loading,
                LocalExileRules.Gate,[],definition,seed)
            {
                RunId=Guid.NewGuid(),RequestedDungeon=definition.Id,Room=definition.Start,ActorFirst=actors.First,
                RewardLevel=character.Level,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                Visited=ImmutableHashSet.Create((definition.Start.X,definition.Start.Y))
            };
            if(party is not null)run=party.Share(run);
            // A direct C16 has not yet prepared the leader's loading scene via C15/N27.
            var entry=new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,account,run,true)
                {ActorSpace=party is null?actors.Next:null,PrepareSelector=party is null&&!before.SelectorPrepared};
            return Done("Entered",before with {ActiveRun=run.RunId,ActiveDungeon=definition.Id,SelectedDungeon=0,SelectorPrepared=false},entry);
        }
        string? Refusal(LocalAssetsSnapshot assets,LocalExileState candidate,out bool prepaid)
        {
            var rule=candidate.Rule;
            var counts=LocalExileCounts.Read(assets,now);
            bool unlimited=LocalPlayPolicy.Current.UnlimitedEntries;
            prepaid=false;
            if(!unlimited&&counts.DailyUsed>=rule.Daily)return "DailyLimit";
            if(!unlimited&&counts.WeeklyUsed>=rule.Weekly)return "WeeklyLimit";
            prepaid=candidate.SoloAdmission&&counts.DailyUsed==0
                &&LocalSemiRaidRetryCommand.Prepaid(assets,LocalExileRules.Gate,candidate.Mode,now);
            return !prepaid&&LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now).Fatigue<LocalPlayPolicy.Current.FatigueCost(rule.Fatigue)?"Fatigue":null;
        }
        async ValueTask<LocalAssetsSnapshot> Assets()
            =>snapshot.Get<LocalAssetsSnapshot>() is {} held&&held.Current(account)?held:await store!.ReadAssetsAsync(account,token);
        async ValueTask<CommandEffect> Reward(LocalExileState before)
        {
            // 发不进背包也要让结算走完，否则玩家卡在终图；次数不扣，原因交给 Host 提示。
            CommandEffect Empty(string? reason)=>new("LocalExile",new LocalExileOutcome(account,"Rewarded",before with {Rewarded=true}){Reason=reason});
            if(store is null||templates is null||rules.Modes.GetValueOrDefault(before.Mode)?.Rewards is not {} rewards)return Empty(null);
            try
            {
                var assets=await Assets();
                if(LocalExileRewardRules.PlanClear(rewards,account,assets,before.Challenge,templates,_random,now) is not {} plan)return Empty(null);
                var next=plan.Character;
                var write=await store.PrepareGameplayChangeAsync(account,assets,next,plan.Next,token);
                try
                {
                    if(plan.MailId==0)LocalPreparedGameplayProof.Validate(write,account,assets,next,plan.Next);
                    else LocalCommerceExecutor.ValidatePrepared(account,assets,next,
                        LocalBattlePassGameplayProgress.Normalize(write,account,assets,next,plan.Next),write.ProposedAccount,write.ProposedAssets);
                    var success=new CommandEffect("LocalExile",new LocalExileOutcome(write.ProposedAccount,"Rewarded",
                        before with {Rewarded=true,Rewards=plan.Cards}){Assets=write.ProposedAssets,MailId=plan.MailId});
                    return new("LocalExile",Prepared:new LocalDungeonPreparedEffect(write,success,Empty("Persistence")));
                }
                catch{write.Dispose();throw;}
            }
            catch(InvalidDataException ex){return Empty(ex.Message);}
            catch(LocalEntryPersistenceException ex){return Empty(ex.Phase);}
        }
        // 疲劳和次数同一个事务提交；任何一步失败都不开始，也不扣。
        async ValueTask<CommandEffect> Admit(LocalExileState started)
        {
            var assets=await Assets();
            if(Refusal(assets,started,out bool prepaid) is {} refusal)return Reject(refusal);
            var progress=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now);
            try
            {
                var charged=character with {Revision=checked(character.Revision+1),Gameplay=character.Gameplay with
                    {Progression=prepaid?progress:LocalProgressionRules.ChargeFatigue(progress,now,true,cost:started.Rule.Fatigue)}};
                var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
                    new(LocalExileCounts.Key(started.Challenge,now),$"mode={started.Mode}","admitted"),charged);
                var write=await store!.PrepareGameplayChangeAsync(account,assets,charged,planned,token);
                try
                {
                    LocalPreparedGameplayProof.Validate(write,account,assets,charged,planned);
                    var success=new CommandEffect("LocalExile",new LocalExileOutcome(write.ProposedAccount,"Started",
                        started with {Counts=LocalExileCounts.Read(write.ProposedAssets,now)}){Assets=write.ProposedAssets});
                    return new("LocalExile",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("Persistence")));
                }
                catch{write.Dispose();throw;}
            }
            catch(InvalidDataException ex){return Reject(ex.Message);}
            catch(LocalEntryPersistenceException ex){return Reject(ex.Phase);}
        }
    }
}
