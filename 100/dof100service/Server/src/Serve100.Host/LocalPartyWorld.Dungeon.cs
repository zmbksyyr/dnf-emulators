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
        public HashSet<Guid> Loaded {get;}=[];
        public Dictionary<Guid,(WirePacket Packet,IFrameHandler Handler)> HeldLoads {get;}=[];
    }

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
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(context.Session.Id,out var peer)||peer.Dungeon!=run||!run.Loaded.Contains(peer.Id)
                ||!peer.Current||!SessionCurrent(peer))return;
        }
        finally{_gate.Release();}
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

    /// <summary>队长已提交并渲染 C16 进图后调用：让城内队员跟随进入同源副本。</summary>
    public async ValueTask StartPartyDungeonAsync(GameSession session,LocalDungeonState run,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var leader)||PartyOfCore(leader) is not {} party||party.Leader!=leader.Id
                ||party.Members.Count()<2||run.Definition is not {} definition)return;
            LeaveDungeonCore(leader);
            if(definition.Tournament is not null||definition.Abaddon||definition.Id==LocalWisdomRules.Dungeon
                ||LocalRubyCurse.Supported(definition.Id)||LocalStormLaneRules.Supported(definition.Id))
            {
                _log.LogInformation("PartyDungeonSoloSpecial Leader={Actor} Dungeon={Dungeon}",leader.Actor,definition.Id);
                return;
            }
            var followers=party.Members.Where(m=>m!=leader&&Usable(m)&&m.Dungeon is null&&m.Mailbox is not null).ToArray();
            if(followers.Length==0||definition.PartyLimit>0&&followers.Length+1>definition.PartyLimit)return;
            var dungeonRun=new PartyDungeonRun(run.RunId);
            dungeonRun.Members.Add(leader.Id);leader.Dungeon=dungeonRun;
            byte count=checked((byte)(followers.Length+1));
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
                Enqueue(follower,(context,ct)=>FollowAsync(target,run,count,actors,context,ct));
            }
            _log.LogInformation("PartyDungeonStarted Party={Party} Leader={Actor} Dungeon={Dungeon} Members={Count}",
                party.Id,leader.Actor,definition.Id,count);
        }
        finally{_gate.Release();}
    }

    private async ValueTask FollowAsync(Peer follower,LocalDungeonState run,byte count,ImmutableHashSet<ushort> actors,RouteContext context,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(new LocalDungeonFollowCommand(run,count,actors),token);
        if(result.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted} started)
        {
            await SetInDungeonAsync(context.Session,true,token);
            await LocalDungeonFlow.SendFollowEntryAsync(started,context,token);
            _log.LogInformation("PartyDungeonFollowed Actor={Actor} Dungeon={Dungeon}",follower.Actor,run.Definition?.Id);
            return;
        }
        var rejected=result.Outcome as LocalDungeonOutcome;
        _log.LogInformation("PartyDungeonFollowRejected Actor={Actor} Reason={Reason}",follower.Actor,rejected?.Reason);
        await _gate.WaitAsync(token);
        try{LeaveDungeonCore(follower);}
        finally{_gate.Release();}
        string why=rejected?.Rejection==LocalDungeonRejection.FatigueUnavailable?"疲劳值不足":"当前状态无法进入";
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,0,
            LocalServerNoticePackets.Announcement("无法跟随队长进入副本："+why+"。")),token);
    }

    /// <summary>C37：同一组队副本内全员加载完成前扣住。返回 true 表示已扣住（稍后由信箱重放）。</summary>
    public async ValueTask<bool> HoldLoadAsync(GameSession session,WirePacket packet,IFrameHandler handler,CancellationToken token)
    {
        if(Forwarding)return false;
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
        foreach(var (id,held) in run.HeldLoads)
        {
            run.Loaded.Add(id);
            if(_peers.TryGetValue(id,out var member))Enqueue(member,Replay(run,held.Packet,held.Handler));
        }
        run.HeldLoads.Clear();
        _log.LogInformation("PartyDungeonLoadReleased Run={Run} Members={Count}",run.LeaderRun,run.Members.Count);
    }

    /// <summary>发送者处理完成后，把同一请求重放到同一组队副本内其他已加载队员的上下文。</summary>
    public async ValueTask ForwardAsync(GameSession session,WirePacket packet,IFrameHandler handler,CancellationToken token)
    {
        if(Forwarding)return;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Dungeon is not {} run||!run.Loaded.Contains(peer.Id)
                ||!peer.Current||!SessionCurrent(peer))return;
            foreach(var id in run.Members)
                if(id!=peer.Id&&run.Loaded.Contains(id)&&_peers.TryGetValue(id,out var member)&&!member.Closed)
                    Enqueue(member,Replay(run,packet,handler));
        }
        finally{_gate.Release();}
    }

    private void LeaveDungeonCore(Peer peer)
    {
        if(peer.Dungeon is not {} run)return;
        peer.Dungeon=null;
        run.Members.Remove(peer.Id);run.Loaded.Remove(peer.Id);run.HeldLoads.Remove(peer.Id);
        ReleaseLoadsCore(run);
    }
}
