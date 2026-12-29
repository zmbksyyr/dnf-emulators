using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

// "周末累计在线得好礼 / 悠然的冒险签到" (event 387).
// S0/1761 is the 24-byte status: reached mask, next sign ordinal (byte),
// current online seconds, accumulated-reward reached mask and claimed mask.
// The five captured states are in PeriodConnection.md.
public static class LocalPeriodConnectionModule
{
    public const ushort RequestOpcode=LocalPeriodConnectionPackets.Opcode,StateOpcode=1761;
    public static byte[] State(LocalPeriodConnectionState state)
    {
        var body=new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0),unchecked(state.ReachedMask<<1));
        body[4]=(byte)Math.Min(state.SignedCount+1,(uint)byte.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5),checked((uint)state.OnlineSeconds));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(9),LocalPeriodConnectionRules.AccumulatedReachedMask(state.SignedCount));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),state.ClaimedMask);
        return body;
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,TimeProvider? time=null)
    {
        var clock=time??TimeProvider.System;
        BodyProbes.Register(RequestOpcode,new ParseBodyProbe(body=>LocalPeriodConnectionPackets.ReadRequest(body)));
        RouteKey key=new(TransportKind.Game,PacketDirection.ClientToServer,1,RequestOpcode);
        bool replaced=false;
        foreach(var route in routes)
        {
            if(route.Key==key){yield return new(key,new Handler(clock));replaced=true;}
            else if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:46 or 1715})
                yield return new(route.Key,new RefreshHandler(route.Value,clock));
            else yield return route;
        }
        if(!replaced)yield return new(key,new Handler(clock));
    }

    // 登录或查询后只在新结算、到达阈值或跨周时重读。心跳本身不落库、不发奖。
    private sealed class Projection
    {
        public ushort Actor;
        public long Week,Next;
        public uint Reached;
        public string Version="";
    }
    private static readonly ConditionalWeakTable<GameSession,Projection> Sent=new();
    private static void Observe(GameSession session,LocalPeriodConnectionOutcome outcome,TimeProvider clock)
    {
        if(outcome.Account.Selected is not {} actor||outcome.Result==LocalPeriodConnectionStatus.Invalid)return;
        var state=outcome.State;
        var last=Sent.GetOrCreateValue(session);
        var now=clock.GetUtcNow().ToUnixTimeSeconds();
        long next=state.WeekStart>0?state.WeekStart+7*86400:long.MaxValue;
        if(state.LastSignedWeek<state.WeekStart&&state.SignedCount<LocalPeriodConnectionRules.MaximumSigned
            &&state.OnlineSeconds<LocalPeriodConnectionRules.SignSeconds)
            next=Math.Min(next,now+LocalPeriodConnectionRules.SignSeconds-state.OnlineSeconds);
        lock(last)
        {
            last.Actor=actor.Id;
            last.Week=state.WeekStart;
            last.Next=next;
            last.Reached=state.ReachedMask;
            last.Version=state.Version;
        }
    }

    private sealed class RefreshHandler(IFrameHandler inner,TimeProvider clock):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(!LocalFestivalCalendar.Active(387))return result;
            bool clear=packet.Opcode==46&&result.Outcome=="LocalDungeonSettlementCompleted";
            if(!clear&&!(packet.Opcode==1715&&result.Outcome=="LocalPing"))return result;
            var snapshot=context.Session.Snapshot;
            if(snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} actor} account
                ||(!clear&&account.Phase!=LocalEntryPhase.TownReady)
                ||snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel
                ||!Sent.TryGetValue(context.Session,out var last))return result;
            var now=clock.GetUtcNow().ToUnixTimeSeconds();
            lock(last)if(last.Actor!=actor.Id||!clear&&now<last.Next)return result;
            var effect=await context.Session.SubmitAsync(new LocalPeriodConnectionCommand(LocalPeriodConnectionAction.Query),token);
            if(effect.Outcome is not LocalPeriodConnectionOutcome {Result:LocalPeriodConnectionStatus.Unchanged} outcome
                ||outcome.Account.Selected?.Id!=actor.Id)return result;
            var state=outcome.State;
            bool changed;
            lock(last)changed=last.Week!=state.WeekStart||last.Reached!=state.ReachedMask
                ||clear&&last.Version!=state.Version&&state.LastSignedWeek<state.WeekStart;
            if(changed)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,StateOpcode,packet.Sequence,State(state)),token);
            Observe(context.Session,outcome,clock);
            return result;
        }
    }

    private sealed class Handler(TimeProvider clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalPeriodConnectionPackets.ReadRequest(packet.Body);
            if(request.EventId!=LocalPeriodConnectionRules.EventId)
                return new("EventRewardUnhandled",$"op={packet.Opcode};event={request.EventId}");
            LocalPeriodConnectionAction? action=(request.Action,request.Index,request.Value) switch
            {
                (LocalPeriodConnectionRules.QueryAction,0,0)=>LocalPeriodConnectionAction.Query,
                (LocalPeriodConnectionRules.ClickAction,>=1 and <=LocalPeriodConnectionRules.MaximumSigned,0)=>LocalPeriodConnectionAction.Sign,
                (LocalPeriodConnectionRules.ClickAction,>=101 and <=104,_) when request.Value==request.Index
                    =>LocalPeriodConnectionAction.ClaimFirst+(int)(request.Index-101),
                _=>null
            };
            if(action is null)
                return new("LocalPeriodConnectionUnsupported",$"action={request.Action};index={request.Index};value={request.Value}");
            var effect=await context.Session.SubmitAsync(new LocalPeriodConnectionCommand(action.Value,action==LocalPeriodConnectionAction.Sign?request.Index:0),token);
            if(effect.Outcome is not LocalPeriodConnectionOutcome outcome)
                return new("LocalPeriodConnectionFailed","Missing period connection outcome");
            if(action==LocalPeriodConnectionAction.Query)
            {
                if(outcome.Result!=LocalPeriodConnectionStatus.Unchanged)
                    return new("LocalPeriodConnectionRejected",outcome.Reason);
                Observe(context.Session,outcome,clock);
                await Send(1,RequestOpcode,LocalPeriodConnectionPackets.Reply(0,0,0));
                await Send(0,StateOpcode,State(outcome.State));
                return new("LocalPeriodConnection",$"result=Query;signed={outcome.State.SignedCount};seconds={outcome.State.OnlineSeconds}");
            }
            if(outcome.Result is LocalPeriodConnectionStatus.Changed or LocalPeriodConnectionStatus.Replay)
            {
                Observe(context.Session,outcome,clock);
                await Send(1,RequestOpcode,LocalPeriodConnectionPackets.Reply(request.Index,outcome.RewardTemplate,outcome.RewardCount));
                await Send(0,StateOpcode,State(outcome.State));
                return new("LocalPeriodConnection",$"result={outcome.Result};index={request.Index};template={outcome.RewardTemplate};count={outcome.RewardCount}");
            }
            // No 680 failure envelope exists in the captured evidence. Refuse by
            // leaving the wire untouched and recording a diagnostic only.
            return new("LocalPeriodConnectionRejected",outcome.Reason);

            ValueTask Send(byte cls,ushort opcode,byte[]? body=null)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body??[]),token);
        }
    }

    internal static async ValueTask<byte[]> Bootstrap(GameSession session,CancellationToken token)
    {
        var effect=await session.SubmitAsync(new LocalPeriodConnectionCommand(LocalPeriodConnectionAction.Query),token);
        if(effect.Outcome is not LocalPeriodConnectionOutcome outcome)return State(LocalPeriodConnectionState.Default);
        Observe(session,outcome,TimeProvider.System);
        return State(outcome.State);
    }
    // Hosts and focused fixtures that do not install the period-connection
    // executor retain their previous bootstrap frames.
    internal static async ValueTask<byte[]?> TryBootstrap(GameSession session,CancellationToken token)
    {
        try { return await Bootstrap(session,token); }
        catch(NotSupportedException) { return null; }
    }

    // The generated login template predates the enabled activity. Insert the
    // projected S0/1761 where the capture places the activity status, without
    // changing the generated templates; accounts without a selected character
    // keep the old list exactly.
    public static NativeFinishedTemplates.Push[] WithBootstrapStatus(NativeFinishedTemplates.Push[] pushes,LocalAccountSnapshot? account)
    {
        if(!ReferenceEquals(pushes,NativeFinishedTemplates.AfterBootstrap)||account?.Selected is null
            ||pushes.Any(p=>p.Opcode==StateOpcode))return pushes;
        int at=Array.FindIndex(pushes,p=>p.Opcode is 2047 or 36);
        if(at<0)return pushes;
        var list=new List<NativeFinishedTemplates.Push>(pushes.Length+1);
        list.AddRange(pushes[..at]);
        list.Add(new(StateOpcode,""));
        list.AddRange(pushes[at..]);
        return [..list];
    }
}
