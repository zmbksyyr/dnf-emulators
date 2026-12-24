using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Serve100.Game;

/// <summary>[fix map apc enter rate] 的一行：召唤用 APC、权重、可用次数。</summary>
public sealed record LocalBlackCrowApc(uint Code,int Weight,int Uses,int CooldownMs=0);
/// <summary>黑鸦之境单人模式（模式 6，地下城 100002663）的资源规则，全部来自 PVF。</summary>
public sealed record LocalBlackCrowRules(LocalDungeonDefinition Dungeon,int CoinLimit,ImmutableHashSet<uint> DarkMaps,
    ImmutableHashSet<uint> Followers,uint SelectMap,uint SelectApc,uint FixMap,ImmutableArray<LocalBlackCrowApc> FixApcs)
{
    public const ushort SingleMode=6,PartyMode=0,GuideMode=2,SquadMode=5;
    public const uint DungeonId=100002663,PartyDungeonId=100000521,GuideDungeonId=100000526,SquadDungeonId=100000527;
    public ushort Mode {get;init;}=SingleMode;
    /// <summary>普通模式（四人队，模式 0）的规则；资源缺失时为空，只开放单人。</summary>
    public LocalBlackCrowRules? Party {get;init;}
    public LocalBlackCrowRules? Guide {get;init;}
    public LocalBlackCrowRules? Squad {get;init;}
    public bool Linear=>Mode is GuideMode or SquadMode;
    public ImmutableArray<LocalBlackCrowRules> Alternates {get;init;}=[];
    public LocalBlackCrowRules Maze(int index)=>index>0&&index<=Alternates.Length?Alternates[index-1]:this;
    public ImmutableArray<LocalExileRewards> Cards {get;init;}=[];
    public ImmutableHashSet<uint> Knights {get;init;}=[];
    public LocalBlackCrowRules? For(ushort mode)=>mode==Mode?this:mode switch
    {
        PartyMode=>Party,GuideMode=>Guide,SquadMode=>Squad,_=>null
    };
    // gate161 是城镇 85/2（73 号频道等候区）的地下城入口。
    public const int Gate=161;
    // [limit play time] 模式 0/6；离场等待和加载时间也计入。
    public const int LimitSeconds=1500;
    public LocalBlackCrowApc Pick(uint random)
    {
        int total=FixApcs.Sum(a=>a.Weight),at=(int)(random%(uint)total);
        foreach(var apc in FixApcs){if(at<apc.Weight)return apc;at-=apc.Weight;}
        return FixApcs[^1];
    }
}

public enum LocalBlackCrowPhase { Recruiting,Running,Cleared,MovieClosed,Settled }
public sealed record LocalBlackCrowApcRow(ushort Uid,uint Code,int Used,int Total);
/// <summary>N2002/N2005 随房间变化的部分，由当前（或停放）的副本状态推出，不另外记账。</summary>
public sealed record LocalBlackCrowBoard(int DarkKnights,int Followers,LocalBlackCrowApcRow? Current,ImmutableArray<LocalBlackCrowApcRow> Rescued);

