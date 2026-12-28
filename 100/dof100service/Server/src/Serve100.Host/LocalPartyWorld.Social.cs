using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 在线世界的社交出口：悄悄话投递、按角色编号查在线频道/定向发送，以及角色上下线事件。
/// 上下线事件在门内入队、由单读者泵在门外按顺序交给 <see cref="PresenceChanged"/>，
/// 处理方可以安全地访问数据库并再次调用本类的公开方法。
/// </summary>
public sealed partial class LocalPartyWorld
{
    private readonly Channel<(ushort Actor,string Name,bool Online)> _presence=
        Channel.CreateUnbounded<(ushort Actor,string Name,bool Online)>(new UnboundedChannelOptions{SingleReader=true});
    private int _presencePumpStarted;

    /// <summary>角色进入在线世界(true)或离开(false)；参数为角色编号与名字。</summary>
    public Func<ushort,string,bool,CancellationToken,ValueTask>? PresenceChanged {get;set;}

    /// <summary>查谁屏蔽了说话的人。在门外查库，结果只用于这一次投递。</summary>
    public Func<ushort,CancellationToken,Task<IReadOnlyList<ushort>>>? BlockedBy {get;set;}
    private async ValueTask<HashSet<ushort>> BlockersAsync(GameSession session,CancellationToken token)
        =>BlockedBy is {} query&&session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id is {} speaker?[..await query(speaker,token)]:[];

    /// <summary>悄悄话回显给发送者时使用的 0/65 模式；0 表示不回显。环境变量 SERVE100_WHISPER_ECHO_MODE 可覆盖，默认 7（发出的悄悄话）。</summary>
    private static readonly byte WhisperEchoMode=byte.TryParse(Environment.GetEnvironmentVariable("SERVE100_WHISPER_ECHO_MODE"),out var echo)
        &&echo is not (6 or 0x26)?echo:LocalFriendPackets.WhisperSentMode;

    private static bool Online(Peer p)=>p.Current&&SessionCurrent(p)&&p.Name.Length>0;

    internal async ValueTask<ushort?> OnlineSocialActorAsync(string account,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try{return _peers.Values.FirstOrDefault(p=>Online(p)&&p.Session.Account==account)?.Actor;}
        finally{_gate.Release();}
    }

    // Must be called under _gate.
    private void QueuePresence(ushort actor,string name,bool online)
    {
        if(actor==0||string.IsNullOrEmpty(name)||Volatile.Read(ref _disposed)!=0)return;
        _presence.Writer.TryWrite((actor,name,online));
        if(Interlocked.Exchange(ref _presencePumpStarted,1)==0)_=Task.Run(PumpPresenceAsync);
    }

    private async Task PumpPresenceAsync()
    {
        try
        {
            await foreach(var change in _presence.Reader.ReadAllAsync())
            {
                if(PresenceChanged is not {} handler)continue;
                using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try{await handler(change.Actor,change.Name,change.Online,cts.Token);}
                catch(Exception e) when(e is not OutOfMemoryException)
                {
                    _log.LogWarning(e,"SocialPresenceFailed Actor={Actor} Online={Online}",change.Actor,change.Online);
                }
            }
        }
        catch(Exception e) when(e is ObjectDisposedException or OperationCanceledException){}
    }

