using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

/// <summary>Daily attendance event 2586: first-day claim acknowledgement and S0/2047 status projection.</summary>
public static class LocalDailyAttendanceModule
{
    public const ushort ClaimOpcode=1877,StatusOpcode=2047;
    // The eight-byte prefix is opaque. bytes 8..11 and 12..15 are the two
    // observed first-day status words; all remaining bytes stay zero.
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
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        RouteKey key=new(TransportKind.Game,PacketDirection.ClientToServer,1,ClaimOpcode);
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
            _=LocalDailyAttendancePackets.ReadRequest(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalDailyAttendanceCommand(),token);
            var outcome=effect.Outcome as LocalDailyAttendanceOutcome;
            if(outcome is null
                || outcome.Result is not (LocalDailyAttendanceStatus.Changed or LocalDailyAttendanceStatus.Replay)
                || outcome.Assets is null)
                return new("LocalDailyAttendanceRejected",outcome?.Result.ToString());
            // Only the first committed claim gets the success ACK. A replay
            // acknowledges the valid request and returns the current state
            // without rewriting the receipt.
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,ClaimOpcode,packet.Sequence,
                LocalDailyAttendancePackets.ClaimAck()),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,StatusOpcode,packet.Sequence,
                State(outcome.Assets)),token);
            return new("LocalDailyAttendance",$"result={outcome.Result}");
        }
    }
    /// <summary>
    /// The bootstrap capture places S0/2047 immediately before S0/36. Insert the
    /// projected status there without altering the generated capture templates.
    /// </summary>
    public static NativeFinishedTemplates.Push[] WithBootstrapStatus(NativeFinishedTemplates.Push[] pushes,LocalAssetsSnapshot? assets)
        =>WithBootstrapStatus(pushes,assets,ReferenceEquals(pushes,NativeFinishedTemplates.AfterBootstrap));
    // NativeFinished may first add other bootstrap-only projections (for example
    // S0/1761) before applying the attendance status. The caller passes the
    // original bootstrap classification explicitly so the new array still gets
    // its S0/2047 immediately before S0/36.
    public static NativeFinishedTemplates.Push[] WithBootstrapStatus(NativeFinishedTemplates.Push[] pushes,LocalAssetsSnapshot? assets,bool bootstrap)
    {
        if(!bootstrap)return pushes;
        var source=pushes.Where(p=>p.Opcode!=StatusOpcode).ToArray();
        int at=Array.FindIndex(source,p=>p.Opcode==36);
        if(at<0)return pushes;
        var list=new List<NativeFinishedTemplates.Push>(source.Length+1);
        list.AddRange(source[..at]);
        list.Add(new(StatusOpcode,Convert.ToHexString(State(assets))));
        list.AddRange(source[at..]);
        return [..list];
    }
}