public sealed record LocalBlackCrowState(Guid Owner,long Epoch,ushort CharacterId,long Generation,LocalBlackCrowPhase Phase) : IModuleState
{
    public ushort Mode {get;init;}=LocalBlackCrowRules.SingleMode;
    public long StartedAtUnixMilliseconds {get;init;}
    public Guid ActiveRun {get;init;}
    public LocalBlackCrowEliteTeam? Elites {get;init;}
    public Guid Challenge {get;init;}
    // Frozen when the entry is charged. A party that loses all other
    // members must not turn into an eligible solo disconnect.
    public bool SoloAdmission {get;init;}
    public int MazeIndex {get;init;}
    public long ApcReadyUnixMs {get;init;}
    public ImmutableArray<LocalExileGrant> Rewards {get;init;}=[];
    public bool Rewarded {get;init;}
    // 没打完就回等候区时停放的副本：再进从同一房间继续。
    public LocalDungeonState? Parked {get;init;}
    // 未通关回等候区的次数（含死亡回城）和最近一次的时刻，客户端据此算 [revival time] 等待。
    public byte Leaves {get;init;}
    public int LeftAtUnixSeconds {get;init;}
    public int CoinsUsed {get;init;}
    public int SkillResets {get;init;}
    public int ClearMilliseconds {get;init;}
    public LocalBlackCrowApc? FixApc {get;init;}
    // 本局每个 APC 已召唤的次数。
    public ImmutableDictionary<uint,int> ApcUses {get;init;}=ImmutableDictionary<uint,int>.Empty;
    public bool Active=>Phase!=LocalBlackCrowPhase.Recruiting;
    public bool Expired(DateTimeOffset now)=>Phase==LocalBlackCrowPhase.Running&&ElapsedSeconds(now)>=LocalBlackCrowRules.LimitSeconds;
    public LocalBlackCrowState Reset()=>new(Owner,Epoch,CharacterId,Generation,LocalBlackCrowPhase.Recruiting){Mode=Mode};
    public bool Current(LocalAccountSnapshot account,LocalChannelState? channel)=>Owner==account.OwnerGuid&&Epoch==account.Epoch
        &&CharacterId==account.Selected?.Id&&Generation==(channel?.SelectionGeneration??0);
    public int ElapsedSeconds(DateTimeOffset now)=>Phase switch
    {
        LocalBlackCrowPhase.Recruiting=>0,
        LocalBlackCrowPhase.Running=>(int)Math.Clamp((now.ToUnixTimeMilliseconds()-StartedAtUnixMilliseconds)/1000,0,int.MaxValue),
        _=>ClearMilliseconds/1000
    };

    public LocalBlackCrowBoard Board(LocalBlackCrowRules rules,LocalDungeonState? dungeon)
    {
        var run=dungeon is {Phase:not LocalDungeonPhase.Idle}&&dungeon.RunId==ActiveRun?dungeon:Parked;
        if(run?.Definition is not {} definition)return new(0,0,null,[]);
        var cleared=definition.Rooms.Where(r=>run.ClearedRooms.Contains((r.X,r.Y))).ToArray();
        // 客户端（sub_140874FE0/sub_1408795D0）按玩家场景编号存 APC，每人只持有一个，重复编号的行会被丢掉。
        // 选救援岔路时先救出珍娜，之后的固定 APC 分给下一位尚未持有 APC 的玩家。队员独立记自己的召唤次数。
        bool rescuedJenna=rules.SelectMap!=0&&cleared.Any(r=>r.MapId==rules.SelectMap);
        int slot=Mode==LocalBlackCrowRules.PartyMode?run.PartyActors.Count(a=>a<CharacterId):0;
        LocalBlackCrowApcRow Row(uint code,int total)=>new(CharacterId,code,Math.Min(total,ApcUses.GetValueOrDefault(code)),total);
        var held=rescuedJenna&&slot==0
            ?Row(rules.SelectApc,rules.FixApcs.FirstOrDefault(a=>a.Code==rules.SelectApc)?.Uses??1)
            :slot==(rescuedJenna?1:0)&&FixApc is {} fix&&cleared.Any(r=>r.MapId==rules.FixMap)?Row(fix.Code,fix.Uses):null;
        // 成品服只在本房间已清、还没结算时给当前可用 APC；换房、回等候区、翻牌后都是 0。
        bool usable=run.RunId==ActiveRun&&run.Phase==LocalDungeonPhase.Ready&&Parked is null
            &&Phase is LocalBlackCrowPhase.Running or LocalBlackCrowPhase.Cleared or LocalBlackCrowPhase.MovieClosed
            &&run.Room is {} room&&run.ClearedRooms.Contains((room.X,room.Y));
        return new(Math.Min(3,cleared.Count(r=>rules.DarkMaps.Contains(r.MapId)
                &&(rules.Knights.IsEmpty||r.Monsters.Any(m=>rules.Knights.Contains(m.Code))))),
            cleared.Sum(r=>r.Monsters.Count(m=>rules.Followers.Contains(m.Code))),
            // 客户端收到“当前项”会把剩余次数重置成总数，所以用过之后不能再带。
            usable&&held is {Used:0}?held:null,held is null?[]:[held]);
    }
}

