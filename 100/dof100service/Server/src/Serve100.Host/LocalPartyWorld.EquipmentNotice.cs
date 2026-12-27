using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    // N86 的角色索引只在接收者的角色表中有意义。已有的同屏、组队、交易或查看资料
    // 都归原有路径管理。临时资料不写 Known、不落地，也不扩大后续可见范围。
    internal async ValueTask<bool> SendActorNoticeAsync(Guid owner,ushort actor,GameSession viewer,
        byte[] notice,CancellationToken token)
    {
        Peer target;
        ushort viewerActor;
        int channel;
        byte[]? profile=null;
        Task reservation;
        await _gate.WaitAsync(token);
        try
        {
            if(FindActor(actor) is not {} source||source.Id!=owner||!Online(source)
                ||!_peers.TryGetValue(viewer.Id,out var peer)||!Online(peer))return false;
            target=peer;
            viewerActor=target.Actor;
            channel=target.ChannelId;
            if(source!=target)
            {
                if(target.Actor==actor||target.Known.Any(k=>k.Key!=owner&&k.Value.Actor==actor))return false;
                if(target.Known.TryGetValue(owner,out var known))
                {
                    if(known.Actor!=actor)return false;
                }
                else profile=source.Profile;
            }
            // 在检查 Known 的同一临界区排队，实际等待和出站在世界锁外完成。
            reservation=target.ActorFrames.WaitAsync(token);
        }
        finally{_gate.Release();}
        await reservation;
        try
        {
            if(target.Closed||target.Actor!=viewerActor||target.ChannelId!=channel
                ||!SessionCurrent(viewer,viewerActor,channel))return false;
            await SendNoticeFramesAsync(target.Send,actor,profile,notice,token);
            return true;
        }
        finally{target.ActorFrames.Release();}
    }

    internal static async ValueTask SendNoticeFramesAsync(Func<byte[],CancellationToken,ValueTask> send,
        ushort actor,byte[]? profile,byte[] notice,CancellationToken token)
    {
        if(profile is null){await send(notice,token);return;}
        await send(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,0,profile),token);
        try{await send(notice,token);}
        finally
        {
            // 即使公告被取消，也尽量撤掉已发送的临时资料。
            using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await send(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                LocalPartyWorldPackets.ActorRemoveOpcode,0,ActorBody(actor)),cleanup.Token);
        }
    }
}
