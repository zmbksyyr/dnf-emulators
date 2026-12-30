using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 公会等跨角色社交功能使用的在线查询与定向发包。在线状态仍只由 LocalPartyWorld 持有；
/// 上下线回调在释放 _gate 后异步执行，回调里可以再调用本类方法。
/// </summary>
public sealed partial class LocalPartyWorld
{
    public sealed record OnlinePeer(ushort Actor,string Name,string Account,byte Channel,GameSession Session);

    /// <summary>角色进入城镇（online=true）或离开/切角/断线（false）。</summary>
    public event Func<OnlinePeer,bool,ValueTask>? GuildPresenceChanged;

    private void QueuePresence(Peer peer,bool online)
    {
        var handler=GuildPresenceChanged;
        if(handler is null||peer.Actor==0)return;
        var snapshot=new OnlinePeer(peer.Actor,peer.Name,peer.Account,peer.Channel,peer.Session);
        _=Task.Run(async()=>
        {
            foreach(Func<OnlinePeer,bool,ValueTask> callback in handler.GetInvocationList())
            {
                try{await callback(snapshot,online);}
                catch(Exception e){_log.LogWarning(e,"PresenceCallbackFailed Actor={Actor} Online={Online}",snapshot.Actor,online);}
            }
        });
    }

    public async ValueTask<IReadOnlyList<OnlinePeer>> OnlinePeersAsync(CancellationToken token,bool includeDungeon=false)
    {
        await _gate.WaitAsync(token);
        try
        {
            return _peers.Values.Where(p=>Online(p)&&(includeDungeon||p.Located))
                .Select(p=>new OnlinePeer(p.Actor,p.Name,p.Account,p.Channel,p.Session)).ToArray();
        }
        finally{_gate.Release();}
    }

    // 普通城镇频道共享公会名册，其他组队频道仍限本频道。交互独立检查频道和 Usable。
    private bool GuildRosterChannel(Peer viewer,Peer subject)=>viewer.ChannelId==subject.ChannelId
        ?PartyChannel(viewer.ChannelId):OrdinaryTown(viewer.ChannelId)&&OrdinaryTown(subject.ChannelId);
    private bool GuildRosterPeer(Peer viewer,Peer subject)=>viewer.GuildRoster.Contains(subject.Id)
        &&GuildRosterChannel(viewer,subject)&&Online(viewer)&&Online(subject);

    private async ValueTask RestoreGuildTownStateAsync(Peer subject,CancellationToken token)
    {
        // 不同区域的名册对象不会重发外观，单独恢复 N3。相同场景由 Projection 随 N23 恢复。
        foreach(var viewer in _peers.Values)
            if(GuildRosterPeer(viewer,subject)&&viewer.Known.ContainsKey(subject.Id)
                &&!SameScene(viewer,subject)&&!SameParty(viewer,subject))
                await SendFramesAsync(viewer,0,[(0,LocalPartyWorldPackets.UserStateOpcode,
                    LocalPartyWorldPackets.UserState(subject.Actor,LocalPartyWorldPackets.TownState))],token);
    }

