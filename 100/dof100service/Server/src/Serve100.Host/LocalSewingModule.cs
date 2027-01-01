using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalSewingModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(LocalGmOperatorService? announcements=null)
    {
        BodyProbes.Register(208,new ParseBodyProbe(body=>LocalSewingPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,208),new Handler(announcements));
    }
    private sealed class Handler(LocalGmOperatorService? announcements):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var (action,source,thread)=LocalSewingPackets.Read(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalSewingCommand(packet.Sequence,action,source,thread),token);
            var result=effect.Outcome as LocalSewingOutcome??throw new ProtocolException("C208 omitted its owner result");
            if(result.Status=="LeaseLost")throw new ProtocolException("Sewing owner retired");
            if(result is {Status:"Opened",Assets:{} assets,Account.Selected:{} actor})
            {
                byte[] core=result.Avatar is {} avatar?LocalSpecialAssetsPackets.Core(LocalSpecialAssetsModule.ItemView(avatar)):
                    LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(result.Box! with {Count=1}));
                await Send(1,208,LocalSewingPackets.Opened(action,source,thread,core));
                await Send(0,13,LocalAssetsModule.BagPacket(assets));
                var special=actor.Gameplay.SpecialAssets;
                await Send(0,13,LocalSpecialAssetsPackets.AvatarBag(special.Items.Where(x=>x.Location==1)
                    .Select(LocalSpecialAssetsModule.ItemView).ToArray(),special.AvatarExpansion));
                if(result.Broadcast&&announcements!=null)
                    await announcements.BroadcastNativeNoticeAsync(result.Account,LocalGiftNoticePackets.MultiBox(actor.Id,
                        LocalSewingRules.Machine,result.Avatar?.Template.TemplateId??result.Box!.Template.TemplateId,0),true,token);
            }
            else
            {
                await Send(1,208,LocalSewingPackets.Rejected());
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(result.Reason!));
            }
            return new("LocalSewing"+result.Status,result.Reason);
            ValueTask Send(byte kind,ushort op,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,op,packet.Sequence,body),token);
        }
    }
}
