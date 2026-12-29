using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalFavorModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:4}
                ?new(route.Key,new Handler(route.Value)):route;
        BodyProbes.Register(806,new ParseBodyProbe(body=>LocalFavorPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,806),new Handler(null));
    }

    private sealed class Handler(IFrameHandler? inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)
        {
            if(inner!=null)return inner is not IBodyProbe probe||probe.Accepts(packet);
            try{LocalFavorPackets.Read(packet.Body);return true;}catch(ProtocolException){return false;}
        }
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte cls,ushort op,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
            ValueTask List(LocalFavorOutcome result)=>Send(0,733,LocalFavorPackets.List(result.Rows.Select(r=>
                (r.Npc,r.Points,r.Count(result.Day),r.Colors.ToArray())).ToArray()));
            if(inner!=null)
            {
                var entry=await inner.HandleAsync(packet,context,token);
                if(entry.Outcome=="LocalEntrySelected"&&(await context.Session.SubmitAsync(new LocalFavorCommand(packet.Sequence),token)).Outcome
                    is LocalFavorOutcome {Status:"Restored"} state)await List(state);
                return entry;
            }
            LocalFavorCommand request;
            try
            {
                var op=LocalFavorPackets.Read(packet.Body);
                request=new(packet.Sequence,op.Npc,op.Action,op.Slot,[..op.Colors]);
            }
            catch(ProtocolException ex)
            {
                await Send(1,806,LocalEntryPackets.Failure(1));
                return new("LocalFavorRejected",ex.Message);
            }
            var outcome=(LocalFavorOutcome)(await context.Session.SubmitAsync(request,token)).Outcome!;
            if(outcome.Status=="Lease")throw new ProtocolException("NPC favor owner retired");
            if(outcome.Plan is not {} plan)
            {
                await Send(1,806,LocalEntryPackets.Failure(outcome.Error));
                if(!outcome.Rows.IsDefault)await List(outcome);
                return new("LocalFavor"+outcome.Status,outcome.Reason);
            }
            if(request.Action==1)await Send(1,806,new PacketWriter().U8(1).Raw(packet.Body).Bytes());
            else
            {
                var row=plan.Current;
                await Send(1,806,LocalFavorPackets.Gift(request.Action,row.Npc,plan.Delta,row.Points,row.Given));
                var remaining=LocalItemRules.All(outcome.Assets!).SingleOrDefault(r=>r.Location==0&&r.Slot==request.Slot);
                await Send(0,14,LocalAssetsPackets.OrdinaryBagDelta(null,remaining is null?[]:[LocalAssetsModule.ItemView(remaining)],
                    remaining is null?[request.Slot]:[]));
                if(!plan.Challenges.IsEmpty&&(await context.Session.SubmitAsync(new LocalAdventureCommand(1468),token)).Outcome
                    is LocalAdventureOutcome {Accepted:true,Profile:{} profile,Challenges.Length:>0} adventure)
                    await Send(0,1763,LocalAdventureModule.ChallengeBody(adventure.Account,profile,adventure.Challenges));
            }
            return new("LocalFavorApplied");
        }
    }
}
