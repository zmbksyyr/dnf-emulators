using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalMythConversionModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        BodyProbes.Register(LocalMythConversionPackets.Opcode,new ParseBodyProbe(body=>LocalMythConversionPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalMythConversionPackets.Opcode),new Convert());
    }
    private sealed class Convert:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte @class,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,@class,opcode,packet.Sequence,body),token);
            var outcome=new LocalMythConversionOutcome("Invalid","请求无效。");
            try
            {
                var request=LocalMythConversionPackets.Read(packet.Body);
                outcome=(await context.Session.SubmitAsync(new LocalMythConversionCommand(request.Slot,request.Template,request.Ticket),token)).Outcome
                    as LocalMythConversionOutcome??outcome;
            }
            catch(ProtocolException){}
            await context.RecordResultAsync("LocalMythConversion"+outcome.Status,$"template={outcome.Template};{outcome.Reason}");
            if(outcome is not {Status:"Applied",Assets:{} assets})
            {
                await Send(1,LocalMythConversionPackets.Opcode,[0,19,0]);
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement("神话变换："+outcome.Reason));
                return new("LocalMythConversion"+outcome.Status,outcome.Reason??"");
            }
            await Send(0,13,LocalAssetsModule.BagPacket(assets));
            await Send(1,LocalMythConversionPackets.Opcode,LocalMythConversionPackets.Converted(outcome.Slot));
            return new("LocalMythConversionApplied",$"template={outcome.Template}");
        }
    }
}
