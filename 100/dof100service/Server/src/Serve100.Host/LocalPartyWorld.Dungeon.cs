using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public enum PartyDungeonRole { Solo, Leader, Member }

/// <summary>
/// 普通组队副本（参考 115cn Cn115PartyRun 与其成品服抓包结论）：
/// 队长 C16 进图成功后，在城内的队员各自持有一份同源副本运行（同定义/种子/怪物编号段），
/// 由该队员连接自己的信箱在其上下文里执行跟随进图（不回 ACK16，同 Oculus 自动进图渲染）。
/// C37 加载完成在全员到齐前扣住、到齐后统一放行；C39 击杀、C45 过房、C46/C117 结算确认
/// 由发送者处理后重放到其他队员的上下文，经验/掉落/进度各自结算。
/// </summary>
public sealed partial class LocalPartyWorld
{
    public sealed class PartyDungeonRun(Guid leaderRun)
    {
        public Guid LeaderRun {get;}=leaderRun;
        public HashSet<Guid> Members {get;}=[];
        public HashSet<Guid> MapActors {get;}=[];
        public TaskCompletionSource? MapReady {get;init;}
        public void ReleaseMap()
        {
            if(MapReady is not null&&MapActors.Count==Members.Count)MapReady.TrySetResult();
        }
        public HashSet<Guid> Loaded {get;}=[];
        public Dictionary<Guid,(WirePacket Packet,IFrameHandler Handler)> HeldLoads {get;}=[];
    }

    // 只在世界锁内发布和撤销。锁外只比较局对象身份，成员、加载和等待集合仍由世界锁保护。
    private readonly ConcurrentDictionary<Guid,(PartyDungeonRun Run,ushort Actor,int ChannelId)> _loadedRuns=new();
    private static readonly AsyncLocal<bool> _forwarding=new();
    /// <summary>当前执行是否为组队副本重放（重放不再转发、不再扣住加载）。</summary>
    public static bool Forwarding=>_forwarding.Value;

    private void StartMailbox(Peer peer)
    {
        if(peer.Context is null)return;
        var mailbox=Channel.CreateUnbounded<Func<RouteContext,CancellationToken,ValueTask>>(new UnboundedChannelOptions{SingleReader=true});
        peer.Mailbox=mailbox;
        _=Task.Run(async()=>
        {
            await foreach(var action in mailbox.Reader.ReadAllAsync())
            {
                if(peer.Closed||!peer.Session.Snapshot.Active)continue;
                try{await action(peer.Context,CancellationToken.None);}
                catch(Exception e){_log.LogWarning(e,"PartyDungeonMailboxActionFailed Session={Session}",peer.Id);}
            }
        });
    }

    private static void Enqueue(Peer peer,Func<RouteContext,CancellationToken,ValueTask> action)=>peer.Mailbox?.Writer.TryWrite(action);

    private Func<RouteContext,CancellationToken,ValueTask> Replay(PartyDungeonRun run,WirePacket packet,IFrameHandler handler)=>async(context,token)=>
    {
        // 信箱排队期间队员可能离开、切角或再次进图。旧局的包不能在新局生效。
        if(await LoadedRunAsync(context.Session,token)!=run)return;
        _forwarding.Value=true;
        try{await handler.HandleAsync(packet,context,token);}
        finally{_forwarding.Value=false;}
    };

