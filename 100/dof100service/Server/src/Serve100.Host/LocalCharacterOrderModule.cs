using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>选角界面换位 C1/295：解析、交给会话执行，回 8 字节结果。</summary>
public static class LocalCharacterOrderModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:LocalCharacterOrderPackets.Opcode})
                yield return route;
        var handler=new Handler();
        BodyProbes.Register(LocalCharacterOrderPackets.Opcode,handler);
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalCharacterOrderPackets.Opcode),handler);
    }
    private sealed class Handler:IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)
        {
            try{LocalCharacterOrderPackets.Read(packet.Body);return true;}
            catch(ProtocolException){return false;}
        }
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalCharacterOrderPackets.Read(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalCharacterOrderCommand(packet.Sequence,request.Swap,request.Before,
                request.SourceFixed,request.Source,request.TargetFixed,request.Target),token);
            var outcome=result.Outcome as LocalCharacterOrderOutcome??throw new ProtocolException("Character order owner omitted its outcome");
            if(outcome.Result==LocalCharacterOrderStatus.LeaseLost)throw new ProtocolException("Character order owner has retired");
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalCharacterOrderPackets.Opcode,packet.Sequence,
                LocalCharacterOrderPackets.Reply(outcome.Success)),token);
            await context.RecordResultAsync("LocalCharacterOrder"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Swap,request.Before,request.SourceFixed,request.Source,request.TargetFixed,request.Target,outcome.Reason,
                    Order=outcome.Account.Characters.Select(c=>c.Id).ToArray()}));
            return new("LocalCharacterOrder"+outcome.Result,outcome.Reason);
        }
    }
}
