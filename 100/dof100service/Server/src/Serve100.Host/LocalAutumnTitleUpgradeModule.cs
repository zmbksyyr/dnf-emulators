using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAutumnTitleUpgradeModule
{
    private const ushort Opcode=LocalAutumnTitleUpgradePackets.Opcode;
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        BodyProbes.Register(Opcode,new ParseBodyProbe(body=>LocalAutumnTitleUpgradePackets.Read(body)));
        foreach(var route in inner)yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,Opcode),new Handler());
    }

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            async ValueTask Reply(byte[] body)
                =>await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,Opcode,packet.Sequence,body),token);
            if(packet.Body.Length!=8)
            {
                await Reply(LocalAutumnTitleUpgradePackets.Rejected());
                return new("LocalAutumnTitleUpgradeRejected","Unsupported cube request shape");
            }
            var (titleSlot,title,cubeSlot)=LocalAutumnTitleUpgradePackets.Read(packet.Body);
            if(LocalAutumnTitleUpgrade.ResultId(title)==0)
            {
                await Reply(LocalAutumnTitleUpgradePackets.Rejected());
                return new("LocalAutumnTitleUpgradeRejected","Not an autumn title");
            }
            var effect=await context.Session.SubmitAsync(new LocalAutumnTitleUpgradeCommand(packet.Sequence,cubeSlot,titleSlot,title),token);
            var result=effect.Outcome as LocalAutumnTitleUpgradeOutcome??throw new ProtocolException("Title upgrade omitted its outcome");
            if(result.LeaseLost)throw new ProtocolException("Title upgrade owner is retired");
            if(result.Result is {} plan)
            {
                var source=LocalItemRules.All(plan.Assets).SingleOrDefault(x=>x.Location==0&&x.Slot==cubeSlot);
                var target=LocalAssetsModule.ItemView(plan.Title);
                var delta=source is null?LocalAssetsPackets.OrdinaryBagDelta(null,[target],[cubeSlot])
                    :LocalAssetsPackets.OrdinaryBagDelta(null,[target,LocalAssetsModule.ItemView(source)],[]);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,delta),token);
                await Reply(LocalAutumnTitleUpgradePackets.Accepted(plan.Title.Template.TemplateId,plan.Title.Slot));
            }
            else await Reply(LocalAutumnTitleUpgradePackets.Rejected());
            string outcome="LocalAutumnTitleUpgrade"+result.Status;
            await context.RecordResultAsync(outcome,System.Text.Json.JsonSerializer.Serialize(new
                {titleSlot,title,cubeSlot,Output=result.Result?.Title.Template.TemplateId,Remaining=result.Result?.Remaining,
                    Revision=result.Assets?.Revision,result.Reason}));
            return new(outcome,result.Reason);
        }
    }
}
