using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalDanjinModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:680 or 681 or 160 or 208 or 1873})
            {
                var handler=new Handler(route.Value,BodyProbes.For(route.Key.Opcode));
                if(route.Key.Opcode is 680 or 681)BodyProbes.Register(route.Key.Opcode,handler);
                yield return new(route.Key,handler);
            }
            else yield return route;
        }
        var classic=new Handler(null,null);
        BodyProbes.Register(1956,classic);
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1956),classic);
    }
    private static int Id(WirePacket packet)=>packet.Body.Length<4?0:BitConverter.ToInt32(packet.Body);
    private sealed class Handler(IFrameHandler? inner,IBodyProbe? prior):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>(packet.Opcode,Id(packet)) switch
        {
            (1956,_)=>packet.Body.Length==20,
            (680,615)=>packet.Body.Length==12,
            (680,312 or 389)=>packet.Body.Length==8,
            (681,312 or 389 or 615)=>packet.Body.Length==4,
            _=>prior?.Accepts(packet)??false
        };
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ushort op=packet.Opcode;
            var body=packet.Body;
            int id=Id(packet);
            LocalDanjinCommand request;
            RouteResult? original=null;
            if(op==1873)
            {
                original=await inner!.HandleAsync(packet,context,token);
                if(!LocalFestivalCalendar.Active(389)&&!LocalFestivalCalendar.Active(615))return original;
                request=new(0,packet.Sequence,0);
            }
            else if(op==160)
            {
                if(body.Length<2)return await inner!.HandleAsync(packet,context,token);
                ushort slot=BitConverter.ToUInt16(body);
                var bag=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                request=new(160,packet.Sequence,2636,slot);
                if(bag==null||account?.Selected==null||!bag.Current(account)
                    ||!bag.Items.Any(r=>r.Location==0&&r.Slot==slot&&r.Template.TemplateId==LocalDanjinExecutor.Notebook)
                    &&!bag.Receipts.ContainsKey(LocalDanjinExecutor.ReceiptKey(account,request)))
                    return await inner!.HandleAsync(packet,context,token);
                if(body.Length is not (6 or 8)||body.Length==8&&(body[6]!=0||body[7]!=0)
                    ||BitConverter.ToUInt32(body,2) is 0 or >100)
                {
                    await Send(1,op,[0,2,0]);
                    return new("DanjinRejected","Invalid notebook quantity or options");
                }
                request=request with {Count=BitConverter.ToInt32(body,2)};
            }
            else if(op==208)
            {
                var (action,a,b)=LocalSewingPackets.Read(body);
                var bag=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                bool Notebook(ushort slot)=>bag?.Items.Any(r=>r.Location==0&&r.Slot==slot&&r.Template.TemplateId==LocalDanjinExecutor.Notebook)==true;
                if(action!=0||!Notebook(a)&&!Notebook(b))return await inner!.HandleAsync(packet,context,token);
                request=Notebook(a)?new(208,packet.Sequence,2636,a,1,b):new(208,packet.Sequence,2636,b,1,a);
            }
            else if(op==1956)
            {
                if(body.Length!=20||body[13]>1||BitConverter.ToUInt32(body,16)!=LocalDanjinExecutor.JarItem)
                {
                    await Send(1,1956,[0,20,0]);
                    return new("DanjinJarInvalid");
                }
                request=new(1956,packet.Sequence,2636,BitConverter.ToUInt16(body,14),body[13]==0?1:10);
            }
            else if(id is 312 or 389 or 615&&Accepts(packet))
            {
                int slot=op==681?0:id!=615?BitConverter.ToInt32(body,4):BitConverter.ToInt32(body,4)==1?BitConverter.ToInt32(body,8):-1;
                request=new(op,packet.Sequence,(ushort)id,slot);
            }
            else return await inner!.HandleAsync(packet,context,token);
            var effect=await context.Session.SubmitAsync(request,token);
            if(effect.Outcome is not LocalDanjinOutcome result)
                return original??throw new ProtocolException("Missing Danjin result");
            if(result.Status=="LeaseLost")throw new ProtocolException("Danjin owner retired");
            bool ok=result.Status is "Changed" or "View";
            if(op==160)
            {
                uint count=(uint)result.Quantity;
                await Send(1,op,ok?LocalCommercePackets.SelectionBoxOpened(LocalDanjinExecutor.Notebook,(ushort)request.Slot,
                    [new(LocalDanjinExecutor.JarItem,count,1)],count):[0,2,0]);
            }
            else if(op==208)
            {
                var slots=LocalSewingPackets.Read(body);
                await Send(1,op,result.Jar==null?LocalSewingPackets.Rejected():
                    LocalSewingPackets.Opened(0,slots.Source,slots.Thread,
                        LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(result.Jar with {Count=1}))));
            }
            else if(op==1956)await Send(1,op,ok?Classic(result.Draws):[0,20,0]);
            else if(op is 680 or 681)
            {
                if(ok&&op==680&&id==615)
                {
                    await Send(1,680,Reply(1,request.Slot,checked((int)result.Prize),result.Quantity));
                    if(result.Tiers.Length!=0)await Send(1,680,Reply(2,result.Tiers.Length,result.Tiers));
                }
                else await Send(1,op,LocalSideEventsModule.Reply(op,ok,body));
            }
            if(original==null&&!ok&&result.Reason!=null)
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(result.Reason));
            if(result.Assets is {} assets)
            {
                if(request.Event is 615 or 2636)await Send(0,13,LocalAssetsModule.BagPacket(assets));
                if(result.SharedCost)await Send(0,13,LocalAssetsModule.CommonInventoryPacket(assets));
                if(op is not (160 or 208))
                    foreach(var (code,payload) in LocalCommerceModule.MailboxProjection(result.Account))await Send(0,code,payload);
            }
            if(result.State is {} state)
            {
                if(request.Event is 0 or 615&&LocalFestivalCalendar.Active(615))await Send(0,2134,Jars(state));
                if(request.Event is 0 or 312 or 389&&LocalFestivalCalendar.Active(389))
                {
                    await Send(0,1292,Regular(state));
                    await Send(0,1785,Challenges(state));
                }
            }
            return original??new RouteResult("Danjin"+result.Status,result.Detail??result.Reason);
            ValueTask Send(byte kind,ushort code,byte[] payload)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,code,packet.Sequence,payload),token);
        }
    }
    public static byte[] Jars(LocalDanjinState state)
    {
        var w=new PacketWriter(28);
        foreach(uint mask in state.Drawn)w.U32(mask);
        return w.U32(state.FreeDay==state.Day?1u:0u).I32(state.Paid).U32(state.EnergyMask).Bytes();
    }
    public static byte[] Regular(LocalDanjinState state)
    {
        var w=new PacketWriter(37).U8(9);
        for(byte i=0;i<9;i++)w.U8(i).U8((byte)((state.Claimed>>i)&1)).U16((ushort)Math.Min(65535,state.Regular[i]));
        return w.Bytes();
    }
    public static byte[] Challenges(LocalDanjinState state)
    {
        var w=new PacketWriter(78).I32(state.Power).U16(state.Completed);
        for(int i=0;i<12;i++)w.I32(state.Progress[i]).U16((ushort)state.Taken[i]);
        return w.Bytes();
    }
    private static byte[] Reply(int action,int argument,params int[] values)
    {
        var w=new PacketWriter(45).U8(1).I32(615).I32(action).I32(argument);
        foreach(int value in values)w.I32(value);
        return w.Raw(new byte[32-4*values.Length]).Bytes();
    }
    public static byte[] Classic(LocalDanjinDraw[] draws)
    {
        var w=new PacketWriter(176).U8(1).U8(draws.Length==10?(byte)1:(byte)0).U32(0);
        foreach(var row in draws)w.U8(row.Grade).U32(row.Goods).U32(row.Prize).I32(row.GoodsCount).I32(row.PrizeCount);
        return w.Raw(new byte[17*(10-draws.Length)]).Bytes();
    }
}