public sealed record LocalBlackCrowCreateCommand(ushort Mode) : SessionCommand;
public sealed record LocalBlackCrowStartCommand(bool Solo=true) : SessionCommand;
/// <summary>队员跟随队长开局或再进：副本取自队长，复活币、技能重置和召唤次数是自己的。Party 为空时只检查能否跟随。</summary>
public sealed record LocalBlackCrowFollowCommand(LocalBlackCrowState Leader,LocalPartyEntry? Party) : SessionCommand;
public sealed record LocalBlackCrowSelectCommand : SessionCommand;
public sealed record LocalBlackCrowResumeCommand : SessionCommand;
public sealed record LocalBlackCrowClearedCommand : SessionCommand;
public sealed record LocalBlackCrowMovieClosedCommand : SessionCommand;
public sealed record LocalBlackCrowSettledCommand : SessionCommand;
public sealed record LocalBlackCrowResetSkillsCommand : SessionCommand;
public sealed record LocalBlackCrowUseApcCommand : SessionCommand;
public sealed record LocalBlackCrowCloseCommand : SessionCommand;
public sealed record LocalBlackCrowTimeoutCommand(Guid Run) : SessionCommand;
public sealed record LocalBlackCrowRewardCommand : SessionCommand;

public sealed record LocalBlackCrowOutcome(LocalAccountSnapshot Account,string Status,LocalBlackCrowState? State,LocalDungeonOutcome? Entry=null) : IModuleOutcome
{
    public bool Accepted=>Status is not ("Rejected" or "Unavailable");
    public string? Reason {get;init;}
    public LocalAssetsSnapshot? Assets {get;init;}
    public long MailId {get;init;}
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
/// 黑鸦之境单人挑战。一局是一次普通副本：开始直接建副本（成品服 C1851 之前没有 C15/C16），
/// 没打完回等候区时停放副本，再进回到同一房间。复活币、回城命令仍由原执行器提交，这里只在成功结果上附带进度。
/// </summary>
public sealed class LocalBlackCrowExecutor(LocalBlackCrowRules? catalog,ICommandExecutor inner,Func<DateTimeOffset>? clock=null,
    Func<uint>? random=null,ILocalAssetsStore? store=null,ILocalItemTemplates? templates=null) : ICommandExecutor
{
    private readonly Func<DateTimeOffset> _clock=clock??(()=>DateTimeOffset.UtcNow);
    private readonly Func<uint> _random=random??(()=>BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)));

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var snapshot=context.Snapshot;
        var account=snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var channel=snapshot.Get<LocalChannelState>();
        var state=snapshot.Get<LocalBlackCrowState>();
        var dungeon=snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        bool current=state is not null&&state.Current(account,channel);
        // 每个会话只处在一个模式里；下面的地图、APC 与复活币上限都按它的规则取。
        var rules=catalog?.For(command is LocalBlackCrowCreateCommand made?made.Mode:command is LocalBlackCrowFollowCommand led?led.Leader.Mode
            :current?state!.Mode:LocalBlackCrowRules.SingleMode);
        bool fighting=current&&state!.Phase==LocalBlackCrowPhase.Running&&dungeon.Phase!=LocalDungeonPhase.Idle&&dungeon.RunId==state.ActiveRun;
        var now=_clock();
        if(command is LocalBlackCrowTicketCommand voucher)
            return await LocalBlackCrowCounts.Use(voucher,context,store,now,token);
        if(command is LocalBlackCrowTimeoutCommand timeout)
        {
            if(!current||state!.ActiveRun!=timeout.Run||!state.Expired(now)||!LocalEntryRules.Owns(account,context.SessionId))
                return Reject("StaleTimeout");
            if(!fighting)return state.Parked is not null?Done("Expired",state.Reset()):Reject("NoRetainedRun");
            return Attach(await inner.ExecuteAsync(new LocalDungeonReturnCommand(),context,token),LocalRevivalStatus.Returned,state.Reset());
        }
        if(command is LocalCoinRevivalCommand&&fighting)
        {
            if(state!.Expired(now)||rules is not null&&state.CoinsUsed>=rules.CoinLimit)
                return new("LocalRevival",new LocalRevivalOutcome(LocalRevivalStatus.Rejected,account,snapshot.Get<LocalAssetsSnapshot>(),dungeon,
                    Reason:"Black Purgatory coin limit reached"));
            return Attach(await inner.ExecuteAsync(command,context,token),LocalRevivalStatus.Revived,
                state! with {CoinsUsed=state!.CoinsUsed+1});
        }
        if(command is LocalDungeonReturnCommand or LocalDeathExpiryCommand&&fighting)
            return Attach(await inner.ExecuteAsync(command,context,token),LocalRevivalStatus.Returned,
                state!.Expired(now)?state.Reset():state with {Parked=dungeon,Leaves=(byte)Math.Min(byte.MaxValue,state.Leaves+1),LeftAtUnixSeconds=(int)now.ToUnixTimeSeconds()});
        if(command is not (LocalBlackCrowCreateCommand or LocalBlackCrowStartCommand or LocalBlackCrowFollowCommand or LocalBlackCrowSelectCommand or LocalBlackCrowResumeCommand
            or LocalBlackCrowClearedCommand or LocalBlackCrowMovieClosedCommand or LocalBlackCrowSettledCommand or LocalBlackCrowRewardCommand
            or LocalBlackCrowResetSkillsCommand or LocalBlackCrowUseApcCommand or LocalBlackCrowCloseCommand))
            return await inner.ExecuteAsync(command,context,token);

        CommandEffect Done(string status,LocalBlackCrowState next,LocalDungeonOutcome? entry=null)=>new("LocalBlackCrow",new LocalBlackCrowOutcome(account,status,next,entry));
        CommandEffect Reject(string reason)=>new("LocalBlackCrow",new LocalBlackCrowOutcome(account,"Rejected",state){Reason=reason});
        if(catalog is null)return new("LocalBlackCrow",new LocalBlackCrowOutcome(account,"Unavailable",state){Reason="Resources"});
        if(rules is null)return Reject("Mode");
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {} character||account.Phase!=LocalEntryPhase.TownReady)
            return Reject("Selection");
        if(command is LocalBlackCrowCreateCommand or LocalBlackCrowStartCommand or LocalBlackCrowFollowCommand or LocalBlackCrowResumeCommand
            &&(snapshot.Get<LocalTownRecovery>()?.Current(account)==true
                ||snapshot.Get<LocalExileState>() is {Phase:not (LocalExilePhase.Recruiting or LocalExilePhase.Failed)} exile&&exile.Current(account,channel)
                ||snapshot.Get<LocalEvildomWarState>() is {Phase:not (LocalEvildomWarPhase.Recruiting or LocalEvildomWarPhase.Failed)} war&&war.Current(account,channel)))
            return Reject("Scene");
        bool idle=dungeon.Phase==LocalDungeonPhase.Idle;
        bool running=current&&state!.Phase==LocalBlackCrowPhase.Running&&!state.Expired(now);
        bool alive=fighting&&running&&dungeon.Phase==LocalDungeonPhase.Ready&&dungeon.Death is null&&character.Gameplay.Progression.Hp>0;
        switch(command)
        {
            case LocalBlackCrowCreateCommand create:
                // 客户端在队伍里不会再发建队，能发说明已经离队：放弃停放的那一局。战斗中由下面的场景检查拒绝。
                if(character.Level<100||!character.Gameplay.Initialized)return Reject("Level");
                if(!idle||channel is not {Kind:LocalChannelKind.Town})return Reject("Scene");
                return Done("Created",new(account.OwnerGuid,account.Epoch,character.Id,channel.SelectionGeneration,LocalBlackCrowPhase.Recruiting){Mode=create.Mode});
            case LocalBlackCrowStartCommand start:
            {
                if(!current)return Reject("NoParty");
                if(running)return Reject("ChallengeActive");
                if(!idle||character.Gameplay.Progression.Hp==0||snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return Reject("Scene");
                int maze=(int)(_random()%(rules.Alternates.Length+1u));
                rules=rules.Maze(maze);
                var definition=rules.Dungeon;
                var actors=(snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId)).Reserve(context.SessionId,definition);
                var run=new LocalDungeonState(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Loading,LocalBlackCrowRules.Gate,[],definition,_random())
                {
                    RunId=Guid.NewGuid(),RequestedDungeon=definition.Id,Room=definition.Start,ActorFirst=actors.First,
                    RewardLevel=character.Level,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                    Visited=ImmutableHashSet.Create((definition.Start.X,definition.Start.Y))
                };
                var next=new LocalBlackCrowState(state!.Owner,state.Epoch,state.CharacterId,state.Generation,LocalBlackCrowPhase.Running)
                    {SoloAdmission=start.Solo,Mode=state.Mode,MazeIndex=maze,StartedAtUnixMilliseconds=now.ToUnixTimeMilliseconds(),Challenge=run.RunId,ActiveRun=run.RunId,FixApc=rules.Pick(_random())};
                return await Admit(next,new(LocalDungeonStatus.EntryStarted,account,run,true){ActorSpace=actors.Next});
            }
            case LocalBlackCrowFollowCommand follow:
            {
                if(character.Level<100||!character.Gameplay.Initialized)return Reject("Level");
                if(!idle||channel is not {Kind:LocalChannelKind.Town}||character.Gameplay.Progression.Hp==0
                    ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return Reject("Scene");
                var lead=follow.Leader;
                if(lead.Expired(now)||lead.Mode!=LocalBlackCrowRules.PartyMode)return Reject("Party");
                // 同一局再进时保留自己已经用掉的次数。
                bool same=current&&state!.Phase==LocalBlackCrowPhase.Running&&state.Challenge==lead.Challenge&&state.Challenge!=Guid.Empty;
                var mine=same?state!:new LocalBlackCrowState(account.OwnerGuid,account.Epoch,character.Id,channel.SelectionGeneration,LocalBlackCrowPhase.Running)
                    {Mode=lead.Mode,Challenge=lead.Challenge,MazeIndex=lead.MazeIndex,StartedAtUnixMilliseconds=lead.StartedAtUnixMilliseconds,FixApc=lead.FixApc};
                if(follow.Party is not {Leader:{Definition:{} map,Room:{} room} source} party)
                {
                    if(!same&&store is not null&&LocalBlackCrowCounts.Read(await Assets(),now).Refusal is {} why)return Reject(why);
                    return Done("Ready",state??mine with {Phase=LocalBlackCrowPhase.Recruiting});
                }
                if(lead.Phase!=LocalBlackCrowPhase.Running||lead.ActiveRun!=source.RunId||map.Id!=rules.Dungeon.Id)return Reject("Party");
                bool resumed=!source.ClearedRooms.IsEmpty||room!=map.Start;
                var run=party.Share(new LocalDungeonState(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Loading,LocalBlackCrowRules.Gate,[],map,source.Seed)
                {
                    RunId=Guid.NewGuid(),RequestedDungeon=map.Id,Room=room,RewardLevel=character.Level,
                    StartedAtTimestamp=source.StartedAtTimestamp,ClearedRooms=source.ClearedRooms,Visited=source.Visited,NextGroundSlot=source.NextGroundSlot
                });
                var next=mine with {SoloAdmission=false,ActiveRun=run.RunId,Parked=null};
                var entry=new LocalDungeonOutcome(resumed?LocalDungeonStatus.EntryResumed:LocalDungeonStatus.EntryStarted,account,run,true);
                return same?Done("Resumed",next,entry):await Admit(next,entry);
            }
            case LocalBlackCrowSelectCommand:
                return running&&idle&&state is {Parked:not null}?Done("Selected",state):Reject("NoRetainedRun");
            case LocalBlackCrowResumeCommand:
            {
                if(!running||!idle||state is not {Parked:{Definition:{} definition} parked})return Reject("NoRetainedRun");
                if(character.Gameplay.Progression.Hp==0||snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return Reject("Scene");
                var actors=(snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId)).Reserve(context.SessionId,definition);
                var room=parked.Room??definition.Start;
                // 成品服 #2652 与 #3248 的 N29 完全相同：同一房间、同一批怪物编号整批重建，已清房间保留。
                // 死亡收据按副本编号存放，所以换一个新的副本编号，旧收据不会挡住重新击杀。
                var run=new LocalDungeonState(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Loading,LocalBlackCrowRules.Gate,[],definition,parked.Seed)
                {
                    RunId=Guid.NewGuid(),RequestedDungeon=definition.Id,Room=room,ActorFirst=actors.First,RewardLevel=parked.RewardLevel,
                    StartedAtTimestamp=parked.StartedAtTimestamp,ClearedRooms=parked.ClearedRooms,
                    Visited=parked.Visited.Add((room.X,room.Y)),NextGroundSlot=parked.NextGroundSlot
                };
                return Done("Resumed",state with {ActiveRun=run.RunId,Parked=null},
                    new(LocalDungeonStatus.EntryResumed,account,run,true){ActorSpace=actors.Next});
            }
            case LocalBlackCrowClearedCommand:
                if(!running||!fighting||!dungeon.DungeonCleared)return Reject("NotCleared");
                return Done("Cleared",state! with {Phase=LocalBlackCrowPhase.Cleared,
                    ClearMilliseconds=(int)Math.Clamp(now.ToUnixTimeMilliseconds()-state!.StartedAtUnixMilliseconds,1,int.MaxValue)});
            case LocalBlackCrowMovieClosedCommand:
                return current&&state!.Phase==LocalBlackCrowPhase.Cleared?Done("MovieClosed",state with {Phase=LocalBlackCrowPhase.MovieClosed}):Reject("Phase");
            case LocalBlackCrowSettledCommand:
                return current&&state!.Phase==LocalBlackCrowPhase.MovieClosed?Done("Settled",state with {Phase=LocalBlackCrowPhase.Settled}):Reject("Phase");
            case LocalBlackCrowRewardCommand:
                if(!current||state!.Phase!=LocalBlackCrowPhase.MovieClosed||!dungeon.DungeonCleared||dungeon.RunId!=state.ActiveRun
                    ||dungeon.Phase!=LocalDungeonPhase.Ready||dungeon.Gate!=LocalBlackCrowRules.Gate||dungeon.Definition?.Id!=rules.Dungeon.Id
                    ||snapshot.Get<LocalDungeonSettlementState>() is not {ResultSent:false} proof||!proof.Current(account,dungeon))
                    return Reject("Phase");
                if(state.Rewarded)return Done("Rewarded",state);
                return await Reward(state,rules.Maze(state.MazeIndex));
            case LocalBlackCrowResetSkillsCommand:
                // 成品服 20261222-002751 单人波西亚房：S1853 成功早于本房第一条 C39。
                // 普通队仍按参考服要求清房；PVF [reset skill cool time] 仅模式 0/6 各一次。
                if(!alive||rules.Linear||state!.SkillResets!=0||dungeon.Room is not {X:10,Y:1}
                    ||rules.Mode!=LocalBlackCrowRules.SingleMode&&!dungeon.ClearedRooms.Contains((10,1)))return Reject("NoReset");
                return Done("SkillsReset",state with {SkillResets=1});
            case LocalBlackCrowUseApcCommand:
                if(!alive)return Reject("NotRunning");
                rules=rules.Maze(state!.MazeIndex);
                if(state.Board(rules,dungeon).Rescued is not [{} apc]||apc.Used>=apc.Total)return Reject("NoApc");
                if(state.ApcReadyUnixMs>now.ToUnixTimeMilliseconds())return Reject("Cooldown");
                if(apc.Code==109070023&&!HasTarget(rules,dungeon))return Reject("NoTarget");
                int cooldown=rules.FixApcs.Single(a=>a.Code==apc.Code).CooldownMs;
                return Done("ApcUsed",state with {ApcUses=state.ApcUses.SetItem(apc.Code,apc.Used+1),ApcReadyUnixMs=now.ToUnixTimeMilliseconds()+cooldown});
            case LocalBlackCrowCloseCommand:
                if(!current||!idle||state!.Phase is not (LocalBlackCrowPhase.Cleared or LocalBlackCrowPhase.MovieClosed or LocalBlackCrowPhase.Settled))return Reject("Phase");
                return Done("Closed",state.Reset());
        }
        return Reject("Command");

        async ValueTask<LocalAssetsSnapshot> Assets()
            =>snapshot.Get<LocalAssetsSnapshot>() is {} held&&held.Current(account)?held:await store!.ReadAssetsAsync(account,token);

        async ValueTask<CommandEffect> Admit(LocalBlackCrowState started,LocalDungeonOutcome entry)
        {
            if(store is null)return Done("Started",started,entry);
            try
            {
                var assets=await Assets();
                if(LocalBlackCrowCounts.Read(assets,now).Refusal is {} refusal)return Reject(refusal);
                if(started.Mode==LocalBlackCrowRules.SquadMode)
                    started=started with {Elites=await LocalBlackCrowEliteTeam.PrepareAsync(store,account,token)};
                var next=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
                    new(LocalBlackCrowCounts.EntryKey(started.Challenge,now),$"mode={started.Mode}","admitted"));
                return await Write(assets,next,"Started",started,entry);
            }
            catch(InvalidDataException ex){return Reject(ex.Message);}
            catch(LocalEntryPersistenceException ex){return Reject(ex.Phase);}
        }

        async ValueTask<CommandEffect> Reward(LocalBlackCrowState before,LocalBlackCrowRules mode)
        {
            if(store is null)return Done("Rewarded",before with {Rewarded=true});
            if(templates is null||mode.Cards.Length!=5)return Reject("Resources");
            try
            {
                var assets=await Assets();
                int stage=mode.Linear?0:before.Board(mode,dungeon).DarkKnights;
                var reward=LocalBlackCrowCounts.PlanClear(mode.Cards[stage==3?4:stage],account,assets,before.Challenge,templates,_random,now);
                if(reward is null)return Done("Rewarded",before with {Rewarded=true});
                var plan=reward.Value;
                return await Write(assets,plan.Next,"Rewarded",before with {Rewarded=true,Rewards=plan.Grants},null,plan.Character,plan.MailId);
            }
            catch(InvalidDataException ex){return Reject(ex.Message);}
            catch(LocalEntryPersistenceException ex){return Reject(ex.Phase);}
        }

        async ValueTask<CommandEffect> Write(LocalAssetsSnapshot assets,LocalAssetsSnapshot next,string status,LocalBlackCrowState changed,
            LocalDungeonOutcome? entry,LocalCharacter? recipient=null,long mailId=0)
        {
            recipient??=character;
            var write=await store!.PrepareGameplayChangeAsync(account,assets,recipient,next,token);
            try
            {
                if(mailId==0)LocalPreparedGameplayProof.Validate(write,account,assets,recipient,next);
                else LocalCommerceExecutor.ValidatePrepared(account,assets,recipient,
                    LocalBattlePassGameplayProgress.Normalize(write,account,assets,recipient,next),write.ProposedAccount,write.ProposedAssets);
                var success=new CommandEffect("LocalBlackCrow",new LocalBlackCrowOutcome(write.ProposedAccount,status,changed,
                    entry is null?null:entry with {Account=write.ProposedAccount}){Assets=write.ProposedAssets,MailId=mailId});
                return new("LocalBlackCrow",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("Persistence")));
            }
            catch{write.Dispose();throw;}
        }
    }

    private static bool HasTarget(LocalBlackCrowRules rules,LocalDungeonState run)
    {
        if(run.Room is not {} room||run.ClearedRooms.Contains((room.X,room.Y)))return false;
        ushort first=LocalDungeonNavigation.ActorBase(run);
        return room.Monsters.Select((m,i)=>(m.Code,i)).Any(p=>
            (rules.Followers.Contains(p.Code)||rules.Knights.Contains(p.Code)||p.Code is 109012093 or 109012760)
            &&!run.DeadActors.Contains(checked((ushort)(first+p.i))));
    }

    // 只在原执行器确实提交了对应结果时附带新进度；拒绝、重放和回滚都保持原状。
    private static CommandEffect Attach(CommandEffect effect,LocalRevivalStatus expected,LocalBlackCrowState next)
    {
        CommandEffect Project(CommandEffect value)=>value.Outcome is LocalRevivalOutcome {Apply:true} outcome&&outcome.Result==expected
            ?value with {Outcome=outcome with {BlackCrow=next}}:value;
        return effect.Prepared is {} prepared?effect with {Prepared=new Projected(prepared,Project)}:Project(effect);
    }
    private sealed class Projected(IPreparedCommandEffect inner,Func<CommandEffect,CommandEffect> project) : IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=project(inner.Success);
        public CommandEffect? Commit()=>inner.Commit();
        public void Dispose()=>inner.Dispose();
    }
}
