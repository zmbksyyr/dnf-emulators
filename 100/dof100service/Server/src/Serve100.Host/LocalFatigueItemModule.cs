using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalFatigueItemModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,new Handler(route.Value)):route;
    }
    private sealed class Handler(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // Action58 uses the same nineteen-byte source/action envelope.
            // Native039EA3D0 has no action58-specific success tail.
            var use=LocalQuestTicketPackets.Read(packet.Body);
            if(use.Action!=58)return await inner.HandleAsync(packet,context,token);
            if(use.List!=0)throw new ProtocolException("Fatigue item inventory selector is not an ordinary bag");
            var result=await context.Session.SubmitAsync(new LocalFatigueItemCommand(packet.Sequence,use.Slot,use.List,
                use.Reserved,use.Action,use.Argument0,use.Argument1),token);
            var outcome=result.Outcome as LocalFatigueItemOutcome??throw new ProtocolException("Fatigue item owner omitted its result");
            if(outcome.Result==LocalFatigueItemStatus.LeaseLost)throw new ProtocolException("Fatigue item account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,507,outcome.Result==LocalFatigueItemStatus.Used?LocalQuestTicketPackets.Accepted(use):LocalQuestTicketPackets.Rejected(use))};
            if(outcome.Result is LocalFatigueItemStatus.Rejected or LocalFatigueItemStatus.PersistenceFailure)
                bodies.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(LocalUseItemRules.Notice(outcome.Reason))));
            if(outcome.Result is LocalFatigueItemStatus.Used or LocalFatigueItemStatus.Replay)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Fatigue item omitted its committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                bodies.Add((0,36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character))));
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
            }
            // A successful ACK consumes the old native source; send authoritative
            // fatigue and replacement inventory afterwards. Replay never repeats
            // that success callback. Freeze every frame before the first send.
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,
                packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalFatigueItem"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {use.Slot,outcome.Reason,Fatigue=outcome.Account.Selected?.Gameplay.Progression.Fatigue,
                    Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalFatigueItem"+outcome.Result,outcome.Reason);
        }
    }
}
