using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 普通组队副本的路由外层：C37 全员加载屏障；C39/C45/C46/C117 处理后重放给其他队员。
/// 内层业务模块不变，重放经 <see cref="LocalPartyWorld.Forwarding"/> 标记避免再次转发。
/// </summary>
public static class LocalPartyDungeonModule
{
    private static readonly HashSet<ushort> Wrapped=[37,39,45,46,117];

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,LocalPartyWorld? world)
    {
        foreach(var route in inner)
        {
            if(world is not null&&route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                &&Wrapped.Contains(route.Key.Opcode))
                yield return new(route.Key,new Handler(route.Value,world));
            else yield return route;
        }
    }

    private sealed class Handler(IFrameHandler inner,LocalPartyWorld world) : IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==37&&await world.HoldLoadAsync(context.Session,packet,inner,token))
            {
                await context.RecordResultAsync("LocalPartyDungeonLoadHeld","waiting for every party member to finish loading");
                return new("LocalPartyDungeonLoadHeld","Held until the whole party has loaded");
            }
            var before=packet.Opcode==117?context.Session.Snapshot.Get<LocalDungeonPendingConfirmationState>():null;
            var result=await inner.HandleAsync(packet,context,token);
            if(!LocalPartyWorld.Forwarding&&Forwardable(packet.Opcode,result.Outcome,before,
                packet.Opcode==117?context.Session.Snapshot.Get<LocalDungeonPendingConfirmationState>():null))
                await world.ForwardAsync(context.Session,packet,inner,token);
            return result;
        }
    }

    // 仅转发本次真正推进的事件。C117 首次暂存和完全重复共用 PendingConfirmation，
    // Game 只在新增确认时发布新的不可变状态。个人重放、失效窗口、普通对象确认均留在本连接。
    private static bool Forwardable(ushort opcode,string outcome,LocalDungeonPendingConfirmationState? before,
        LocalDungeonPendingConfirmationState? after)=>opcode switch
    {
        45=>outcome=="LocalDungeonRoomStarted",
        39=>outcome=="LocalDungeonCombatAccepted",
        46=>outcome=="LocalDungeonSettlementCompleted",
        117=>outcome=="LocalDungeonSettlementEntered"||
            outcome=="LocalDungeonSettlementPendingConfirmation"&&after is {Confirmations.IsDefaultOrEmpty:false}
            &&!ReferenceEquals(before,after),
        _=>false
    };
}
