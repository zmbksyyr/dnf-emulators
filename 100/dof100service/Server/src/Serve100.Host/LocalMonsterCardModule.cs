using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalMonsterCardModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        BodyProbes.Register(LocalMonsterCardPackets.Upgrade,new ParseBodyProbe(body=>LocalMonsterCardPackets.Read(body)));
        BodyProbes.Register(LocalMonsterCardPackets.Bind,new ParseBodyProbe(body=>LocalMonsterCardPackets.ReadBind(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalMonsterCardPackets.Upgrade),new Handler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalMonsterCardPackets.Bind),new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte kind,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body),token);
            (ushort Source,ImmutableArray<ushort> Picks) request;
            bool bind=packet.Opcode==LocalMonsterCardPackets.Bind;
            try{request=bind?LocalMonsterCardPackets.ReadBind(packet.Body):LocalMonsterCardPackets.Read(packet.Body);}
            catch(ProtocolException ex)
            {
                await Send(1,packet.Opcode,LocalEntryPackets.Failure(19));
                return new("LocalMonsterCardRejected",ex.Message);
            }
            var effect=await context.Session.SubmitAsync(new LocalMonsterCardCommand(packet.Sequence,request.Source,request.Picks){Bind=bind},token);
            var result=effect.Outcome as LocalMonsterCardOutcome??throw new ProtocolException("Monster card outcome missing");
            if(result.Result==LocalMonsterCardStatus.LeaseLost)throw new ProtocolException("Monster card owner retired");
            if(result.Plan is {} plan)
            {
                var slots=request.Picks.Append(request.Source).Append(plan.Slot).Distinct().Order().ToArray();
                var changed=plan.Assets.Items.Where(x=>x.Location==0&&slots.Contains(x.Slot)).OrderBy(x=>x.Slot).ToArray();
                var cleared=slots.Except(changed.Select(x=>x.Slot)).ToArray();
                await Send(1,packet.Opcode,bind
                    ?LocalMonsterCardPackets.Bound(request.Source,request.Picks,plan.Slot,plan.Card,
                        changed.Single(x=>x.Slot==plan.Slot).Count,plan.Stage,plan.Success)
                    :LocalMonsterCardPackets.Upgraded(plan.Success,plan.Card,plan.Stage));
                await Send(0,14,LocalAssetsPackets.OrdinaryBagDelta(null,changed.Select(LocalAssetsModule.ItemView).ToArray(),cleared,null));
            }
            else
            {
                // C595: max-stage/guaranteed target is native error 13; missing/invalid
                // material or source is the generic 19. C406 empty probes are also 19.
                // Error 20 has no client message and surfaces as "undefined error".
                ushort error=packet.Opcode==LocalMonsterCardPackets.Upgrade
                    &&result.Reason==LocalMonsterCardRules.MaxStageReason?(ushort)13:(ushort)19;
                await Send(1,packet.Opcode,LocalEntryPackets.Failure((byte)error));
                if(result.Result==LocalMonsterCardStatus.Replay&&result.Assets is {} current)await Send(0,13,LocalAssetsModule.BagPacket(current));
                if(bind&&result.Reason==LocalMonsterCardRules.TowerUnavailable)
                    await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(LocalMonsterCardRules.TowerUnavailable));
            }
            await context.RecordResultAsync("LocalMonsterCard"+result.Result,
                $"Source={request.Source} Picks={request.Picks.Length} Card={result.Plan?.Card} Stage={result.Plan?.Stage} Success={result.Plan?.Success} {result.Reason}");
            return new("LocalMonsterCard"+result.Result,result.Reason);
        }
    }
}
