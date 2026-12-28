using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Preserve native new-item markers when a committed acquisition refreshes inventory.</summary>
public static class LocalInventoryAcquisitionModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer}
                ?new(route.Key,new Handler(route.Value)):route;
    }
    private sealed class Handler(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            // C862 是客户端主动要求纠正整份背包，不能用新增物品的增量替代。
            if(before is null||packet.Opcode==862)return await inner.HandleAsync(packet,context,token);
            // This baseline belongs only to this serial request. No second
            // inventory owner or cross-request delivery cache is introduced.
            var projected=before;
            return await inner.HandleAsync(packet,context with {SendAsync=Send},token);
            async ValueTask Send(byte[] frame,CancellationToken cancellation)
            {
                // PacketCodec writes class and little-endian opcode before the socket codec runs.
                // Only N13 list 0 can be replaced. ACKs, combat notices, single-slot
                // updates and other lists need no inventory comparison.
                int header=WireRules.HeaderSize(TransportKind.Game,PacketDirection.ServerToClient);
                if(frame is not [0,13,0,..] || frame.Length<=header || frame[header]!=0)
                {await context.SendAsync(frame,cancellation);return;}
                var after=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                if(after is null || !HasAcquisition(before,after))
                {await context.SendAsync(frame,cancellation);return;}
                var wire=PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
                if(wire is {Class:0,Opcode:13,Compressed:false} && wire.Body.Length>0 && wire.Body[0]==0)
                {
                    // Only replace the complete current projection, never a
                    // staged/partial body or a different character's inventory.
                    if(!wire.Body.AsSpan().SequenceEqual(LocalAssetsModule.BagPacket(after)))
                        throw new ProtocolException("Acquisition inventory differs from its committed snapshot");
                    foreach(var body in Delta(projected,after))
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,wire.Sequence,body),cancellation);
                    projected=after; // Advance only after every required send succeeds.
                    return;
                }
                await context.SendAsync(frame,cancellation);
            }
        }
    }
    public static bool HasAcquisition(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        if(before.Owner!=after.Owner || before.Epoch!=after.Epoch || before.CharacterId!=after.CharacterId
            || after.Revision<=before.Revision || before.BagExpansion!=after.BagExpansion)return false;
        if(before.Items==after.Items && before.Weapons==after.Weapons)return false;
        var old=LocalItemRules.All(before);
        var totals=old.GroupBy(row=>row.Template.TemplateId).ToDictionary(g=>g.Key,g=>g.Sum(row=>(long)row.Count));
        var current=LocalItemRules.All(after);
        // Splits, swaps and cargo transfers retain the total and are not awards.
        return current.GroupBy(row=>row.Template.TemplateId)
            .Any(group=>group.Any(row=>row.Location==0)&&group.Sum(row=>(long)row.Count)>totals.GetValueOrDefault(group.Key));
    }
    public static IReadOnlyList<byte[]> Delta(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        var old=LocalItemRules.All(before).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
        var current=LocalItemRules.All(after).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
        var changed=current.Values.Where(row=>!old.TryGetValue(row.Slot,out var prior)||!LocalItemRules.Same(prior,row)).ToArray();
        var replaced=changed.Where(row=>old.TryGetValue(row.Slot,out var prior)
            && (prior.InstanceId!=row.InstanceId || prior.Template.TemplateId!=row.Template.TemplateId)).Select(row=>row.Slot).ToArray();
        var bodies=new List<byte[]>();
        // A consumed box may free the very slot used by its reward. Native N14
        // must remove the old object before inserting the new complete instance.
        if(replaced.Length!=0)bodies.Add(LocalAssetsPackets.OrdinaryBagDelta(null,[],replaced));
        bodies.Add(LocalAssetsPackets.OrdinaryBagDelta(checked((uint)after.Gold),changed.Select(LocalAssetsModule.ItemView).ToArray(),
            old.Keys.Except(current.Keys).ToArray(),checked((uint)after.Coin)));
        return bodies;
    }
}
