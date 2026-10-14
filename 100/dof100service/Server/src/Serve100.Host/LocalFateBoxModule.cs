using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalFateBoxModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,160),new Handler());
    }
    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalFateBoxPackets.Read(packet.Body);
            await LocalRevivalModule.ProjectionGate.WaitAsync(token);
            try
            {
                var effect=await context.Session.SubmitAsync(new LocalFateBoxCommand(packet.Sequence,request.Slot,request.Count,request.CompleteBody),token);
                if(effect.Outcome is not LocalFateBoxOutcome outcome)throw new ProtocolException("Activity box outcome is unavailable");
                if(outcome.Result==LocalFateBoxStatus.LeaseLost)throw new ProtocolException("Activity box owner is retired");
                (byte Class,ushort Opcode,byte[] Body)[] replies;
                if(outcome.Result is LocalFateBoxStatus.Opened or LocalFateBoxStatus.Replayed)
                {
                    var assets=outcome.Assets??throw new ProtocolException("Activity box omitted committed assets");
                    LocalAssetsRules.Validate(assets,outcome.Account);
                    var ack=(Class:(byte)1,Opcode:(ushort)160,Body:LocalFateBoxPackets.OpenedStackable(outcome.SourceTemplate,outcome.SourceSlot,
                        outcome.Consumed,outcome.RewardTemplate,outcome.RewardCount,outcome.RewardAttachType));
                    var bag=(Class:(byte)0,Opcode:(ushort)13,Body:LocalAssetsModule.BagPacket(assets));
                    // An ordinary child changes only the character bag. Do not
                    // send an unrelated empty45 snapshot while opening it.
                    replies=outcome.RewardCommonInventory?[ack,bag,(0,13,LocalAssetsModule.CommonInventoryPacket(assets))]:[ack,bag];
                }
                else replies=[(1,160,LocalFateBoxPackets.Rejected())];
                // Freeze every packet before sending: COMMIT was already published.
                var frames=replies.Select(reply=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,reply.Class,reply.Opcode,packet.Sequence,reply.Body)).ToArray();
                foreach(var frame in frames)await context.SendAsync(frame,token);
                return new("LocalFateBox"+outcome.Status,outcome.Reason);
            }
            finally{LocalRevivalModule.ProjectionGate.Release();}
        }
    }
}
