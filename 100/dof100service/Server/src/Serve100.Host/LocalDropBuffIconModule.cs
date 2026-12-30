using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>智慧药水和追击药水的状态图标。剩余次数变化时发 0/473，用完或过期发 0/474。
/// 客户端换城镇、进出副本会清掉图标，场景变化后立即补发，画面加载完再补一次。</summary>
public static class LocalDropBuffIconModule
{
    public const ushort ShowOpcode=473,HideOpcode=474;
    public const int SettleMilliseconds=3000;
    private sealed class Shown
    {
        public (Guid Owner,long Epoch,int Character) Actor;
        public (int Town,Guid? Run) Scene;
        public long Again;
        public ImmutableDictionary<uint,uint> Icons=ImmutableDictionary<uint,uint>.Empty;
    }
    private static readonly ConditionalWeakTable<GameSession,Shown> Sessions=new();

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,Func<long>? clock=null)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer}
                ?new(route.Key,new Handler(route.Value,clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))):route;
    }

    // U8 行数、U32 增益编号、U32 剩余次数、两个空 U32。
    public static byte[] Show(uint buff,uint entries)=>new PacketWriter(17).U8(1).U32(buff).U32(entries).U32(0).U32(0).Bytes();
    public static byte[] Hide(uint buff)=>new PacketWriter(5).U8(1).U32(buff).Bytes();

    private sealed class Handler(IFrameHandler inner,Func<long> clock):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} character} account)return result;
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            if(run is {Phase:LocalDungeonPhase.Selecting or LocalDungeonPhase.Loading})return result;
            (int Town,Guid? Run) scene=(character.Town,run is {Phase:LocalDungeonPhase.Ready}?run.RunId:null);
            var actor=(account.OwnerGuid,account.Epoch,(int)character.Id);
            var shown=Sessions.GetOrCreateValue(context.Session);
            long time=clock();
            var now=LocalWisdomPotionRules.Icons(character.Gameplay,time);
            var bodies=new List<(ushort Opcode,byte[] Body)>();
            lock(shown)
            {
                if(shown.Actor!=actor){shown.Actor=actor;shown.Icons=ImmutableDictionary<uint,uint>.Empty;}
                if(shown.Scene!=scene){shown.Scene=scene;shown.Again=time+SettleMilliseconds;shown.Icons=ImmutableDictionary<uint,uint>.Empty;}
                else if(shown.Again!=0&&time>=shown.Again){shown.Again=0;shown.Icons=ImmutableDictionary<uint,uint>.Empty;}
                foreach(uint gone in shown.Icons.Keys.Where(id=>!now.ContainsKey(id)))bodies.Add((HideOpcode,Hide(gone)));
                foreach(var (id,entries) in now)
                    if(!shown.Icons.TryGetValue(id,out uint old)||old!=entries)bodies.Add((ShowOpcode,Show(id,entries)));
                shown.Icons=now;
            }
            foreach(var (opcode,body) in bodies)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
            return result;
        }
    }
}
