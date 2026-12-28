using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGuildService
{
    private readonly Dictionary<(uint Guild,long Created),ImmutableDictionary<uint,int>> _scrollTotals=[];
    private bool _scrollsReady;

    public async Task RestoreScrollsAsync(SqliteStateStore storage,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            var rows=await storage.ReadGuildScrollsAsync(token);
            _scrollTotals.Clear();
            foreach(var group in rows.GroupBy(r=>(r.Guild,r.Created)))
                _scrollTotals[group.Key]=group.ToImmutableDictionary(r=>r.Gate,r=>r.Count);
            RebuildIndex();
            _scrollsReady=true;
        }
        finally{_gate.Release();}
    }

    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> ScrollRoutes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,new ScrollHandler(this,route.Value)):route;
    }
    private sealed class ScrollHandler(LocalGuildService service,IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body.Length!=19)return await inner.HandleAsync(packet,context,token);
            var request=LocalQuestTicketPackets.Read(packet.Body);
            if(request.Action!=167)return await inner.HandleAsync(packet,context,token);
            var result=await service.UseScrollAsync(context.Session,request,packet.Sequence,token);
            ValueTask Push(byte cls,ushort op,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
            if(result is not {Status:"Applied",Assets:{} assets,Account.Selected:{} actor})
            {
                await Push(1,507,LocalQuestTicketPackets.Rejected(request));
                return new("LocalGuildScrollRejected");
            }
            // 应答时客户端仍读取原卷轴与旧净化值。
            await Push(1,507,LocalQuestTicketPackets.Accepted(request));
            var remaining=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==request.Slot);
            await Push(0,14,remaining==null?LocalAssetsPackets.OrdinaryBagDelta(null,[],[request.Slot])
                :LocalAssetsPackets.OrdinaryBagDelta(null,[LocalAssetsModule.ItemView(remaining)],[]));
            await Push(0,731,service.DungeonProgress(actor.Id));
            return new("LocalGuildScrollApplied");
        }
    }

    private async Task<LocalGuildScrollOutcome?> UseScrollAsync(GameSession session,LocalQuestTicketDto request,ushort sequence,CancellationToken token)
    {
        if(request is not {List:0,Reserved:0,Argument0:0,Argument1:0})return null;
        await _gate.WaitAsync(token);
        try
        {
            var snapshot=session.Snapshot;
            if(!_scrollsReady||snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} actor
                ||snapshot.Get<LocalAssetsSnapshot>() is not {} assets||_registry.Of(actor.Id) is not {} guild)return null;
            var row=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==request.Slot);
            if(row==null)return null;
            uint item=row.Template.TemplateId,gate=LocalGuildScrollExecutor.Gate(item);
            if(gate==0||guild.Dungeon.Gauge(gate,1)<=guild.Dungeon.Gauge(gate))return null;
            var key=(guild.Id,guild.CreatedAt);
            var counts=_scrollTotals.GetValueOrDefault(key)??ImmutableDictionary<uint,int>.Empty;
            var before=new LocalGuildScrollTotal(guild.Id,guild.CreatedAt,gate,counts.GetValueOrDefault(gate));
            var command=new LocalGuildScrollCommand(actor.Id,sequence,request.Slot,item,before);
            var outcome=(await session.SubmitAsync(command,token)).Outcome as LocalGuildScrollOutcome;
            if(outcome?.Status=="Applied")
            {
                _scrollTotals[key]=counts.SetItem(gate,before.Count+1);
                RebuildIndex();
            }
            return outcome;
        }
        finally{_gate.Release();}
    }
}
