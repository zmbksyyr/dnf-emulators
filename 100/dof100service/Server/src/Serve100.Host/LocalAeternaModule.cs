using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAeternaModule
{
    private sealed record View(long Epoch,ushort Character,LocalAeternaField Field);
    private static readonly ConditionalWeakTable<GameSession,View> Views=new();
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,LocalDungeonCatalog catalog)
    {
        foreach(var route in inner)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143 or 36 or 72 or 39})
                yield return new(route.Key,new Handler(catalog,route.Value));
            else yield return route;
        }
        var entry=new Handler(catalog,null);
        BodyProbes.Register(1858,entry);
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1858),entry);
    }

    private sealed class Handler(LocalDungeonCatalog catalog,IFrameHandler? inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is null?packet.Body.Length is 4 or 17:inner is not IBodyProbe p||p.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            ValueTask Send(byte kind,ushort op,byte[] data)
                =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,op,packet.Sequence,data),token);
            async ValueTask<RouteResult> Reject(string reason)
            {
                await Send(1,1858,LocalEntryPackets.Failure(20));
                return new("LocalAeternaRejected",reason);
            }
            if(context.ChannelId!=LocalChannelCatalog.AeternaId)
                return inner is null?await Reject("Channel"):await inner.HandleAsync(packet,context,token);

            var world=catalog.Expedition;
            (byte Level,int Experience) Progress()=>session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets
                ?LocalAeternaEncounter.Progress(assets,world.Required):((byte)1,0);
            var account=session.Snapshot.Get<LocalAccountSnapshot>();
            if(inner is null)
            {
                if(!Accepts(packet)||account?.Selected is not {} c||!Views.TryGetValue(session,out var view)
                    ||view.Character!=c.Id||view.Epoch!=account.Epoch||session.Snapshot.Get<LocalDungeonState>()?.Current(account)==true)
                    return await Reject("Scene");
                var id=BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(packet.Body.Length-4));
                var target=view.Field.Pick(id,c,Progress().Level);
                if(target is null)return await Reject("Point or level");
                var arena=world.Arena(view.Field.Area,target);
                var result=await session.SubmitAsync(new LocalDungeonEnterCommand(arena.Id,true,0)
                    {AeternaEntry=arena,Difficulty=arena.Difficulty},token);
                if(result.Outcome is not LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted} start)
                    return await Reject((result.Outcome as LocalDungeonOutcome)?.Reason??result.Status);
                Views.Remove(session);
                await Send(1,1858,[1,0,0,0,0,255,255,255,255]);
                await Send(0,2013,view.Field.Snapshot(id));
                if(view.Field.HardNotice(id) is {} consumed)await Send(0,2014,consumed);
                await LocalDungeonFlow.SendEntryAsync(start,context,packet.Sequence,false,token);
                return new("LocalAeternaEntered",$"{arena.Id}/{id}/{target.Group}");
            }
            if(packet.Opcode==36&&account?.Selected is {Town:47} from)
            {
                var move=LocalEntryPackets.ReadTownChangeRequest(packet.Body);
                if(move.Town==47&&move.Area!=from.Area&&!world.CanMove((byte)from.Area,move.Area,Progress().Level))
                {
                    await Send(1,36,LocalEntryPackets.TownChangeRejected(move.Town,move.Area));
                    return new("LocalAeternaAreaRejected");
                }
            }
            var prior=session.Snapshot.Get<LocalDungeonState>();
            var routed=await inner.HandleAsync(packet,context,token);
            if(session.Snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} current} owner
                ||!LocalAeternaEncounter.Open(current))return routed;
            var active=session.Snapshot.Get<LocalDungeonState>();
            bool cleared=packet.Opcode==39&&prior is {DungeonCleared:false}&&active is {DungeonCleared:true,Definition.Aeterna:not null};
            if(!cleared&&(packet.Opcode==39||active?.Current(owner)==true))return routed;
            var progress=Progress();
            var profile=new byte[105];
            profile[0]=progress.Level;
            BinaryPrimitives.WriteInt32LittleEndian(profile.AsSpan(1),progress.Experience);
            await Send(0,2015,profile);
            if(cleared)return routed;
            if(!Views.TryGetValue(session,out var visible)||visible.Epoch!=owner.Epoch||visible.Character!=current.Id||visible.Field.Area!=current.Area)
            {
                visible=new(owner.Epoch,current.Id,world.Field((byte)current.Area));
                Views.AddOrUpdate(session,visible);
            }
            await Send(0,2013,visible.Field.Snapshot());
            if(visible.Field.HardNotice() is {} hard)await Send(0,2014,hard);
            return routed;
        }
    }
}
