using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed class LocalWeiyangCraftHandler(IFrameHandler? ordinary):IFrameHandler
{
    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var body=packet.Body;
        ushort op=packet.Opcode;
        if(ordinary is not null&&(body.Length==0||body[0]!=47&&!(op==19&&(body[0]==48||body.Length>11&&body[11] is 47 or 48))))
            return await ordinary.HandleAsync(packet,context,token);
        LocalWeiyangCraftCommand command;
        try
        {
            if(op==19)
            {
                var move=LocalWeiyangCraftPackets.ReadMove(body);
                command=new(19,[(move.SourceSlot,move.SourceInstance),(move.DestinationSlot,move.DestinationInstance)],List:move.SourceList);
            }
            else if(op==26)
            {
                var request=LocalWeiyangCraftPackets.ReadDisassembly(body);
                // PVF 里带 [disjoint item] 的五个未央 NPC。
                if(request.Npc is not (400001114 or 400001139 or 400001144 or 400001146 or 400001147))return await Reject("Npc");
                command=new(26,request.Slots.Select(slot=>(slot,0u)).ToImmutableArray());
            }
            else
            {
                var request=LocalWeiyangCraftPackets.Read(op,body);
                command=new(op,request.Items.ToImmutableArray(),request.MaterialSlot,request.Mode);
            }
        }
        catch(ProtocolException){return await Reject("Malformed");}

        var response=await context.Session.SubmitAsync(command,token);
        if(response.Outcome is not LocalWeiyangCraftOutcome {Status:"Applied",Assets:{} assets,Change:{} change} outcome)
            return await Reject(response.Outcome?.Status??"Unavailable");
        if(op==19)
        {
            await Ack(LocalAssetsPackets.MoveAccepted(command.List,command.Items[0].Slot,0,command.List,command.Items[1].Slot));
            return new("LocalWeiyangMoved");
        }

        // CN100 234256: removals precede replacements in one N14 per list;
        // C1823 consumes a jade from 47 before updating the compass in 48.
        foreach(byte list in new byte[]{47,48})
        {
            var rows=change.Remove.Where(x=>x.List==list&&!change.Put.Any(y=>y.List==list&&x.Slot==y.Slot))
                .Select(x=>LocalWeiyangCraftPackets.Deleted(x.Slot))
                .Concat(change.Put.Where(x=>x.List==list).Select(x=>x.Core.ToArray())).ToArray();
            if(rows.Length>0)await Notice(14,LocalWeiyangCraftPackets.Delta(list,rows));
        }
        if(op is 26 or 1783 or 1784)await Notice(13,LocalAssetsModule.BagPacket(assets));
        if(op==26)
            await Ack(LocalCommercePackets.Disassembled(47,ushort.MaxValue,command.Items.Select(x=>x.Slot).ToArray(),
                outcome.Grants.Select(g=>(g.Slot,g.TemplateId,g.Granted)).ToArray()));
        else await Ack(LocalWeiyangCraftPackets.Reply(change.Put.Single().Slot));
        return new("LocalWeiyangCrafted",$"op={op}");

        ValueTask Notice(ushort opcode,byte[] payload)=>context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,payload),token);
        ValueTask Ack(byte[] payload)=>context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,op,packet.Sequence,payload),token);
        async ValueTask<RouteResult> Reject(string reason)
        {
            await Ack(op switch
            {
                19=>LocalAssetsPackets.MoveRejected(body[0],body.Length>11?body[11]:body[0]),
                26=>LocalCommercePackets.Rejected(reason=="FullBag"?(ushort)4:(ushort)20),
                _=>LocalWeiyangCraftPackets.Rejected()
            });
            return new("LocalWeiyangCraftRejected",reason);
        }
    }
}