    public async ValueTask<(PartyDungeonRole Role,int Count)> DungeonRoleAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||PartyOfCore(peer) is not {} party||party.Members.Count()<2)return (PartyDungeonRole.Solo,1);
            return (party.Leader==peer.Id?PartyDungeonRole.Leader:PartyDungeonRole.Member,party.Members.Count());
        }
        finally{_gate.Release();}
    }

    // 普通城镇的选图只给同入口队友看队长的列表。N36 是队员自己的疲劳，
    // 不给队员伪造 C15 成功、单人选图许可或入场扣费，实际资格仍在跟随时核验。
    internal async ValueTask OpenPartySelectorAsync(GameSession session,LocalDungeonState selector,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var leader)||!OrdinaryTown(leader.ChannelId)
                ||PartyOfCore(leader) is not {Raid.Team:0,Settings.SemiRaidType:0} party||party.Leader!=leader.Id)return;
            foreach(var mate in party.Members)
            {
                if(mate==leader||mate.WatchingSelector||mate.Dungeon is not null||!SameScene(leader,mate)||!Usable(mate)
                    ||mate.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} selected} account
                    ||mate.Session.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
                    ||mate.Session.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})continue;
                mate.WatchingSelector=await SendFramesAsync(mate,0,[
                    (0,36,LocalEntryPackets.Fatigue(LocalEntryModule.View(selected))),
                    (0,5,LocalDungeonPackets.Permissions(selector.Permissions)),
                    (0,27,LocalDungeonPackets.SelectorPreparation47())],token);
            }
        }
        finally{_gate.Release();}
    }

    internal async ValueTask ClosePartySelectorAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer))return;
            // 发起 C132 的人已由回城路由发送 N23/N24。
            peer.WatchingSelector=false;
            await CloseSelectorCoreAsync(peer,token);
        }
        finally{_gate.Release();}
    }

    private async ValueTask CloseSelectorCoreAsync(Peer peer,CancellationToken token)
    {
        if(PartyOfCore(peer) is not {} party)return;
        foreach(var mate in party.Members)
        {
            if(!mate.WatchingSelector||peer.Id!=party.Leader&&mate!=peer)continue;
            mate.WatchingSelector=false;
            if(!Usable(mate)||mate.View is not {} view)continue;
            var actor=view with {X=mate.X,Y=mate.Y,Direction=mate.Direction};
            await SendFramesAsync(mate,0,[(0,23,LocalEntryPackets.Area(actor)),(0,24,LocalEntryPackets.Town(actor))],token);
        }
    }

    /// <summary>队员跟随的方式：在队员自己的会话里提交进图，成功后渲染。半团本用自己的状态命令替换默认的普通副本跟随。</summary>
    public sealed record PartyFollower(Func<LocalPartyEntry,RouteContext,CancellationToken,ValueTask<LocalDungeonOutcome?>> Enter,
        Func<LocalDungeonOutcome,RouteContext,CancellationToken,ValueTask> Show);

    private PartyFollower Ordinary(PartyDungeonRun run,bool selectorOpen)=>new(
        async(entry,context,token)=>(await context.Session.SubmitAsync(
            new LocalDungeonFollowCommand(entry.Leader,entry.Count,entry.Actors),token)).Outcome as LocalDungeonOutcome,
        (outcome,context,token)=>LocalDungeonFlow.SendFollowEntryAsync(outcome,context,token,
            run.MapReady is null?null:()=>BindMapActorsAsync(run,context.Session,token),selectorOpen));

    // 普通组队进入剧情图时，城镇的 N2 不能代替副本的角色资料。跟随者的 N28 已建好副本，
    // 在其首个 N29 之前与本局已进图者双向交换战斗外观和属性。尚未通过入场校验的成员不参与。
    private async ValueTask BindMapActorsAsync(PartyDungeonRun run,GameSession session,CancellationToken token)
    {
        PeerOutbox ownOutbox;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var self)||self.Dungeon!=run)return;
            if(!SessionCurrent(self))
            {
                LeaveDungeonCore(self);
                return;
            }
            if(!run.MapActors.Add(self.Id))return;
            ownOutbox=self.Outbox;
            var own=BattleActor(self);
            foreach(var id in run.MapActors)
            {
                if(id==self.Id||!_peers.TryGetValue(id,out var mate)||mate.Dungeon!=run
                    ||!SameParty(self,mate)||!SessionCurrent(mate))continue;
                await SendFramesAsync(self,0,BattleActor(mate),token);
                await SendFramesAsync(mate,0,own,token);
            }
            run.ReleaseMap();
        }
        finally{_gate.Release();}
        await run.MapReady!.Task.WaitAsync(token);
        await ownOutbox.DrainAsync(token);

        static (byte Class,ushort Opcode,byte[] Body)[] BattleActor(Peer source)
        {
            var actor=LocalEntryModule.CombatView(source.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!);
            return [(0,2,LocalActorProjection.Mode0(source.Context!,actor)),(0,2,LocalActorProjection.Mode1(source.Context!,actor))];
        }
    }

    /// <summary>队长的其他在线队员（按槽位），以及是否都已回到等候区、可以一起进图。</summary>
    public async ValueTask<(IReadOnlyList<(string Name,RouteContext Context)> Mates,string? Busy)> MatesAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||PartyOfCore(peer) is not {} party)return ([],null);
            var mates=party.Members.Where(m=>m!=peer&&m.Context is not null).ToArray();
            return (mates.Select(m=>(m.Name,m.Context!)).ToArray(),mates.FirstOrDefault(m=>!Usable(m)||m.Dungeon is not null)?.Name);
        }
        finally{_gate.Release();}
    }

    /// <summary>在队员自己的连接上按顺序执行，先于之后排入的跟随进图。</summary>
    public async ValueTask PostAsync(GameSession session,Func<RouteContext,CancellationToken,ValueTask> action,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try{if(_peers.TryGetValue(session.Id,out var peer))Enqueue(peer,action);}
        finally{_gate.Release();}
    }

    /// <summary>普通组队在队长 N28 后启动跟随；所有已准入成员先互建角色，再各自发首房 N29。</summary>
    public async ValueTask StartPartyDungeonAsync(GameSession session,LocalDungeonState run,CancellationToken token,PartyFollower? way=null)
    {
        Task? ready=null;
        PeerOutbox leaderOutbox;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var leader)||PartyOfCore(leader) is not {} party||party.Leader!=leader.Id
                ||party.Members.Count()<2||run.Definition is not {} definition)return;
            var previous=leader.Dungeon;
            LeaveDungeonCore(leader);
            if(definition.Tournament is not null||definition.Abaddon||LocalWisdomRules.Supported(definition.Id)
                ||LocalRubyCurse.Supported(definition.Id)||LocalStormLaneRules.Supported(definition.Id))
            {
                await CloseSelectorCoreAsync(leader,token);
                _log.LogInformation("PartyDungeonSoloSpecial Leader={Actor} Dungeon={Dungeon}",leader.Actor,definition.Id);
                return;
            }
            // 奥兹玛在副本里直接切图时，同一局的队友还没回城，也要一起带走。
            bool Switching(Peer m)=>party.Raid.Team!=0&&previous is not null&&m.Dungeon==previous&&m.Current&&SessionCurrent(m);
            var followers=party.Members.Where(m=>m!=leader&&m.Mailbox is not null&&(Usable(m)&&m.Dungeon is null||Switching(m))).ToArray();
            foreach(var moving in followers.Where(m=>m.Dungeon is not null))LeaveDungeonCore(moving);
            if(followers.Length==0||definition.PartyLimit>0&&followers.Length+1>definition.PartyLimit)
            {
                await CloseSelectorCoreAsync(leader,token);
                return;
            }
            var dungeonRun=new PartyDungeonRun(run.RunId)
            {
                MapReady=way is null&&leader.Context is not null&&Serve100.Protocol.Native.NativeGameCodec.Enabled
                    &&!LocalRaid.IsGate(run.Gate)?new(TaskCreationOptions.RunContinuationsAsynchronously):null
            };
            ready=dungeonRun.MapReady?.Task;
            leaderOutbox=leader.Outbox;
            dungeonRun.Members.Add(leader.Id);leader.Dungeon=dungeonRun;
            byte count=checked((byte)(followers.Length+1));
            if(way is null)dungeonRun.MapActors.Add(leader.Id);
            var actors=followers.Select(f=>f.Actor).Append(leader.Actor).ToImmutableHashSet();
            // 队长本局回写队员集合与人数：击杀归属可为任一队员、掉落表按全队人数选列。
            Enqueue(leader,async(context,ct)=>
            {
                var written=await context.Session.SubmitAsync(new LocalDungeonPartyRosterCommand(run.RunId,count,actors),ct);
                if(written.Outcome is not LocalDungeonOutcome {Result:LocalDungeonStatus.Sync})
                    _log.LogWarning("PartyDungeonLeaderRosterRejected Actor={Actor} Reason={Reason}",leader.Actor,(written.Outcome as LocalDungeonOutcome)?.Reason);
            });
            foreach(var follower in followers)
            {
                dungeonRun.Members.Add(follower.Id);follower.Dungeon=dungeonRun;
                var target=follower;
                var follow=way??Ordinary(dungeonRun,target.WatchingSelector);
                Enqueue(follower,async(context,ct)=>
                {
                    try{await FollowAsync(target,new(run,count,actors),follow,context,ct);}
                    catch
                    {
                        await _gate.WaitAsync(ct);
                        try{if(target.Dungeon==dungeonRun)LeaveDungeonCore(target);}
                        finally{_gate.Release();}
                        throw;
                    }
                });
            }
            _log.LogInformation("PartyDungeonStarted Party={Party} Leader={Actor} Dungeon={Dungeon} Members={Count}",
                party.Id,leader.Actor,definition.Id,count);
        }
        finally{_gate.Release();}
        if(ready is not null)
        {
            await ready.WaitAsync(token);
            await leaderOutbox.DrainAsync(token);
        }
    }

    private async ValueTask FollowAsync(Peer follower,LocalPartyEntry entry,PartyFollower way,RouteContext context,CancellationToken token)
    {
        var outcome=await way.Enter(entry,context,token);
        if(outcome is {Result:LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed} started)
        {
            await SetInDungeonAsync(context.Session,true,token);
            await way.Show(started,context,token);
            _log.LogInformation("PartyDungeonFollowed Actor={Actor} Dungeon={Dungeon}",follower.Actor,entry.Leader.Definition?.Id);
            return;
        }
        var rejected=outcome;
        _log.LogInformation("PartyDungeonFollowRejected Actor={Actor} Reason={Reason}",follower.Actor,rejected?.Reason);
        await _gate.WaitAsync(token);
        try{LeaveDungeonCore(follower);await CloseSelectorCoreAsync(follower,token);}
        finally{_gate.Release();}
        string why=rejected?.Rejection==LocalDungeonRejection.FatigueUnavailable?"疲劳值不足":"当前状态无法进入";
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,0,
            LocalServerNoticePackets.Announcement("无法跟随队长进入副本："+why+"。")),token);
    }

    /// <summary>C37：同一组队副本内全员加载完成前扣住。返回 true 表示已扣住（稍后由信箱重放）。</summary>
    public async ValueTask<bool> HoldLoadAsync(GameSession session,WirePacket packet,IFrameHandler handler,CancellationToken token)
    {
        if(Forwarding)return false;
        token.ThrowIfCancellationRequested();
        if(_loadedRuns.ContainsKey(session.Id))return false;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Dungeon is not {} run||run.Loaded.Contains(peer.Id))return false;
            run.HeldLoads[peer.Id]=(packet,handler);
            _log.LogInformation("PartyDungeonLoadHeld Actor={Actor} Waiting={Waiting}",peer.Actor,
                run.Members.Count(m=>!run.HeldLoads.ContainsKey(m)&&!run.Loaded.Contains(m)));
            ReleaseLoadsCore(run);
            return true;
        }
        finally{_gate.Release();}
    }

    private void ReleaseLoadsCore(PartyDungeonRun run)
    {
        if(run.HeldLoads.Count==0||run.Members.Any(m=>!run.HeldLoads.ContainsKey(m)&&!run.Loaded.Contains(m)))return;
        foreach(var id in run.HeldLoads.Keys)
        {
            run.Loaded.Add(id);
            if(_peers.TryGetValue(id,out var member)&&member.Dungeon==run&&member.Current)
                _loadedRuns[id]=(run,member.Actor,member.ChannelId);
        }
        // 信箱不再等待世界锁，先发布全队的加载结果，再允许首个 C37 重放。
        foreach(var (id,held) in run.HeldLoads)
            if(_peers.TryGetValue(id,out var member)&&member.Dungeon==run)Enqueue(member,Replay(run,held.Packet,held.Handler));
        run.HeldLoads.Clear();
        _log.LogInformation("PartyDungeonLoadReleased Run={Run} Members={Count}",run.LeaderRun,run.Members.Count);
    }

    /// <summary>处理前记下发送者所在的组队副本：魔界结算会在处理过程中自动回城，之后就查不到了。</summary>
    public ValueTask<PartyDungeonRun?> LoadedRunAsync(GameSession session,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return ValueTask.FromResult<PartyDungeonRun?>(_loadedRuns.TryGetValue(session.Id,out var loaded)
            &&SessionCurrent(session,loaded.Actor,loaded.ChannelId)?loaded.Run:null);
    }

    /// <summary>发送者处理完成后，把同一请求重放到同一组队副本内其他已加载队员的上下文。</summary>
    public async ValueTask ForwardAsync(GameSession session,PartyDungeonRun run,WirePacket packet,IFrameHandler handler,CancellationToken token)
    {
        if(Forwarding)return;
        await _gate.WaitAsync(token);
        try
        {
            foreach(var id in run.Members)
                if(id!=session.Id&&run.Loaded.Contains(id)&&_peers.TryGetValue(id,out var member)&&!member.Closed)
                    Enqueue(member,Replay(run,packet,handler));
        }
        finally{_gate.Release();}
    }

    private void LeaveDungeonCore(Peer peer,bool releaseLoads=true)
    {
        if(peer.Dungeon is not {} run)return;
        _loadedRuns.TryRemove(peer.Id,out _);
        peer.Dungeon=null;
        run.Members.Remove(peer.Id);run.Loaded.Remove(peer.Id);run.HeldLoads.Remove(peer.Id);run.MapActors.Remove(peer.Id);
        run.ReleaseMap();
        if(releaseLoads)ReleaseLoadsCore(run);
    }
}
