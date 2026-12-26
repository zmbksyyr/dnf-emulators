using System.Buffers.Binary;
using System.Text;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalGraveModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143 or 16 or 42 or 132}
                ?new(route.Key,new Handler(route.Value)):route;
        foreach(ushort op in new ushort[]{1892,1893})
        {
            int length=op==1892?0:13;
            BodyProbes.Register(op,new ParseBodyProbe(body=>{if(body.Length!=length)throw new ProtocolException("Grave result size");}));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(null));
        }
    }

    private static void Name(Span<byte> target,string text)=>
        Encoding.UTF8.GetEncoder().Convert(text.AsSpan(),target[..30],true,out _,out _,out _);

    internal static byte[] Roster(LocalGraveBoard board)
    {
        var data=new byte[243];
        for(int i=0;i<board.Members.Length;i++)
        {
            Name(data.AsSpan(i*40),board.Members[i].Name);
            data[i*40+37]=(byte)board.Members[i].Best;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(240),checked((ushort)board.Total));
        data[242]=(byte)board.Previous;
        return data;
    }

    internal static byte[] Stage(string name,LocalGravePrize prize)
    {
        var data=new byte[60];
        Name(data,name);
        data[36]=(byte)prize.Floor;
        data[37]=(byte)prize.Best;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(40),checked((ushort)prize.Total));
        int slot=0;
        void Item(uint id,int amount)
        {
            if(id==0||amount==0)return;
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(42+slot*4),id);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(54+slot*2),checked((ushort)amount));
            slot++;
        }
        Item(LocalGraveRules.Coins,prize.Normal);
        Item(LocalGraveRules.Coins,prize.Bonus);
        Item(prize.Jar,1);
        return data;
    }

    internal static byte[] Score(LocalGraveVisit visit)
    {
        var body=new PacketWriter().U8(1);
        for(byte i=0;i<6;i++)
        {
            int coins=visit.Ranks[i];
            body.U8(coins>0?i:byte.MaxValue).U32(coins>0?LocalGraveRules.Coins:0u).U32((uint)coins);
        }
        return body.Bytes();
    }

    private sealed class Handler(IFrameHandler? inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            var op=packet.Opcode;
            ValueTask Send(byte cls,ushort code,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,code,packet.Sequence,body),token);
            async ValueTask<LocalGraveOutcome?> Request(LocalGraveAction action)
            {
                var result=(await session.SubmitAsync(new LocalGraveCommand(action),token)).Outcome as LocalGraveOutcome;
                if(result is {Mail:>0,Account:{} owner})
                    await LocalCommerceModule.ProjectMailAlarmAsync(context,packet.Sequence,owner,token);
                return result;
            }
            if(inner is null)
            {
                if(packet.Body.Length!=(op==1892?0:13)||
                    await Request(op==1892?LocalGraveAction.End:LocalGraveAction.Score) is not {Accepted:true,Run.GraveVisit:{} visit})
                {
                    await Send(1,op,LocalEntryPackets.Failure(20));
                    return new("LocalGraveRejected");
                }
                await Send(1,op,op==1892?LocalEntryPackets.Ack():Score(visit));
                return new("LocalGraveEnded");
            }
            var old=session.Snapshot.Get<LocalDungeonState>();
            var response=await inner.HandleAsync(packet,context,token);
            var run=session.Snapshot.Get<LocalDungeonState>();
            bool leaving=op is 42 or 132&&old?.GraveEntry is not null&&run?.GraveEntry is null;
            bool entering=op==16&&run?.GraveEntry is not null&&old?.RunId!=run.RunId;
            if((entering||leaving||response.Outcome=="LocalEntryTownReady")
                &&session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {Level:>=100}
                &&await Request(entering?LocalGraveAction.View:LocalGraveAction.Recover) is {Board:{} board})
                await Send(0,2052,Roster(board));
            return response;
        }
    }
}
