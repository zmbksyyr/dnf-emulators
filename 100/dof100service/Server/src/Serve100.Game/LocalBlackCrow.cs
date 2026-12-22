using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Serve100.Game;

/// <summary>[fix map apc enter rate] 的一行：召唤用 APC、权重、可用次数。</summary>
public sealed record LocalBlackCrowApc(uint Code,int Weight,int Uses);
/// <summary>黑鸦之境单人模式（模式 6，地下城 100002663）的资源规则，全部来自 PVF。</summary>
public sealed record LocalBlackCrowRules(LocalDungeonDefinition Dungeon,int CoinLimit,ImmutableHashSet<uint> DarkMaps,
    ImmutableHashSet<uint> Followers,uint SelectMap,uint SelectApc,uint FixMap,ImmutableArray<LocalBlackCrowApc> FixApcs)
{
    public const ushort SingleMode=6,PartyMode=0;
    public const uint DungeonId=100002663,PartyDungeonId=100000521;
    public ushort Mode {get;init;}=SingleMode;
    /// <summary>普通模式（四人队，模式 0）的规则；资源缺失时为空，只开放单人。</summary>
    public LocalBlackCrowRules? Party {get;init;}
    public LocalBlackCrowRules? For(ushort mode)=>mode==Mode?this:Party is {} party&&party.Mode==mode?party:null;
    // gate161 是城镇 85/2（73 号频道等候区）的地下城入口。
    public const int Gate=161;
    // [limit play time] 模式 6。超时后只放开重新建队/开始，不强制判负：成品服的失败帧没有抓到。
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
        // 两张救援图都清过时持有哪个没有抓包，按后面的可选图替换固定图处理（推断）。
        LocalBlackCrowApcRow Row(uint code,int total)=>new(CharacterId,code,Math.Min(total,ApcUses.GetValueOrDefault(code)),total);
        var held=cleared.Any(r=>r.MapId==rules.SelectMap)
            ?Row(rules.SelectApc,rules.FixApcs.FirstOrDefault(a=>a.Code==rules.SelectApc)?.Uses??1)
            :FixApc is {} fix&&cleared.Any(r=>r.MapId==rules.FixMap)?Row(fix.Code,fix.Uses):null;
        // 成品服只在本房间已清、还没结算时给当前可用 APC；换房、回等候区、翻牌后都是 0。
        bool usable=run.RunId==ActiveRun&&run.Phase==LocalDungeonPhase.Ready&&Parked is null
            &&Phase is LocalBlackCrowPhase.Running or LocalBlackCrowPhase.Cleared or LocalBlackCrowPhase.MovieClosed
            &&run.Room is {} room&&run.ClearedRooms.Contains((room.X,room.Y));
        return new(cleared.Count(r=>rules.DarkMaps.Contains(r.MapId)),
            cleared.Sum(r=>r.Monsters.Count(m=>rules.Followers.Contains(m.Code))),
            // 客户端收到“当前项”会把剩余次数重置成总数，所以用过之后不能再带。
            usable&&held is {Used:0}?held:null,held is null?[]:[held]);
    }
}

public sealed record LocalBlackCrowCreateCommand(ushort Mode) : SessionCommand;
public sealed record LocalBlackCrowStartCommand : SessionCommand;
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

