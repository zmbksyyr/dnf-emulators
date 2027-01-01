using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalFestivalAttendanceModule
{
    // 37.9.13.0 RVA 02A113D0 读取 0x1CB 字节，日签与逐周奖励列留空。
    public static byte[] Weekly(LocalFestivalAttendanceState state,bool eligible)
    {
        var data=new byte[459];
        void Set(int offset,int value)=>BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset),value);
        Set(4,state.Stamps);
        Set(8,state.Claimed);
        Set(0x1b4,state.Proper);
        Set(0x1bc,state.Extra);
        Set(0x1c0,state.Signed?1:0);
        Set(0x1c4,state.Number);
        if(eligible&&state.CanStamp)data[0x1c8]=1;
        if(state.Makeup)data[0x1c9]=1;
        if(eligible&&state.DueMask!=0)data[0x1ca]=1;
        return data;
    }

    // RVA 01CDB5F0 依次读取每日、累计、指定时段与扩展奖励。
    public static byte[] Honey(LocalFestivalAttendanceState state)
    {
        var data=new byte[52];
        BinaryPrimitives.WriteInt32LittleEndian(data,state.Seconds);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(5),state.DailyMask);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(9),state.Days);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14),state.PeriodMask);
        return data;
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        TimeProvider? clock=null)
    {
        BodyProbes.Register(1107,new ParseBodyProbe(body=>
        {
            if(body.Length!=13)throw new ProtocolException("C1107 requires a 13-byte attendance request");
        }));
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 46 or 1715}
                ?new(route.Key,new RefreshHandler(route.Value,clock??TimeProvider.System)):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1107),new StampHandler());
        foreach(var route in LocalMayModule.Routes())yield return route;
    }

    private sealed class StampHandler:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>LocalFestivalAttendanceModule.HandleAsync(packet,context,token);
    }

    private static LocalFestivalAttendanceCommand? Request(ushort opcode,ReadOnlySpan<byte> body)
    {
        if(opcode==1107&&body.Length==13)return new(LocalFestivalAction.Stamp);
        if(opcode==681&&body.Length==16&&BinaryPrimitives.ReadUInt32LittleEndian(body)==2208
            &&body[4..].IndexOfAnyExcept((byte)0)<0)return new(LocalFestivalAction.Total);
        if(opcode!=680||body.Length is not (8 or 12)||BinaryPrimitives.ReadUInt32LittleEndian(body)!=313)return null;
        int group=BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
        if(body.Length==8)return group==0?new():null;
        int slot=BinaryPrimitives.ReadInt32LittleEndian(body[8..]);
        if((uint)slot>=4||group is not (1 or 2))return null;
        return new(group==1?LocalFestivalAction.Daily:LocalFestivalAction.Period,slot);
    }

    private static byte[] Reply(ushort opcode,bool ok)
    {
        if(opcode==1107)return ok?[1,0,0,0,0]:[0,1,0];
        var body=new byte[ok?45:opcode==681?47:7];
        if(ok)body[0]=1;
        else body[1]=19;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(ok?1:3),opcode==680?313u:2208u);
        return body;
    }

    public static async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        if(packet.Opcode==680&&packet.Body.Length>=4&&BinaryPrimitives.ReadUInt32LittleEndian(packet.Body)==322)
        {
            LocalFestivalAttendanceOutcome? made=null;
            int recipe=0,cups=0;
            // 37.9.13.0 C680: 02107146 writes three i32 values, 021D1D17 adds failure count.
            if((packet.Body.Length==12||packet.Body.Length==16&&BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(12))==0)
                &&LocalFestivalCalendar.Active(2347))
            {
                recipe=BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(4));
                cups=BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(8));
                var command=new LocalFestivalAttendanceCommand(LocalFestivalAction.Juice,recipe,cups,packet.Sequence);
                made=(await context.Session.SubmitAsync(command,token)).Outcome as LocalFestivalAttendanceOutcome;
            }
            bool success=made is {Status:"Changed",Assets:not null};
            var reply=Reply(680,success);
            BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(success?1:3),322);
            if(made is {Status:"Changed",Assets:{} assets})
            {
                BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(5),LocalFestivalAttendanceRules.Drink(recipe));
                BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(9),cups);
                BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(13),-1);
                await Send(0,13,LocalAssetsModule.BagPacket(assets));
                foreach(var (op,data) in LocalCommerceModule.MailboxProjection(made.Account))await Send(0,op,data);
            }
            await Send(1,680,reply);
            return new("LocalFestivalAttendance"+(made?.Status??"Invalid"),made?.Reason);
        }
        var request=LocalFestivalCalendar.Active(packet.Opcode==680?(ushort)313:(ushort)2208)?Request(packet.Opcode,packet.Body):null;
        var outcome=request is null?null:(await context.Session.SubmitAsync(request,token)).Outcome as LocalFestivalAttendanceOutcome;
        bool ok=outcome?.Status is "Changed" or "Unchanged";
        if(outcome is {Status:"Changed"})
            foreach(var (opcode,body) in LocalCommerceModule.MailboxProjection(outcome.Account))await Send(0,opcode,body);
        if(outcome?.State is {} card&&packet.Opcode!=680)await Send(0,1084,Weekly(card,outcome.Account.Selected?.Level>=17));
        await Send(1,packet.Opcode,Reply(packet.Opcode,ok));
        if(outcome?.State is {} book&&packet.Opcode==680)await Send(0,1294,Honey(book));
        return new("LocalFestivalAttendance"+(outcome?.Status??"Invalid"),request is null?"Invalid attendance request":outcome?.Reason);

        ValueTask Send(byte cls,ushort opcode,byte[] body)
            =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
    }

    private sealed class Projection {public ushort Actor;public long Next;public byte[]? Last;public int Active;}
    private static readonly ConditionalWeakTable<GameSession,Projection> Sent=new();

    private sealed class RefreshHandler(IFrameHandler inner,TimeProvider clock):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            bool entry=packet.Opcode==120&&result.Outcome=="LocalEntryTownReady";
            bool clear=packet.Opcode==46&&result.Outcome=="LocalDungeonSettlementCompleted";
            if(!entry&&!clear&&!(packet.Opcode==1715&&result.Outcome=="LocalPing"))return result;
            var snapshot=context.Session.Snapshot;
            if(snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} actor}
                ||snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel)return result;
            if(clear&&LocalFestivalCalendar.Active(374))
            {
                var progress=await LocalProperDungeonModule.BootstrapAsync(context.Session,token);
                if(progress.Length!=0)await Send(1616,progress);
            }
            var last=Sent.GetOrCreateValue(context.Session);
            long now=clock.GetUtcNow().ToUnixTimeSeconds();
            bool weekly=LocalFestivalCalendar.Active(2208,now),honey=LocalFestivalCalendar.Active(313,now);
            bool juice=LocalFestivalCalendar.Active(2347,now);
            bool preview=LocalFestivalCalendar.Active(320,now),flower=LocalFestivalCalendar.Active(2370,now);
            // A newly opened fruit machine must wake even when honey time is capped until 06:00.
            int active=(weekly?1:0)|(honey?2:0)|(juice?4:0)|(preview?8:0)|(flower?16:0);
            if(!entry&&!clear&&actor.Id==last.Actor&&now<last.Next&&active==last.Active)return result;
            if(active!=last.Active){last.Next=0;last.Active=active;}
            if(!weekly&&!honey&&!juice&&!preview&&!flower)return result;
            var effect=await context.Session.SubmitAsync(new LocalFestivalAttendanceCommand(
                juice?LocalFestivalAction.Fruit:LocalFestivalAction.Query),token);
            if(effect.Outcome is not LocalFestivalAttendanceOutcome {Status:"Unchanged" or "Changed",State:{} state} outcome
                ||outcome.Account.Selected?.Id!=actor.Id)return result;
            if(outcome.Status=="Changed")
                foreach(var (opcode,data) in LocalCommerceModule.MailboxProjection(outcome.Account))await Send(opcode,data);
            byte[] body=Weekly(state,actor.Level>=17);
            if(weekly&&(entry||last.Last is null||!last.Last.AsSpan().SequenceEqual(body)))await Send(1084,body);
            last.Last=weekly?body:null;
            if(flower&&(entry||clear||last.Next==0))await Send(1198,LocalMayModule.Flower(state));
            if(preview&&(entry||last.Next==0))await Send(1340,[(byte)(state.Day==state.BladePreviewDay?1:0)]);
            if(!clear||now>=last.Next)
            {
                if(honey)await Send(1294,Honey(state));
                last.Actor=actor.Id;
                last.Next=(state.Day+1L)*86400-7200;
                if(honey&&state.Seconds<7200)last.Next=Math.Min(last.Next,now+Math.Min(60,1800-state.Seconds%1800));
                if(juice&&state.FruitSeconds<7200)last.Next=Math.Min(last.Next,now+1800-state.FruitSeconds%1800);
            }
            return result;
            ValueTask Send(ushort opcode,byte[] data)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,data),token);
        }
    }
}
