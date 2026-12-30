using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPcRoomModule
{
    private sealed class Projection
    {
        public ushort Actor;
        public int Tier;
        public long Next;
        public uint Buff;
        public Guid Run;
    }
    private static readonly ConditionalWeakTable<GameSession,Projection> Sent=new();
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        TimeProvider? clock=null)
    {
        clock??=TimeProvider.System;
        foreach(var route in routes)
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 1715 or 42 or 72 or 2})
                yield return new(route.Key,new Handler(route.Value,clock));
            else if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:624 or 1542 or 1629})
                yield return route;
        foreach(ushort op in new ushort[]{624,1542,1629})
        {
            var handler=new Handler(null,clock);
            BodyProbes.Register(op,handler);
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),handler);
        }
    }
    // 04F76780 writes 00 FF for EV228. 021AB0C1 and 021AB0DD send empty requests.
    private sealed class Handler(IFrameHandler? inner,TimeProvider clock):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket p)=>inner!=null?inner is not IBodyProbe probe||probe.Accepts(p):
            p.Opcode==624?p.Body is [0,255]:p.Body.Length==0;
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte cls,ushort op,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
            if(inner==null&&!Accepts(packet))return new("LocalPcRoomInvalid");
            var result=inner==null?null:await inner.HandleAsync(packet,context,token);
            var session=context.Session;
            var stamp=Sent.GetOrCreateValue(session);
            var now=clock.GetUtcNow();
            long seconds=now.ToUnixTimeSeconds();
            int tier=LocalPcRoomRules.Tier;
            if(inner!=null)
            {
                if(session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} actor}||
                    session.Snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel)return result!;
                var run=session.Snapshot.Get<LocalDungeonState>();
                Guid ready=run is {Phase:LocalDungeonPhase.Ready}?run.RunId:Guid.Empty;
                uint buff=ready==Guid.Empty?0u:tier switch {1=>1249u,2=>1250u,_=>0u};
                if(stamp.Buff!=buff||stamp.Run!=ready)
                {
                    if(stamp.Buff!=0)await Send(0,474,LocalPrivilegePackets.BuffRemove(stamp.Buff));
                    if(buff!=0)await Send(0,473,LocalPrivilegePackets.BuffAdd(buff,uint.MaxValue));
                    stamp.Buff=buff;stamp.Run=ready;
                }
                if(packet.Opcode==120&&result?.Outcome!="LocalEntryTownReady")return result!;
                if(packet.Opcode is not (120 or 1715)||tier==0&&stamp.Tier==0
                    ||packet.Opcode==1715&&stamp.Actor==actor.Id&&stamp.Tier==tier&&seconds<stamp.Next)return result!;
            }
            var effect=await session.SubmitAsync(new LocalPcRoomCommand(inner==null?packet.Opcode:(ushort)0),token);
            if(effect.Outcome is not LocalPcRoomOutcome outcome)return result??new("LocalPcRoomUnavailable");
            bool saved=outcome.Status=="Saved";
            if(inner==null&&packet.Opcode is 1542 or 1629)
            {
                bool repeat=packet.Opcode==1542?outcome.Room?.Login==true:outcome.Room?.Rental==true;
                await Send(1,packet.Opcode,saved?[1,0,0,0,0]:[0,19,0,repeat?(byte)1:(byte)3,0,0,0]);
                if(saved)await Send(0,13,LocalAssetsModule.BagPacket(outcome.Assets!));
            }
            if(saved&&packet.Opcode==624)
                foreach(var (opcode,body) in LocalCommerceModule.MailboxProjection(outcome.Account))await Send(0,opcode,body);
            if(outcome.Room is {} state)
            {
                // 网吧等级只在 LocalPremiumModule 的 N1755 下发。N66 将 128 读成 -128。
                if(stamp.Tier!=state.Tier||stamp.Actor!=outcome.Account.Selected!.Id||packet.Opcode==120)
                    await Send(0,1740,[(byte)(state.Tier==1?1:0)]);
                // 本版 N948 的末两字段属于 QQ 六档，与 EV228 四档各自独立。
                int reached=state.Grade?LocalPcRoomRules.ReachedQqStages(state.Seconds):0;
                long remaining=state.Grade&&reached<6?LocalPcRoomRules.QqSeconds[reached]-state.Seconds:0;
                await Send(0,948,new PacketWriter().U32((uint)remaining).U8((byte)reached).U8((byte)state.QqClaimedMask).Bytes());
                await Send(0,1505,[0,0,0,0,(byte)(state.Grade&&!state.Login?0:1)]);
                await Send(0,1627,[(byte)(state.Tier==1&&!state.Rental?0:1)]);
                stamp.Tier=state.Tier;
                stamp.Actor=outcome.Account.Selected!.Id;
                long delay=Math.Min(1800-state.Seconds%1800,86400-(long)now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).TimeOfDay.TotalSeconds);
                stamp.Next=seconds+(remaining>0?Math.Min(delay,remaining):delay);
            }
            return result??new("LocalPcRoom"+outcome.Status,outcome.Reason);
        }
    }
}