public sealed record LocalBlackCrowOutcome(LocalAccountSnapshot Account,string Status,LocalBlackCrowState? State,LocalDungeonOutcome? Entry=null) : IModuleOutcome
{
    public bool Accepted=>Status is not ("Rejected" or "Unavailable");
    public string? Reason {get;init;}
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
/// 黑鸦之境单人挑战。一局是一次普通副本：开始直接建副本（成品服 C1851 之前没有 C15/C16），
/// 没打完回等候区时停放副本，再进回到同一房间。复活币、回城命令仍由原执行器提交，这里只在成功结果上附带进度。
/// </summary>
public sealed class LocalBlackCrowExecutor(LocalBlackCrowRules? catalog,ICommandExecutor inner,Func<DateTimeOffset>? clock=null,
    Func<uint>? random=null) : ICommandExecutor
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
        if(command is LocalCoinRevivalCommand&&fighting)
        {
            if(rules is not null&&state!.CoinsUsed>=rules.CoinLimit)
                return new("LocalRevival",new LocalRevivalOutcome(LocalRevivalStatus.Rejected,account,snapshot.Get<LocalAssetsSnapshot>(),dungeon,
                    Reason:"Black Purgatory coin limit reached"));
            return Attach(await inner.ExecuteAsync(command,context,token),LocalRevivalStatus.Revived,
                state! with {CoinsUsed=state!.CoinsUsed+1});
        }
        if(command is LocalDungeonReturnCommand or LocalDeathExpiryCommand&&fighting)
            return Attach(await inner.ExecuteAsync(command,context,token),LocalRevivalStatus.Returned,
                state! with {Parked=dungeon,Leaves=(byte)Math.Min(byte.MaxValue,state!.Leaves+1),LeftAtUnixSeconds=(int)now.ToUnixTimeSeconds()});
        if(command is not (LocalBlackCrowCreateCommand or LocalBlackCrowStartCommand or LocalBlackCrowFollowCommand or LocalBlackCrowSelectCommand or LocalBlackCrowResumeCommand
            or LocalBlackCrowClearedCommand or LocalBlackCrowMovieClosedCommand or LocalBlackCrowSettledCommand
            or LocalBlackCrowResetSkillsCommand or LocalBlackCrowUseApcCommand or LocalBlackCrowCloseCommand))
            return await inner.ExecuteAsync(command,context,token);

