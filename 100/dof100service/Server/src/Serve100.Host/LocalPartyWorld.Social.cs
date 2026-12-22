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

    /// <summary>
    /// C17 模式 1 悄悄话：按目标名在全服在线角色中查找。找到则给对方发 0/65(模式 1，状态 0，名字=发送者)，
    /// 给发送者回显 0/65(模式 <see cref="WhisperEchoMode"/>，名字=对方)；找不到/不在线时给发送者
    /// 0/65(模式 1，状态 0x15，名字=输入的目标名)，客户端显示“不在线”类提示。
    /// </summary>
    public async ValueTask WhisperAsync(GameSession session,LocalFriendPackets.WhisperRequest request,CancellationToken token)
    {
        var blockers=await BlockersAsync(session,token);
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var me)||!Online(me))return;
            string targetName;
            try{targetName=NameEncoding.GetString(request.TargetName).Trim();}catch{targetName="";}
            var target=_peers.Values.FirstOrDefault(p=>p!=me&&Online(p)&&string.Equals(p.Name,targetName,StringComparison.OrdinalIgnoreCase));
            if(target is null)
            {
                await SendFramesAsync(me,0,[(0,LocalFriendPackets.WhisperNoticeOpcode,LocalFriendPackets.Whisper(LocalFriendPackets.WhisperMode,
                    LocalFriendPackets.WhisperOffline,request.TargetName,0,request.Text))],token);
                _log.LogInformation("WhisperTargetOffline Actor={Actor} Target={Target}",me.Actor,targetName);
                return;
            }
            if(blockers.Contains(target.Actor))
            {
                await SendFramesAsync(me,0,[(0,LocalFriendPackets.WhisperNoticeOpcode,LocalFriendPackets.Whisper(LocalFriendPackets.WhisperMode,
                    LocalFriendPackets.WhisperBlocked,request.TargetName,0,request.Text))],token);
                return;
            }
            byte[] myName=EncodeName(me.Name),peerName=EncodeName(target.Name);
            if(myName.Length is <1 or >LocalFriendPackets.NameMaximumBytes||peerName.Length is <1 or >LocalFriendPackets.NameMaximumBytes)return;
            await SendFramesAsync(target,0,[(0,LocalFriendPackets.WhisperNoticeOpcode,
                LocalFriendPackets.Whisper(LocalFriendPackets.WhisperMode,0,myName,0,request.Text))],token);
            if(WhisperEchoMode!=0)
                await SendFramesAsync(me,0,[(0,LocalFriendPackets.WhisperNoticeOpcode,
                    LocalFriendPackets.Whisper(WhisperEchoMode,0,peerName,0,request.Text))],token);
            _log.LogInformation("WhisperDelivered From={From} To={To} Bytes={Bytes}",me.Actor,target.Actor,request.Text.Length);
        }
        finally{_gate.Release();}
    }
}
