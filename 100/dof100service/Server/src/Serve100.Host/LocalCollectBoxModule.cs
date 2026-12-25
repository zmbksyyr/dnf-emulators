using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalCollectBoxModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
                ?new(route.Key,new Login(route.Value)):route;
        foreach(ushort op in new ushort[]{1015,1016,1017,1018})
        {
            BodyProbes.Register(op,new ParseBodyProbe(body=>LocalCollectBoxPackets.Read(op,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Change());
        }
    }
    private static ValueTask Send(RouteContext context,WirePacket packet,byte cls,ushort op,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
    private static ValueTask Page(RouteContext context,WirePacket packet,LocalCollectBoxState state,byte group,CancellationToken token)
        =>Send(context,packet,0,1018,LocalCollectBoxPackets.Page(group,state.Selected==group,state.Pages[group]),token);
    private sealed class Login(IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome!="LocalEntryTownReady")return result;
            if((await context.Session.SubmitAsync(new LocalCollectBoxCommand(LocalCollectBoxAction.Restore),token)).Outcome
                is not LocalCollectBoxOutcome {Status:"Restored",State:{} state})return result;
            // 空页同样覆盖，避免换角残留。最后一页还原此角色的选中状态。
            foreach(byte group in state.Pages.Keys.Order())
                if(group!=state.Selected)await Page(context,packet,state,group,token);
            await Page(context,packet,state,state.Selected,token);
            return result;
        }
    }
    private sealed class Change:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ushort op=packet.Opcode;
            (byte Group,ushort Slot,uint Item) request;
            try{request=LocalCollectBoxPackets.Read(op,packet.Body);}
            catch(ProtocolException ex)
            {
                await Send(context,packet,1,op,LocalCollectBoxPackets.Ack(op,0,false),token);
                return new("LocalCollectBoxRejected",ex.Message);
            }
            var action=op switch {1015=>LocalCollectBoxAction.Select,1016=>LocalCollectBoxAction.Insert,
                1017=>LocalCollectBoxAction.Remove,_=>LocalCollectBoxAction.Extend};
            var command=new LocalCollectBoxCommand(action,request.Group,request.Slot,request.Item);
            var outcome=(await context.Session.SubmitAsync(command,token)).Outcome as LocalCollectBoxOutcome??new("Unavailable");
            if(outcome.Status=="Lease")throw new ProtocolException("Collection lease retired");
            bool ok=outcome.Status=="Applied";
            await Send(context,packet,1,op,LocalCollectBoxPackets.Ack(op,request.Group,ok),token);
            if(ok&&op!=1015)await Send(context,packet,0,13,LocalAssetsModule.BagPacket(outcome.Assets!),token);
            if(outcome.State is {} state)await Page(context,packet,state,state.Selected,token);
            if(!ok&&outcome.Reason is {Length:>0} message)
                await Send(context,packet,0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(message),token);
            return new("LocalCollectBox"+outcome.Status,outcome.Reason);
        }
    }
}
