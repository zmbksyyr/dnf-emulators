using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalGoldenDustModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120})
                yield return new(route.Key,new Handler(route.Value));
            else if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:1443})
                yield return route;
        var prayer=new Handler(null);
        BodyProbes.Register(1443,prayer);
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1443),prayer);
    }

    private sealed class Handler(IFrameHandler? inner):IFrameHandler,IBodyProbe
    {
        // 37.9.13.0 RVA 01998E29..01998E5D copies two i32 slots at +13 into a 21-byte C1443.
        // 01997BB0 and 01997E00 each read eight bytes, after the status byte for S1443.
        public bool Accepts(WirePacket packet)=>inner==null?packet.Body.Length==21:inner is not IBodyProbe p||p.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte cls,ushort op,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
            if(inner==null&&!Accepts(packet))return new("LocalGoldenDustInvalid");
            var routed=inner==null?null:await inner.HandleAsync(packet,context,token);
            if(routed!=null&&routed.Outcome!="LocalEntryTownReady")return routed;
            var request=inner==null?new LocalGoldenDustCommand(packet.Sequence,BitConverter.ToInt32(packet.Body,13),
                BitConverter.ToInt32(packet.Body,17)):new LocalGoldenDustCommand(packet.Sequence,0,0,true);
            var result=(await context.Session.SubmitAsync(request,token)).Outcome as LocalGoldenDustOutcome;
            if(inner==null)
            {
                bool ok=result?.Status=="Saved";
                await Send(1,1443,new PacketWriter().U8(ok?(byte)1:(byte)0).U32(ok?result!.Prize:uint.MaxValue).U32(0).Bytes());
                if(ok)
                {
                    await Send(0,13,LocalAssetsModule.BagPacket(result!.Assets!));
                    if(LocalGoldenDustRules.Milestone(result.Prayers)!=0)
                        foreach(var (opcode,body) in LocalCommerceModule.MailboxProjection(result.Account!))await Send(0,opcode,body);
                }
                else await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(LocalUseItemRules.Notice(result?.Reason)));
            }
            if(result is {Status:"Saved" or "Current"})
                await Send(0,1565,new PacketWriter().U32((uint)result.Prayers).U32(0).Bytes());
            return routed??new("LocalGoldenDust"+(result?.Status??"Unavailable"),result?.Reason);
        }
    }
}
