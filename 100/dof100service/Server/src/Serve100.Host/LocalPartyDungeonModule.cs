using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 普通组队副本的路由外层：C37 全员加载屏障；C39/C45/C46/C117、希洛克守门伤害与半团本动画关闭处理后重放给其他队员。
/// 过门和结算提交后即可投递，重放经 <see cref="LocalPartyWorld.Forwarding"/> 标记避免再次转发。
/// </summary>
public static class LocalPartyDungeonModule
{
    private static readonly HashSet<ushort> Wrapped=[37,39,42,45,46,72,117,132,LocalRaidPackets.SirocoDamageOpcode,LocalRaidPackets.FiendBossOpcode,LocalEvildomWarPackets.MovieClosedOpcode];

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
            if(packet.Opcode==132)
            {
                var cancelled=await inner.HandleAsync(packet,context,token);
                if(cancelled.Outcome=="LocalRevivalReturned")await world.ClosePartySelectorAsync(context.Session,token);
                return cancelled;
            }
            if(packet.Opcode==37&&await world.HoldLoadAsync(context.Session,packet,inner,token))
            {
                await context.RecordResultAsync("LocalPartyDungeonLoadHeld","waiting for every party member to finish loading");
                return new("LocalPartyDungeonLoadHeld","Held until the whole party has loaded");
            }
            // Each Oculus client closes its own movie before submitting its ranked result.
            // Replaying another player's C46 first would freeze the wrong body for this owner.
            if(packet.Opcode==46&&context.Session.Snapshot.Get<LocalDungeonState>() is
                {Definition.Id:LocalOculusRewardRules.Normal,PartyMemberCount:4} runOwner
                &&context.Session.Snapshot.Get<LocalOculusState>() is {Mode:0} party&&party.PartyId==runOwner.RunId)
                return await inner.HandleAsync(packet,context,token);
            if(packet.Opcode==72)
            {
                if(context.Session.Snapshot.Get<LocalDungeonState>() is not {Phase:LocalDungeonPhase.Ready} active
                    ||!LocalRaid.IsGate(active.Gate))return await inner.HandleAsync(packet,context,token);
                var exit=LocalDungeonSettlementPackets.ReadExit(packet.Body,Serve100.Protocol.Native.NativeGameCodec.Enabled);
                var squad=exit.Option==2?await world.LoadedRunAsync(context.Session,token):null;
                async ValueTask Retreat()
                {
                    if(squad!=null)await world.ForwardAsync(context.Session,squad,packet,inner,token);
                    await world.DetachReturningMemberAsync(context.Session,token);
                }
                return await inner.HandleAsync(packet,context with {ForwardPartyTransitionAsync=Retreat},token);
            }
            var before=packet.Opcode==117?context.Session.Snapshot.Get<LocalDungeonPendingConfirmationState>():null;
            // 退出者提交 C42 后先释放留图成员，再向退出者投影城镇。C42 本身不转发。
            if(packet.Opcode==42)
                return await inner.HandleAsync(packet,context with
                    {ForwardPartyTransitionAsync=()=>world.DetachReturningMemberAsync(context.Session,token)},token);
            var run=LocalPartyWorld.Forwarding||packet.Opcode==37?null:await world.LoadedRunAsync(context.Session,token);
            RouteResult result;
            if(run is not null&&packet.Opcode is 45 or 46 or 117)
            {
                // 只在当前请求副本绑定委托，队友信箱仍使用其原有上下文。
                var forwarded=false;
                ValueTask Forward()
                {
                    if(forwarded)return ValueTask.CompletedTask;
                    forwarded=true;
                    return world.ForwardAsync(context.Session,run,packet,inner,token);
                }
                result=await inner.HandleAsync(packet,context with {ForwardPartyTransitionAsync=Forward},token);
                if(forwarded)return result;
            }
            else result=await inner.HandleAsync(packet,context,token);
            if(run is not null&&(Forwardable(packet.Opcode,result.Outcome,before,
                packet.Opcode==117?context.Session.Snapshot.Get<LocalDungeonPendingConfirmationState>():null)
                // 希洛克守门 Boss 的死亡先挂起，等最后一次伤害到了才提交；队友也要先记下这次死亡。
                ||packet.Opcode==39&&result.Outcome=="LocalDungeonCombatDeferred"
                    &&context.Session.Snapshot.Get<LocalDungeonState>() is {PendingSirocoDeath:not null} or {FiendPlanet.PendingDeath:not null}))
                await world.ForwardAsync(context.Session,run,packet,inner,token);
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
        LocalRaidPackets.SirocoDamageOpcode=>outcome=="SirocoDamageAccepted",
        LocalRaidPackets.FiendBossOpcode=>outcome=="FiendBossAccepted",
        LocalEvildomWarPackets.MovieClosedOpcode=>outcome is "LocalEvildomWarMovieClosed" or "LocalExileMovieClosed" or "LocalBlackCrowMovieClosed",
        117=>outcome=="LocalDungeonSettlementEntered"||
            outcome=="LocalDungeonSettlementPendingConfirmation"&&after is {Confirmations.IsDefaultOrEmpty:false}
            &&!ReferenceEquals(before,after),
        _=>false
    };
}