        CommandEffect Done(string status,LocalBlackCrowState next,LocalDungeonOutcome? entry=null)=>new("LocalBlackCrow",new LocalBlackCrowOutcome(account,status,next,entry));
        CommandEffect Reject(string reason)=>new("LocalBlackCrow",new LocalBlackCrowOutcome(account,"Rejected",state){Reason=reason});
        if(catalog is null)return new("LocalBlackCrow",new LocalBlackCrowOutcome(account,"Unavailable",state){Reason="Resources"});
        if(rules is null)return Reject("Mode");
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {} character||account.Phase!=LocalEntryPhase.TownReady)
            return Reject("Selection");
        bool idle=dungeon.Phase==LocalDungeonPhase.Idle;
        bool running=current&&state!.Phase==LocalBlackCrowPhase.Running&&state.ElapsedSeconds(now)<=LocalBlackCrowRules.LimitSeconds;
        switch(command)
        {
            case LocalBlackCrowCreateCommand create:
                // 客户端在队伍里不会再发建队，能发说明已经离队：放弃停放的那一局。战斗中由下面的场景检查拒绝。
                if(character.Level<100||!character.Gameplay.Initialized)return Reject("Level");
                if(!idle||channel is not {Kind:LocalChannelKind.Town})return Reject("Scene");
                return Done("Created",new(account.OwnerGuid,account.Epoch,character.Id,channel.SelectionGeneration,LocalBlackCrowPhase.Recruiting){Mode=create.Mode});
            case LocalBlackCrowStartCommand:
            {
                if(!current)return Reject("NoParty");
                if(running)return Reject("ChallengeActive");
                if(!idle||character.Gameplay.Progression.Hp==0||snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return Reject("Scene");
                var definition=rules.Dungeon;
                var actors=(snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId)).Reserve(context.SessionId,definition);
                var run=new LocalDungeonState(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Loading,LocalBlackCrowRules.Gate,[],definition,_random())
                {
                    RunId=Guid.NewGuid(),RequestedDungeon=definition.Id,Room=definition.Start,ActorFirst=actors.First,
                    RewardLevel=character.Level,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                    Visited=ImmutableHashSet.Create((definition.Start.X,definition.Start.Y))
                };
                var next=new LocalBlackCrowState(state!.Owner,state.Epoch,state.CharacterId,state.Generation,LocalBlackCrowPhase.Running)
                    {Mode=state.Mode,StartedAtUnixMilliseconds=now.ToUnixTimeMilliseconds(),ActiveRun=run.RunId,FixApc=rules.Pick(_random())};
                return Done("Started",next,new(LocalDungeonStatus.EntryStarted,account,run,true){ActorSpace=actors.Next});
            }
            case LocalBlackCrowFollowCommand follow:
            {
                if(character.Level<100||!character.Gameplay.Initialized)return Reject("Level");
                if(!idle||channel is not {Kind:LocalChannelKind.Town}||character.Gameplay.Progression.Hp==0
                    ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return Reject("Scene");
                var lead=follow.Leader;
                // 同一局再进时保留自己已经用掉的次数。
                bool same=current&&state!.Phase==LocalBlackCrowPhase.Running&&state.StartedAtUnixMilliseconds==lead.StartedAtUnixMilliseconds;
                var mine=same?state!:new LocalBlackCrowState(account.OwnerGuid,account.Epoch,character.Id,channel.SelectionGeneration,LocalBlackCrowPhase.Running)
                    {Mode=lead.Mode,StartedAtUnixMilliseconds=lead.StartedAtUnixMilliseconds,FixApc=lead.FixApc};
                if(follow.Party is not {Leader:{Definition:{} map,Room:{} room} source} party)
                    return Done("Ready",state??mine with {Phase=LocalBlackCrowPhase.Recruiting});
                bool resumed=!source.ClearedRooms.IsEmpty||room!=map.Start;
                var run=party.Share(new LocalDungeonState(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Loading,LocalBlackCrowRules.Gate,[],map,source.Seed)
                {
                    RunId=Guid.NewGuid(),RequestedDungeon=map.Id,Room=room,RewardLevel=character.Level,
                    StartedAtTimestamp=source.StartedAtTimestamp,ClearedRooms=source.ClearedRooms,Visited=source.Visited,NextGroundSlot=source.NextGroundSlot
                });
                return Done(resumed?"Resumed":"Started",mine with {ActiveRun=run.RunId,Parked=null},
                    new(resumed?LocalDungeonStatus.EntryResumed:LocalDungeonStatus.EntryStarted,account,run,true));
            }
            case LocalBlackCrowSelectCommand:
                return current&&idle&&state is {Phase:LocalBlackCrowPhase.Running,Parked:not null}?Done("Selected",state):Reject("NoRetainedRun");
            case LocalBlackCrowResumeCommand:
            {
                if(!current||!idle||state is not {Phase:LocalBlackCrowPhase.Running,Parked:{Definition:{} definition} parked})return Reject("NoRetainedRun");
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
                if(!fighting||!dungeon.DungeonCleared)return Reject("NotCleared");
                return Done("Cleared",state! with {Phase=LocalBlackCrowPhase.Cleared,
                    ClearMilliseconds=(int)Math.Clamp(now.ToUnixTimeMilliseconds()-state!.StartedAtUnixMilliseconds,1,int.MaxValue)});
            case LocalBlackCrowMovieClosedCommand:
                return current&&state!.Phase==LocalBlackCrowPhase.Cleared?Done("MovieClosed",state with {Phase=LocalBlackCrowPhase.MovieClosed}):Reject("Phase");
            case LocalBlackCrowSettledCommand:
                return current&&state!.Phase==LocalBlackCrowPhase.MovieClosed?Done("Settled",state with {Phase=LocalBlackCrowPhase.Settled}):Reject("Phase");
            case LocalBlackCrowResetSkillsCommand:
                return fighting?Done("SkillsReset",state! with {SkillResets=state!.SkillResets+1}):Reject("NotRunning");
            case LocalBlackCrowUseApcCommand:
                if(!fighting||rules is null)return Reject("NotRunning");
                if(state!.Board(rules,dungeon).Rescued is not [{} apc]||apc.Used>=apc.Total)return Reject("NoApc");
                return Done("ApcUsed",state with {ApcUses=state.ApcUses.SetItem(apc.Code,apc.Used+1)});
            case LocalBlackCrowCloseCommand:
                if(!current||!idle||state!.Phase is not (LocalBlackCrowPhase.Cleared or LocalBlackCrowPhase.MovieClosed or LocalBlackCrowPhase.Settled))return Reject("Phase");
                return Done("Closed",new(state.Owner,state.Epoch,state.CharacterId,state.Generation,LocalBlackCrowPhase.Recruiting){Mode=state.Mode});
        }
        return Reject("Command");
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