    /// <summary>返回给定角色中当前在线者的频道号（未在线的不出现在结果里）。</summary>
    public async ValueTask<IReadOnlyDictionary<ushort,byte>> OnlineChannelsAsync(IEnumerable<ushort> actors,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            var result=new Dictionary<ushort,byte>();
            foreach(ushort actor in actors)
                if(FindActor(actor) is {} peer&&Online(peer))result[actor]=peer.Channel;
            return result;
        }
        finally{_gate.Release();}
    }

    // 定向发送 SendToActorAsync 见 LocalPartyWorld.Guild.cs（锁外发送，在线判定同 Online）。

    // 物品展示不扣喇叭。仅允许本次选角的真实背包/穿戴实例，沿用喇叭的模板与装备属性校验。
    private static bool OwnsChatLinks(GameSession session,ReadOnlySpan<byte> links)
    {
        if(links.IsEmpty)return true;
        var snapshot=session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {} account||!LocalEntryRules.Owns(account,session.Id,session.Account)
            ||snapshot.Get<LocalAssetsSnapshot>() is not {} inventory||!inventory.Current(account))return false;
        var owned=LocalItemRules.All(inventory);
        for(int i=0;i<links[0];i++)
        {
            var row=LocalMegaphonePackets.ReadLink(links,i);
            var link=new LocalMegaphoneLink(row.Template,row.Quality,row.Reinforcement,row.Durability);
            if(!owned.Any(link.Matches))return false;
        }
        return true;
    }

    /// <summary>按角色名跨频道投递。普通悄悄话用 1/7，对话窗用 38，离线和屏蔽只给发件人回状态。</summary>
    public async ValueTask WhisperAsync(GameSession session,LocalFriendPackets.WhisperRequest request,CancellationToken token,ushort sequence=0)
    {
        var blockers=await BlockersAsync(session,token);
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var me)||!Online(me))return;
            bool linked=request.Links.Length>0;
            ushort command=linked?LocalMegaphonePackets.LinkedRequest:LocalPartyWorldPackets.ChatOpcode;
            ushort notice=linked?LocalFriendPackets.LinkedWhisperNoticeOpcode:LocalFriendPackets.WhisperNoticeOpcode;
            if(!OwnsChatLinks(session,request.Links))
            {
                await ReplyAsync(me,command,sequence,LocalPartyWorldPackets.ChatUnavailable(),token);
                return;
            }
            string targetName;
            try{targetName=NameEncoding.GetString(request.TargetName).Trim();}catch{targetName="";}
            // 按名字发送使用目录区。右键角色时客户端写的是角色所在区（实测 7），同时写入角色编号。
            // 0x144C05900 在对话窗里找不到同区角色对象时写编号 0。非目录区只允许已投递过的双方按名字续聊。
            bool byName=request.Region==me.Group||request.Region==ChannelDirectoryPackets.SelectableRegion;
            bool Matches(Peer p)=>p!=me&&Online(p)&&string.Equals(p.Name,targetName,StringComparison.OrdinalIgnoreCase);
            Peer? target=null;
            if(byName)target=_peers.Values.FirstOrDefault(Matches);
            else if(request.Region<250&&request.Conversation&&request.TargetId==0)
                target=_peers.Values.FirstOrDefault(p=>me.ConversationRegions.ContainsKey(p.Id)&&Matches(p));
            else if(request.Region<250&&FindActor(request.TargetId) is {} actor&&actor.ChannelId==me.ChannelId&&Matches(actor))
                target=actor;
            byte peerRegion=request.Region>=250||byName&&!request.Conversation?me.Group:request.Region;
            byte incoming=request.Conversation?LocalFriendPackets.ConversationMode:LocalFriendPackets.WhisperMode;
            async ValueTask Failure(byte status)
            {
                _log.LogInformation("WhisperRejected From={From} TargetId={TargetId} Region={Region} Mode={Mode} Status={Status}",
                    me.Actor,request.TargetId,request.Region,request.Mode,status);
                // 命令应答释放聊天输入框，实际投递结果由 N65 的状态字段表达。
                await SendFramesAsync(me,sequence,[(1,command,LocalPartyWorldPackets.CommandAccepted()),
                    (0,LocalFriendPackets.WhisperNoticeOpcode,LocalFriendPackets.Whisper(incoming,status,
                        request.TargetName,peerRegion,linked?[]:request.Text))],token);
            }
            if(target is null||blockers.Contains(target.Actor))
            {
                await Failure(target is null?LocalFriendPackets.WhisperOffline:LocalFriendPackets.WhisperBlocked);
                return;
            }
            byte[] myName=EncodeName(me.Name),peerName=EncodeName(target.Name);
            // 原生窗口会把区 0 替换为收件人自身角色区，导致回信查不到发件人。
            // 新窗口沿用 Perfect 的目录区 1，已有窗口用对方上次发来的实际窗口区。
            byte incomingRegion=request.Conversation
                ?target.ConversationRegions.GetValueOrDefault(me.Id,(byte)ChannelDirectoryPackets.SelectableRegion):me.Group;
            if(myName.Length is <1 or >LocalFriendPackets.NameMaximumBytes||peerName.Length is <1 or >LocalFriendPackets.NameMaximumBytes
                ||!await SendFramesAsync(target,0,[(0,notice,LocalFriendPackets.Whisper(incoming,0,myName,incomingRegion,
                    request.Text,myName,request.Links))],token))
            {
                await Failure(LocalFriendPackets.WhisperOffline);
                return;
            }
            if(request.Conversation)
            {
                me.ConversationRegions[target.Id]=peerRegion;
                target.ConversationRegions[me.Id]=incomingRegion;
            }
            await ReplyAsync(me,command,sequence,LocalPartyWorldPackets.CommandAccepted(),token);
            if(request.Conversation||WhisperEchoMode!=0)
                await SendFramesAsync(me,sequence,[(0,notice,LocalFriendPackets.Whisper(
                    request.Conversation?LocalFriendPackets.ConversationMode:WhisperEchoMode,0,
                    request.Conversation?myName:peerName,peerRegion,request.Text,peerName,request.Links))],token);
            _log.LogInformation("WhisperDelivered From={From} To={To} Bytes={Bytes}",me.Actor,target.Actor,request.Text.Length);
        }
        finally{_gate.Release();}
    }
}
