using System.Diagnostics;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalMayModule
{
    private sealed record Stamp(Guid Round,long Start);
    private static readonly ConditionalWeakTable<GameSession,Stamp> Started=new();

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort op in new ushort[]{1288,1405})
        {
            var handler=new Handler();
            BodyProbes.Register(op,handler);
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),handler);
        }
    }

    private sealed class Handler:IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>LocalMayModule.Accepts(packet);
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>LocalMayModule.HandleAsync(packet,context,token);
    }

    public static bool Accepts(WirePacket packet)
    {
        var b=packet.Body;
        return packet.Opcode switch
        {
            1288=>b.Length==17&&BitConverter.ToUInt32(b,13)<4,
            1405=>b.Length==0,
            680=>b.Length==8&&BitConverter.ToUInt32(b)==320&&BitConverter.ToInt32(b,4)==0,
            681 when b.Length==4=>BitConverter.ToUInt32(b)==2370,
            681 when b.Length is 12 or 28=>BitConverter.ToUInt32(b)==2637&&BitConverter.ToInt32(b,4) is >=1 and <=5
                &&(BitConverter.ToInt32(b,4)==2)==(b.Length==28)&&BitConverter.ToInt32(b,4)==BitConverter.ToInt32(b,b.Length-4),
            _=>false
        };
    }

    public static byte[] Flower(LocalFestivalAttendanceState s)
    {
        var w=new PacketWriter().U32(2370).U8(0).U32((uint)s.FlowerCount);
        uint Flag(int i)=>LocalFestivalAttendanceRules.BouquetAvailable(s,i)?1u:0u;
        return w.U32(Flag(0)).U32(Flag(1)).U32(Flag(2)).U32((uint)s.FlowerProper).U32(Flag(3))
            .U32(s.FlowerProper>=2&&s.FlowerDay<s.Day&&s.FlowerCount<32?1u:0u)
            .U32((uint)(s.FlowerDay==s.Day?s.FlowerStart:s.FlowerCount)).Bytes();
    }

    public static byte[] Panda(LocalPandaBook p)
    {
        var r=p.Round;
        var w=new PacketWriter().U32((uint)p.Score).U8((byte)(r==null?0:1)).U32(p.Spent?1u:0u)
            .U32((uint)p.Proper).U8((byte)(p.Reset?1:0));
        for(int i=0;i<12;i++)w.U32((uint)(r?.Faces[i]??0)).U32((uint)(r?.Abilities[i]??0))
            .U32(r!=null&&(r.Seen&(1<<i))!=0?1u:0u);
        return w.Bytes();
    }

    public static async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        if(!Accepts(packet))return new("LocalFestivalRejected");
        var b=packet.Body;
        ushort op=packet.Opcode;
        ushort id=op switch {1288=>2370,1405=>320,_=>checked((ushort)BitConverter.ToUInt32(b))};
        int slot=op==1288?BitConverter.ToInt32(b,13):0;
        int action=id==2637?BitConverter.ToInt32(b,4):0;
        var session=context.Session;
        var stamp=Started.TryGetValue(session,out var previous)?previous:null;
        long elapsed=stamp==null?-1:(long)Stopwatch.GetElapsedTime(stamp.Start).TotalMilliseconds;
        LocalPandaMove? move=action switch
        {
            0=>null,
            2=>new(action,elapsed,BitConverter.ToInt32(b,8),BitConverter.ToInt32(b,12),BitConverter.ToInt32(b,16),BitConverter.ToInt32(b,20)),
            _=>new(action,elapsed)
        };
        var request=new LocalFestivalAttendanceCommand(id switch
        {
            320=>LocalFestivalAction.BladePreview,2637=>LocalFestivalAction.Panda,
            _=>op==1288?LocalFestivalAction.Bouquet:LocalFestivalAction.Flower
        },slot,Sequence:packet.Sequence){Move=move,Round=stamp?.Round};
        var outcome=LocalFestivalCalendar.Active(id)?
            (await session.SubmitAsync(request,token)).Outcome as LocalFestivalAttendanceOutcome:null;
        bool ok=outcome?.Status=="Changed";
        if(outcome?.State is {} state)
        {
            if(id==2370)await Send(0,1198,Flower(state));
            if(id==2637)
            {
                if(ok&&action==1&&state.Panda.Round is {} round)
                    Started.AddOrUpdate(session,new(round.Id,Stopwatch.GetTimestamp()));
                if(state.Panda.Round==null)Started.Remove(session);
                await Send(0,2166,Panda(state.Panda));
            }
            if(ok&&(id!=2637||action==2&&state.Panda.Score==6||action==3&&state.Panda.Score is >0 and <6))
                foreach(var (opcode,data) in LocalCommerceModule.MailboxProjection(outcome.Account))await Send(0,opcode,data);
        }
        byte[] reply;
        if(op==1288)reply=ok?[1,0,0,0,0,(byte)slot]:[0,1,0];
        else if(op==1405)reply=ok?[1]:[0,20,0];
        else
        {
            reply=new byte[ok?45:op==681?47:7];
            if(ok)reply[0]=1;else reply[1]=19;
            BitConverter.TryWriteBytes(reply.AsSpan(ok?1:3),(int)id);
            if(ok&&id==2637)b.AsSpan(4,b.Length-8).CopyTo(reply.AsSpan(5));
        }
        await Send(1,op,reply);
        if(id==320&&outcome?.State is {} card)await Send(0,1340,[(byte)(card.BladePreviewDay==card.Day?1:0)]);
        return new("LocalFestivalAttendance"+(outcome?.Status??"Closed"),outcome?.Reason);
        ValueTask Send(byte cls,ushort opcode,byte[] body)=>
            context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
    }
}
