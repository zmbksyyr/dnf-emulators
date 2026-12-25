using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalOzmaCompoundPackets;

namespace Serve100.Host;

public static class LocalOzmaCompoundModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        BodyProbes.Register(Opcode,new ParseBodyProbe(body=>Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,Opcode),new Handler());
    }
    public static ValueTask RestoreAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {Level:>=100} hero)
            return ValueTask.CompletedTask;
        var draft=hero.Gameplay.OzmaCompound;
        var body=draft!=null&&LocalOzmaCompound.Valid(draft)?State(draft.Result,draft.Excluded.AsSpan()):State();
        return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,StateOpcode,sequence,body),token);
    }

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte kind,ushort code,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,code,packet.Sequence,body),token);
            byte action=packet.Body.Length>1&&packet.Body[1]==1?(byte)1:(byte)0;
            LocalGameplayOutcome? outcome=null;
            try
            {
                var request=Read(packet.Body);
                var effect=await context.Session.SubmitAsync(new LocalOzmaCompoundCommand(request.Action,request.Left,request.Right,request.Excluded),token);
                outcome=effect.Outcome as LocalGameplayOutcome;
            }
            catch(ProtocolException){}
            if(outcome is not {Result:LocalGameplayStatus.Accepted,Assets:{} assets})
            {
                await Send(1,Opcode,Reply(action,0,outcome==null?(ushort)2:(ushort)20));
                await RestoreAsync(context,packet.Sequence,token);
                return new("LocalOzmaCompoundRejected",outcome?.Reason??"Malformed");
            }
            await Send(0,13,LocalAssetsModule.BagPacket(assets));
            await RestoreAsync(context,packet.Sequence,token);
            await Send(1,Opcode,Reply(action,outcome.Remaining));
            return new("LocalOzmaCompoundApplied");
        }
    }
}
