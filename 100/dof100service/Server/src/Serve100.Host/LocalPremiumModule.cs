using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPremiumModule
{
    // This is a sent-projection cache, not another account owner. Weak keys retain
    // at most one tiny entry per live session; disconnect releases the session.
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,Func<DateTimeOffset>? clock=null)
    {
        var sent=new ConditionalWeakTable<GameSession,Projection>();
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                ?new(route.Key,new Handler(route.Value,sent,clock??(()=>DateTimeOffset.UtcNow))):route;
    }
    private sealed record Stamp(Guid Owner,long Epoch,int Character,long Deadline,bool Active,bool Duel);
    private sealed class Projection { public Dictionary<byte,Stamp> Last { get; }=[]; }
    private sealed class Handler(IFrameHandler inner,ConditionalWeakTable<GameSession,Projection> sent,Func<DateTimeOffset> clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.Session.Id))
            {sent.Remove(context.Session);return result;}
            bool duel=LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>());
            var projection=sent.GetOrCreateValue(context.Session);
            // C4 时角色物品尚未装入。首次进城完成后补一次 N1755 全表，
            // 即使 C4 的逐条 N66 已经记入缓存，也要让客户端按完整清单恢复。
            bool entered=result.Outcome is "LocalEntryTownReady" or "LocalEntryOculusReady";
            var now=clock();bool snapshot=(packet.Opcode==64||entered)&&Serve100.Protocol.Native.NativeGameCodec.Enabled,changed=false;
            List<(byte Type,ulong Remaining)>? active=null;
            foreach(byte type in new[]{LocalPremiumRules.Conqueror,LocalPremiumRules.SkillMaster,LocalPremiumRules.BlackDiamond,LocalPremiumRules.Growth,LocalPremiumRules.Crystal})
            {
                ulong remaining=duel&&type!=LocalPremiumRules.Crystal?0:LocalPremiumRules.Remaining(account.Premium,type,now);
                if(snapshot&&remaining!=0)(active??=[]).Add((type,remaining));
                long deadline=LocalPremiumRules.Deadline(account.Premium,type);
                var stamp=new Stamp(account.OwnerGuid,account.Epoch,character.Id,deadline,remaining!=0,duel);
                var last=projection.Last.GetValueOrDefault(type);
                if(last==stamp)continue;
                // C4 carries selection. The first subsequent owner input also
                // clears an expired native flag; refunds follow PVF on reconnect.
                if(snapshot&&remaining!=0)changed=true;
                else if(deadline!=0||last is {Active:true})
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,66,packet.Sequence,
                        LocalPremiumPackets.Status(type,remaining)),token);
                projection.Last[type]=stamp;
            }
            if((changed||entered)&&active is not null)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1755,packet.Sequence,
                    LocalPremiumPackets.Active(active)),token);
            return result;
        }
    }
}
