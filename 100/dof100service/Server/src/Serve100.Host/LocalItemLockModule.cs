using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>物品锁 C1/267、位置锁 C1/705：按成品服样本回 S1，物品锁成功后再推 S0/251 全部锁定列表。</summary>
public static class LocalItemLockModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,
                Opcode:LocalItemLockRules.ProtectOpcode or LocalItemLockRules.PositionOpcode})
                yield return route;
        foreach(ushort op in new[]{LocalItemLockRules.ProtectOpcode,LocalItemLockRules.PositionOpcode})
        {
            var handler=new Handler(op==LocalItemLockRules.PositionOpcode);
            BodyProbes.Register(op,handler);
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),handler);
        }
    }
    public static byte[]? ProtectionsPacket(LocalAssetsSnapshot assets)
    {
        var rows=LocalItemLockRules.Protected(assets).ToArray();
        return rows.Length==0?null:LocalItemLockPackets.Protections(rows);
    }
    private sealed class Handler(bool position):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)
        {
            try{LocalItemLockPackets.Read(packet.Body);return true;}
            catch(ProtocolException){return false;}
        }
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var (list,slot)=LocalItemLockPackets.Read(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalItemLockCommand(list,slot,position,packet.Sequence),token);
            var outcome=effect.Outcome as LocalAssetsOutcome??throw new ProtocolException("Item lock owner omitted its outcome");
            if(outcome.Result==LocalAssetsStatus.LeaseLost)throw new ProtocolException("Item lock owner has retired");
            bool success=outcome.Result==LocalAssetsStatus.Projected&&outcome.Assets is not null;
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
                LocalItemLockPackets.Reply(success,list,slot)),token);
            if(success&&!position&&ProtectionsPacket(outcome.Assets!) is {} protections)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalItemLockRules.ProtectionsOpcode,
                    packet.Sequence,protections),token);
            string name=(position?"LocalPositionLock":"LocalItemLock")+(success?"Accepted":"Rejected");
            await context.RecordResultAsync(name,System.Text.Json.JsonSerializer.Serialize(new{list,slot,outcome.Reason}));
            return new(name,outcome.Reason);
        }
    }
}
