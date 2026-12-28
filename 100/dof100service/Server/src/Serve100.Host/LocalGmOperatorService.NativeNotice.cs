using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    private readonly ConditionalWeakTable<GameSession,SemaphoreSlim> _noticeQueues=new();

    internal async Task<int> BroadcastNativeNoticeAsync(LocalAccountSnapshot source,byte[] body,bool needsActor,CancellationToken token,bool ownOnly=false)
    {
        if(!needsActor)return await BroadcastWorldAsync(86,body,token);
        if(source.Selected is not {} actor||!_sessions.TryGetValue(source.OwnerGuid,out var sender)
            ||!sender.Snapshot.Active||sender.Snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady} current
            ||current.OwnerGuid!=source.OwnerGuid||current.Selected?.Id!=actor.Id||current.Epoch!=source.Epoch)return 0;
        byte[] notice=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,86,0,body);
        var profile=new Lazy<byte[]>(()=>route?.Invoke(sender) is {} context
            ?LocalActorProjection.Mode0(context,LocalEntryModule.View(actor)):LocalEntryPackets.Mode0(LocalEntryModule.View(actor)));
        int sent=0;
        await Task.WhenAll(_sessions.Values.Select(async session=>
        {
            if(!session.Snapshot.Active||session.Snapshot.Get<LocalAccountSnapshot>() is not
                {Phase:LocalEntryPhase.TownReady,Selected:{} selected} account||account.OwnerGuid!=session.Id)return;
            bool self=session.Id==source.OwnerGuid;
            if(self!=(selected.Id==actor.Id)||ownOnly&&!self)return;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                if(!self&&TownWorld is {} world)
                {
                    if(!await world.SendActorNoticeAsync(source.OwnerGuid,actor.Id,session,notice,timeout.Token))return;
                }
                else
                {
                    if(route?.Invoke(session) is not {} target)return;
                    if(self)await target.SendAsync(notice,timeout.Token);
                    else
                    {
                        var queue=_noticeQueues.GetValue(session,static _=>new SemaphoreSlim(1,1));
                        await queue.WaitAsync(timeout.Token);
                        try
                        {
                            if(session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id!=selected.Id)return;
                            await LocalPartyWorld.SendNoticeFramesAsync(target.SendAsync,actor.Id,profile.Value,notice,timeout.Token);
                        }
                        finally{queue.Release();}
                    }
                }
                Interlocked.Increment(ref sent);
            }
            catch(Exception error) when(!token.IsCancellationRequested){log.LogDebug(error,"NativeNoticeSkipped {Session}",session.Id);}
        }));
        return sent;
    }
}
