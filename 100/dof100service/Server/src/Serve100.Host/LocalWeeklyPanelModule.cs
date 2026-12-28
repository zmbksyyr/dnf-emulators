using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalWeeklyPanelModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:4}
                ?new(route.Key,new Handler(route.Value)):route;
        foreach(ushort op in new ushort[]{781,782,783})
        {
            BodyProbes.Register(op,new ParseBodyProbe(body=>LocalWeeklyPanelPackets.Read(op,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(null));
        }
    }
    private sealed class Handler(IFrameHandler? inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)
        {
            if(inner!=null)return inner is not IBodyProbe probe||probe.Accepts(packet);
            try{LocalWeeklyPanelPackets.Read(packet.Opcode,packet.Body);return true;}catch(ProtocolException){return false;}
        }
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte cls,ushort op,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
            if(inner!=null)
            {
                var login=await inner.HandleAsync(packet,context,token);
                if(login.Outcome=="LocalEntrySelected"&&(await context.Session.SubmitAsync(new LocalWeeklyPanelCommand(4,[],[]),token)).Outcome
                    is LocalWeeklyPanelResult {Status:"Restored"} view)
                {
                    await Send(0,707,[]);
                    await Send(0,708,view.Selection.ToArray());
                }
                return login;
            }
            ushort opcode=packet.Opcode;
            byte region=packet.Body.Length>0?packet.Body[0]:(byte)0;
            async ValueTask<RouteResult> Fail()
            {
                byte[] error=LocalEntryPackets.Failure(1);
                await Send(1,opcode,opcode==782?[..error,region,packet.Body.Length>1?packet.Body[1]:(byte)28,0]:error);
                return new("WeeklyPanelRejected");
            }
            try
            {
                var names=LocalWeeklyPanelPackets.Read(opcode,packet.Body);
                var request=new LocalWeeklyPanelCommand(opcode,[..names],opcode==783?[..packet.Body]:[]);
                var result=(LocalWeeklyPanelResult)(await context.Session.SubmitAsync(request,token)).Outcome!;
                switch(result.Status)
                {
                    case "Roster":
                        await Send(0,705,LocalWeeklyPanelPackets.Roster(region,result.Members.Select(m=>
                            (m.Actor.Name,m.Selected,m.Actor.Level,m.Actor.Job,m.Actor.Gameplay.Progression.GrowType)).ToArray()));
                        break;
                    case "Counts":
                        var counts=LocalWeeklyPanelPackets.Counts(region,result.Members.Select(m=>
                            (m.Actor.Name,m.Counts.Select(c=>(c.Column,c.Week,c.Day)).ToArray())).ToArray());
                        await Send(1,782,[1]);await Send(0,706,counts);
                        break;
                    case "Saved":await Send(0,708,result.Selection.ToArray());break;
                    default:return await Fail();
                }
                return new("WeeklyPanel"+result.Status);
            }
            catch(ProtocolException){return await Fail();}
        }
    }
}
