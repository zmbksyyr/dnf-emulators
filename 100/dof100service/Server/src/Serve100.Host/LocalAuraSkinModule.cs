using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;

public static class LocalAuraSkinModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action prepare)
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,857),new Handler(prepare));}
    private sealed class Handler(Action prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalAuraSkinPackets.Read(packet.Body);
            try{await Task.Run(prepare,token);}
            catch(InvalidDataException ex)
            {
                await context.RecordResultAsync("LocalAuraSkinRejected",ex.Message);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,857,packet.Sequence,LocalAuraSkinPackets.Rejected(request.Target)),token);
                return new("LocalAuraSkinRejected",ex.Message);
            }
            var result=await context.Session.SubmitAsync(new LocalAuraSkinCommand(packet.Sequence,request.Source,request.Target),token);
            var outcome=result.Outcome as LocalAuraSkinOutcome??throw new ProtocolException("Aura skin owner omitted its result");
            if(outcome.Result==LocalAuraSkinStatus.LeaseLost)throw new ProtocolException("Aura skin account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(outcome.Result==LocalAuraSkinStatus.Used)
            {
                var character=outcome.Account.Selected??throw new ProtocolException("Aura skin committed character is absent");
                var assets=outcome.Assets??throw new ProtocolException("Aura skin committed inventory is absent");
                LocalAssetsRules.Validate(assets,outcome.Account);
                // Native03F85FF0 checks bit3 of the actor's existing equipment-slot mask.
                bodies.Add((0,2,LocalEntryPackets.Mode1(LocalEntryModule.View(character))));
                bodies.Add((1,857,LocalAuraSkinPackets.Accepted(request.Target)));
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
            }
            else bodies.Add((1,857,LocalAuraSkinPackets.Rejected(request.Target)));
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalAuraSkin"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Source,request.Target,outcome.Reason,Unlocked=outcome.Account.Selected?.Gameplay.AuraSkinUnlocked,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalAuraSkin"+outcome.Result,outcome.Reason);
        }
    }
}
