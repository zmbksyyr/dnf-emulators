using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

/// <summary>Daily attendance event 2586: C1877 and N2047.</summary>
public static class LocalDailyAttendanceModule
{
    public const ushort ClaimOpcode=1877,StatusOpcode=2047;
    // Legacy single-character database reproduces the original capture.
    private const string Baseline="605B246B0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000";
    public static byte[] State(bool firstDayClaimed)
    {
        var body=Convert.FromHexString(Baseline);
        if(firstDayClaimed)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8),1);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12),1);
        }
        return body;
    }
    public static byte[] State(LocalAssetsSnapshot? assets)=>State(LocalDailyAttendanceRules.FirstDayClaimed(assets));
    // 007D7020 reads 40 bytes. 007D8130 renders the date, zero-based current day,
    // visitor state and 28 individual flags. The decoded retail capture is padded to 48.
    public static byte[] State(LocalDailyAttendanceState state)
    {
        var body=new byte[48];
        BinaryPrimitives.WriteUInt32LittleEndian(body,checked((uint)LocalDailyAttendanceRules.StartTime(state.Start)));
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4),state.InPeriod?state.Day:-1);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8),state.BonusStatus);
        for(int day=0;day<28;day++)body[12+day]=(byte)((state.Claimed>>day)&1);
        return body;
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        RouteKey key=new(TransportKind.Game,PacketDirection.ClientToServer,1,ClaimOpcode);
        BodyProbes.Register(ClaimOpcode,new ParseBodyProbe(body=>
        {
            if(body.Length!=LocalDailyAttendancePackets.RequestLength)throw new ProtocolException("C1877 requires 17 bytes");
            LocalDailyAttendancePackets.ReadRequest(body);
        }));
        bool found=false;
        foreach(var route in routes)
        {
            if(route.Key==key){found=true;yield return new(key,new Handler());}
            else yield return route;
        }
        if(!found)yield return new(key,new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // Protocol rejection happens before any command; malformed or
            // unknown attendance bodies cannot create a receipt.
            var request=LocalDailyAttendancePackets.ReadRequest(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalDailyAttendanceCommand(request.Action==1),token);
            var outcome=effect.Outcome as LocalDailyAttendanceOutcome;
            if(outcome is null
                || outcome.Result is not (LocalDailyAttendanceStatus.Changed or LocalDailyAttendanceStatus.Replay)
                || outcome.Assets is null)
                return new("LocalDailyAttendanceRejected",outcome?.Result.ToString());
            // A replay acknowledges the request without another delivery.
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,ClaimOpcode,packet.Sequence,
                LocalDailyAttendancePackets.ClaimAck()),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,StatusOpcode,packet.Sequence,
                outcome.State is {} state?State(state):State(outcome.Assets)),token);
            if(outcome is {Result:LocalDailyAttendanceStatus.Changed,State:not null})
                foreach(var (opcode,body) in LocalCommerceModule.MailboxProjection(outcome.Account))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
            return new("LocalDailyAttendance",$"result={outcome.Result}");
        }
    }
    /// <summary>
    /// The bootstrap capture places S0/2047 immediately before S0/36. Insert the
    /// projected status there without altering the generated capture templates.
    /// </summary>
    public static NativeFinishedTemplates.Push[] WithBootstrapStatus(NativeFinishedTemplates.Push[] pushes,LocalAssetsSnapshot? assets)
        =>WithBootstrapStatus(pushes,assets,ReferenceEquals(pushes,NativeFinishedTemplates.AfterBootstrap));
    public static async ValueTask<NativeFinishedTemplates.Push[]> WithBootstrapStatusAsync(NativeFinishedTemplates.Push[] pushes,
        GameSession session,CancellationToken token)
    {
        var current=await StatusAsync(session,token);
        return current is null?pushes:Insert(pushes,current);
    }
    internal static async ValueTask<byte[]?> StatusAsync(GameSession session,CancellationToken token)
    {
        try
        {
            var result=await session.SubmitAsync(new LocalDailyAttendanceCommand(Query:true),token);
            if(result.Outcome is LocalDailyAttendanceOutcome {State:{} state})return State(state);
            return result.Outcome is LocalDailyAttendanceOutcome {Result:LocalDailyAttendanceStatus.Replay,Assets:{} assets}
                ?State(assets):null;
        }
        catch(NotSupportedException){return null;}
    }
    // NativeFinished may first add other bootstrap-only projections (for example
    // S0/1761) before applying the attendance status. The caller passes the
    // original bootstrap classification explicitly so the new array still gets
    // its S0/2047 immediately before S0/36.
    public static NativeFinishedTemplates.Push[] WithBootstrapStatus(NativeFinishedTemplates.Push[] pushes,LocalAssetsSnapshot? assets,bool bootstrap)
        =>bootstrap?Insert(pushes,State(assets)):pushes;
    private static NativeFinishedTemplates.Push[] Insert(NativeFinishedTemplates.Push[] pushes,byte[] body)
    {
        var source=pushes.Where(p=>p.Opcode!=StatusOpcode).ToArray();
        int at=Array.FindIndex(source,p=>p.Opcode==36);
        if(at<0)return pushes;
        var list=new List<NativeFinishedTemplates.Push>(source.Length+1);
        list.AddRange(source[..at]);
        list.Add(new(StatusOpcode,Convert.ToHexString(body)));
        list.AddRange(source[at..]);
        return [..list];
    }
}
