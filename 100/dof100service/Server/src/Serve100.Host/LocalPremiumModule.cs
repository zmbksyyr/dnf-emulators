using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPremiumModule
{
    // This is a sent-projection cache, not another account owner. Weak keys retain
    // at most one tiny entry per live session; disconnect releases the session.
    private static readonly ConditionalWeakTable<GameSession,Projection> Sent=new();
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,Func<DateTimeOffset>? clock=null)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                ?new(route.Key,new Handler(route.Value,clock??(()=>DateTimeOffset.UtcNow))):route;
    }
    private sealed record Stamp(Guid Owner,long Epoch,int Character,long Deadline,bool Active,bool Duel);
    private sealed class Projection
    {
        public readonly Dictionary<byte,Stamp> Last=[];
        public readonly SemaphoreSlim Gate=new(1,1);
    }
    private sealed class Handler(IFrameHandler inner,Func<DateTimeOffset> clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            await ProjectAsync(context,packet.Sequence,clock(),token,packet.Opcode==64,
                result.Outcome is "LocalEntryTownReady" or "LocalEntryOculusReady",
                selected:result.Outcome=="LocalEntrySelected");
            return result;
        }
    }

    // 购买、进城、GM 变更共用同一份客户端已接收的状态。N66 负责关闭，N1755 只含有效项。
    internal static async ValueTask ProjectAsync(RouteContext context,ushort sequence,DateTimeOffset now,CancellationToken token,
        bool purchase=false,bool entered=false,LocalAccountPremium? previous=null,bool selected=false)
    {
        var projection=Sent.GetOrCreateValue(context.Session);
        await projection.Gate.WaitAsync(token);
        try
        {
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.Session.Id))
            {projection.Last.Clear();return;}
            bool duel=LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>());
            // 原生 S4 已含有效契约。选角只记录当前状态，避免把历史期限当作在线变更发 N66。
            // 进城后仍用 N1755 同步有效清单。
            bool selectedSnapshot=selected&&Serve100.Protocol.Native.NativeGameCodec.Enabled;
            bool snapshot=(purchase||entered||previous!=null)&&Serve100.Protocol.Native.NativeGameCodec.Enabled,changed=false;
            List<(byte Type,ulong Remaining)>? active=null;
            foreach(byte type in new[]{LocalPremiumRules.Conqueror,LocalPremiumRules.SkillMaster,LocalPremiumRules.BlackDiamond,LocalPremiumRules.Growth,LocalPremiumRules.Crystal})
            {
                ulong remaining=duel&&type!=LocalPremiumRules.Crystal?0:LocalPremiumRules.Remaining(account.Premium,type,now);
                if(snapshot&&remaining!=0)(active??=[]).Add((type,remaining));
                long deadline=LocalPremiumRules.Deadline(account.Premium,type);
                var stamp=new Stamp(account.OwnerGuid,account.Epoch,character.Id,deadline,remaining!=0,duel);
                var last=projection.Last.GetValueOrDefault(type);
                if(last==stamp)continue;
                if(snapshot&&remaining!=0)changed=true;
                else if(!selectedSnapshot&&(deadline!=0||last is {Active:true}||previous!=null&&LocalPremiumRules.Deadline(previous,type)!=0))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,66,sequence,
                        LocalPremiumPackets.Status(type,remaining)),token);
                projection.Last[type]=stamp;
            }
            // FreshRoot PremiumContracts.AddSoloPerks puts S/A exclusively in the unsigned list.
            if(snapshot&&!duel&&LocalPcRoomRules.Tier is 1 or 2)
                (active??=[]).Add(((byte)(127+LocalPcRoomRules.Tier),uint.MaxValue));
            if((changed||entered)&&active is not null)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1755,sequence,
                    LocalPremiumPackets.Active(active)),token);
        }
        finally{projection.Gate.Release();}
    }
}
