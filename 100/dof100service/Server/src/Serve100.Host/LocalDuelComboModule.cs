using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalDuelComboModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
                ?new(route.Key,new Handler(route.Value)):route;
        BodyProbes.Register(403,new ParseBodyProbe(body=>LocalDuelComboPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,403),new Handler(null));
    }
    private sealed class Handler(IFrameHandler? inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)
        {
            if(inner!=null)return inner is not IBodyProbe probe||probe.Accepts(packet);
            try{LocalDuelComboPackets.Read(packet.Body);return true;}catch(ProtocolException){return false;}
        }
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte cls,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
            if(inner!=null)
            {
                var entry=await inner.HandleAsync(packet,context,token);
                if(entry.Outcome=="LocalEntryDuelLoading"&&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} character)
                    await Send(0,671,LocalDuelComboPackets.History(LocalDuelComboRules.Growth(character),LocalDuelComboRules.Completed(character)));
                return entry;
            }
            byte index;
            try{index=LocalDuelComboPackets.Read(packet.Body);}
            catch(ProtocolException ex){await Send(1,403,LocalEntryPackets.Failure(1));return new("LocalDuelComboRejected",ex.Message);}
            var result=(LocalDuelComboOutcome)(await context.Session.SubmitAsync(new LocalDuelComboCommand(index),token)).Outcome!;
            if(result.Status=="Lease")throw new ProtocolException("Combination owner retired");
            await Send(1,403,result.Status is "Saved" or "Replay"?[1,index]:LocalEntryPackets.Failure(1));
            return new("LocalDuelCombo"+result.Status);
        }
    }
}
