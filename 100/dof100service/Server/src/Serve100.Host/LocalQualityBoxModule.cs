using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;
public static class LocalQualityBoxModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalQualityBoxPackets.Opcode),new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalQualityBoxPackets.Read(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalQualityBoxCommand(packet.Sequence,request.TargetSlot,request.TargetTemplate,request.SourceSlot,request.Mode),token);
            var result=effect.Outcome as LocalQualityBoxOutcome??throw new ProtocolException("Quality box owner omitted outcome");
            if(result.Result==LocalQualityBoxStatus.LeaseLost)throw new ProtocolException("Quality box owner is retired");
            bool success=result.Result is LocalQualityBoxStatus.Used or LocalQualityBoxStatus.Replay;
            var body=success&&result.Applied is {} applied?LocalQualityBoxPackets.Accepted(applied.SourceSlot,applied.Remaining):LocalQualityBoxPackets.Rejected();
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,81,packet.Sequence,body),token);
            if(success)
            {
                var assets=result.Assets??throw new ProtocolException("Quality box omitted committed assets");
                var target=LocalItemRules.All(assets).Single(x=>x.Location==0&&x.Slot==request.TargetSlot);
                // Success does not close native UI144. Keep its target object alive.
                byte[] update=LocalAssetsPackets.OrdinaryBagDelta(null,[LocalAssetsModule.ItemView(target)],[]);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,update),token);
            }
            await context.RecordResultAsync("LocalQualityBox"+result.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.TargetSlot,request.TargetTemplate,request.SourceSlot,request.Mode,result.Reason,Revision=result.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalQualityBox"+result.Result,result.Reason);
        }
    }
}
