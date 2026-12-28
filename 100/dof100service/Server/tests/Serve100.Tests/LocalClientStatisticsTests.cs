using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class LocalClientStatisticsTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Client reports C123 C171 C217 C960 preserve trailing zeroes, no replies and no state changes",Reports);
    }
    private static async Task Reports()
    {
        var previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var handlers=LocalNativeGapModule.Routes([],null).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
            await using var session=new GameSession(4,new FoundationExecutor());
            var initial=session.Snapshot;
            var context=new RouteContext(session,(_,_)=>throw new InvalidOperationException("Statistics sent a reply"),
                (_,_)=>throw new InvalidOperationException("Statistics posted a command"));
            foreach(ushort op in new ushort[]{123,171,217,960})
            {
                byte[] value=new byte[op switch {123=>24,217=>3,960=>23,_=>39}];
                if(op==217)value=[1,39,0];
                if(op==171)value[2]=4;
                var probe=BodyProbes.For(op)!;
                var frames=NativeGameCodec.LengthCandidates(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,7,value));
                var packet=frames.Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer)).First(probe.Accepts);
                Check.Bytes(value,packet.Body);
                Check.Equal("NativeNoReply",(await handlers[op].HandleAsync(packet,context,default)).Outcome);
                Check.True(!probe.Accepts(packet with {Body=value[..^1]}));
                Check.True(!probe.Accepts(packet with {Body=[..value,0]}));
                if(op==217)Check.True(!probe.Accepts(packet with {Body=[2,39,0]}));
                if(op==171)Check.True(!probe.Accepts(packet with {Body=new byte[39]}));
            }
            Check.True(ReferenceEquals(initial,session.Snapshot));
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
