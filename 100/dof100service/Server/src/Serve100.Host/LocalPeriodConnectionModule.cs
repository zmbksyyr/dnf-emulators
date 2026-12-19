using System.Buffers.Binary;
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

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        BodyProbes.Register(RequestOpcode,new ParseBodyProbe(body=>LocalPeriodConnectionPackets.ReadRequest(body)));
        RouteKey key=new(TransportKind.Game,PacketDirection.ClientToServer,1,RequestOpcode);
        bool replaced=false;
        foreach(var route in routes)
        {
            if(route.Key==key){yield return new(key,new Handler());replaced=true;}
            else yield return route;
        }
        if(!replaced)yield return new(key,new Handler());
    }

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalPeriodConnectionPackets.ReadRequest(packet.Body);
            if(request.EventId!=LocalPeriodConnectionRules.EventId)
                return new("EventRewardUnhandled",$"op={packet.Opcode};event={request.EventId}");
            LocalPeriodConnectionAction? action=(request.Action,request.Index,request.Value) switch
            {
                (LocalPeriodConnectionRules.QueryAction,0,0)=>LocalPeriodConnectionAction.Query,
                (LocalPeriodConnectionRules.ClickAction,LocalPeriodConnectionRules.SignIndex,0)=>LocalPeriodConnectionAction.Sign,
                (LocalPeriodConnectionRules.ClickAction,LocalPeriodConnectionRules.ClaimFirstIndex,LocalPeriodConnectionRules.ClaimFirstIndex)=>LocalPeriodConnectionAction.ClaimFirst,
                _=>null
            };
            if(action is null)
                return new("LocalPeriodConnectionUnsupported",$"action={request.Action};index={request.Index};value={request.Value}");
            var effect=await context.Session.SubmitAsync(new LocalPeriodConnectionCommand(action.Value),token);
            if(effect.Outcome is not LocalPeriodConnectionOutcome outcome)
                return new("LocalPeriodConnectionFailed","Missing period connection outcome");
            if(action==LocalPeriodConnectionAction.Query)
            {
                if(outcome.Result!=LocalPeriodConnectionStatus.Unchanged)
                    return new("LocalPeriodConnectionRejected",outcome.Reason);
                await Send(1,RequestOpcode,LocalPeriodConnectionPackets.Reply(0,0,0));
                await Send(0,StateOpcode,State(outcome.State));
                return new("LocalPeriodConnection",$"result=Query;signed={outcome.State.SignedCount};seconds={outcome.State.OnlineSeconds}");
            }
            if(outcome.Result is LocalPeriodConnectionStatus.Changed or LocalPeriodConnectionStatus.Replay)
            {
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
        var state=(effect.Outcome as LocalPeriodConnectionOutcome)?.State??LocalPeriodConnectionState.Default;
        return State(state);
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