    // C67/C140 的状态和同频道右键菜单依赖本地角色表。仅同场景时允许 N23 落地。
    internal async ValueTask RegisterGuildRosterAsync(GameSession session,ushort actor,
        IReadOnlyList<LocalGuildPackets.MemberRow> rows,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(FindActor(actor) is not {} viewer||viewer.Session!=session||!Online(viewer)
                ||GuildMembersOf?.Invoke(actor) is not {} members)return;
            foreach(var row in rows)
            {
                if(!row.Online||row.Id==actor||!members.Contains(row.Id)
                    ||FindActor(row.Id) is not {} subject||!Online(subject)||row.Channel!=subject.Channel
                    ||!GuildRosterChannel(viewer,subject))continue;
                viewer.GuildRoster.Add(subject.Id);
                await RegisterRemoteActorAsync(viewer,subject,token);
            }
        }
        finally{_gate.Release();}
    }

    internal async ValueTask LeaveGuildRosterAsync(ushort actor,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(FindActor(actor) is not {} member)return;
            foreach(var other in _peers.Values)
            {
                if(other==member||other.Closed)continue;
                await Forget(member,other);
                await Forget(other,member);
            }
        }
        finally{_gate.Release();}

        async ValueTask Forget(Peer viewer,Peer subject)
        {
            if(!viewer.GuildRoster.Remove(subject.Id)||SameParty(viewer,subject)||SameScene(viewer,subject)||FriendRosterPeer(viewer,subject))return;
            if(viewer.Known.Remove(subject.Id,out var known))
                await SendFramesAsync(viewer,0,[(0,LocalPartyWorldPackets.ActorRemoveOpcode,ActorBody(known.Actor))],token);
        }
    }

    /// <summary>向指定在线角色发送一帧；不在线返回 false。</summary>
    public async ValueTask<bool> SendToActorAsync(ushort actor,byte cls,ushort opcode,byte[] body,CancellationToken token)
    {
        Peer? target;
        await _gate.WaitAsync(token);
        try{target=FindActor(actor);if(target is null||!Online(target))return false;}
        finally{_gate.Release();}
        return await SendFramesAsync(target,0,[(cls,opcode,body)],token);
    }

    /// <summary>向与 session 同场景可见的其他角色发送一帧（例如头顶公会名变化）。</summary>
    public async ValueTask SendToSceneAsync(GameSession session,byte cls,ushort opcode,byte[] body,CancellationToken token)
    {
        Peer[] targets;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var me))return;
            targets=_peers.Values.Where(p=>p!=me&&SameScene(me,p)).ToArray();
        }
        finally{_gate.Release();}
        foreach(var target in targets)await SendFramesAsync(target,0,[(cls,opcode,body)],token);
    }

    /// <summary>装扮显示开关变化：更新以后进场者看到的外观，并通知当前同场景玩家。</summary>
    public async ValueTask DisplayChangedAsync(GameSession session,ushort actor,byte[] profile,byte[] notice,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var me)||me.Actor!=actor||me.Profile is null)return;
            me.Profile=profile;
        }
        finally{_gate.Release();}
        await SendToSceneAsync(session,0,Serve100.Protocol.LocalGameOptionPackets.DisplayOpcode,notice,token);
    }

    /// <summary>外观整包变化（心情）：更新以后进场者看到的外观，并把整包发给当前同场景玩家。</summary>
    public async ValueTask ProfileChangedAsync(GameSession session,ushort actor,byte[] profile,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var me)||me.Actor!=actor||me.Profile is null)return;
            me.Profile=profile;
        }
        finally{_gate.Release();}
        await SendToSceneAsync(session,0,2,profile,token);
    }

    /// <summary>与 session 同场景、可见的其他在线角色（公会模块据此补发头顶公会信息）。</summary>
    public async ValueTask<IReadOnlyList<OnlinePeer>> ScenePeersAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var me))return [];
            return _peers.Values.Where(p=>p!=me&&SameScene(me,p)).Select(p=>new OnlinePeer(p.Actor,p.Name,p.Account,p.Channel,p.Session)).ToArray();
        }
        finally{_gate.Release();}
    }
}

public sealed partial class LocalPartyWorld
{
    /// <summary>公会成员角色ID解析（由公会模块提供，不得回调本类加锁方法）。</summary>
    public Func<ushort,IReadOnlyCollection<ushort>>? GuildMembersOf { get; set; }
    /// <summary>同一公会小组的成员，未入组返回空。</summary>
    public Func<ushort,IReadOnlyCollection<ushort>>? SmallGroupMembersOf { get; set; }
    // 切区、回城和新建队友对象时，外观包之后立即恢复该角色的公会名。
    internal Func<ushort,byte[]?>? GuildLabelOf { get; set; }
    private Peer[] GuildChatPeers(Peer speaker)
    {
        var members=GuildMembersOf?.Invoke(speaker.Actor);
        if(members is null||members.Count==0)return [];
        return _peers.Values.Where(p=>p.Current&&members.Contains(p.Actor)).ToArray();
    }
}
