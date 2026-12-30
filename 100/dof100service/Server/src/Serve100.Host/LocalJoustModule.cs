using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalJoustModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,TimeProvider? clock=null)
    {
        IFrameHandler? effects=null;
        foreach(var route in routes)
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:251})
                effects=route.Value;
            else if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:44})
                yield return new(route.Key,new Fireworks(route.Value));
            else if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 1715})
                yield return new(route.Key,new Handler(route.Value,clock));
            else if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:1285 or 1286 or 1287})
                yield return route;
        var shared=new Fireworks(effects);
        BodyProbes.Register(251,shared);
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,251),shared);
        var handler=new Handler(null);
        for(ushort op=1285;op<=1287;op++)
        {
            BodyProbes.Register(op,handler);
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),handler);
        }
    }

    // 37.9.13.0 RVA 03B4CC8E writes item/slot. S251 reads slot and effect at 033E68F0.
    private sealed class Fireworks(IFrameHandler? inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>packet.Opcode==251?packet.Body.Length==6:inner is not IBodyProbe p||p.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==44&&(packet.Body.Length is not (15 or 16)||BitConverter.ToUInt32(packet.Body,7)!=490009180))
                return await inner!.HandleAsync(packet,context,token);
            if(!Accepts(packet))return new("LocalJoustFireworkInvalid");
            ValueTask Send(byte cls,ushort op,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
            LocalPotionUseRequest? use=packet.Opcode==44?LocalPotionPackets.Read(packet.Body):null;
            uint item=use?.TemplateId??BitConverter.ToUInt32(packet.Body);
            if(item!=490009180||use is {List:not 0})
            {
                if(inner!=null)return await inner.HandleAsync(packet,context,token);
                await Send(1,251,[0,22,0]);
                return new("LocalJoustFireworkRejected");
            }
            ushort slot=use?.Slot??BitConverter.ToUInt16(packet.Body,4);
            var result=(await context.Session.SubmitAsync(new LocalJoustFireworkCommand(slot),token)).Outcome as LocalJoustFireworkOutcome;
            if(result is not {Status:"Used",Account.Selected:{} actor,Assets:{} after})
            {
                await Send(1,packet.Opcode,use==null?[0,22,0]:LocalPotionPackets.Rejected(use));
                return new("LocalJoustFireworkRejected",result?.Reason);
            }
            if(use!=null)await Send(1,44,LocalPotionPackets.Accepted(use));
            else
            {
                byte effect=(byte)(result.Awarded?1:0);
                await Send(1,251,new PacketWriter().U8(1).U16(slot).U8(effect).Bytes());
                await Send(0,219,new PacketWriter().U16(actor.Id).U32(item).U8(effect).Bytes());
            }
            await Send(0,13,LocalAssetsModule.BagPacket(after));
            return new("LocalJoustFireworkUsed");
        }
    }

    private sealed class Handler(IFrameHandler? inner,TimeProvider? clock=null):IFrameHandler,IBodyProbe
    {
        // 37.9.13.0 RVA 01F0F145, 02007EF4, 02007E5F. Only C1286 has fields after the common 13 bytes.
        public bool Accepts(WirePacket packet)=>inner==null?packet.Body.Length==(packet.Opcode==1286?22:13)
            :inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ushort op=packet.Opcode;
            ValueTask Send(byte cls,ushort code,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,code,packet.Sequence,body),token);
            if(inner==null&&!Accepts(packet))return new("LocalJoustInvalid");
            var routed=inner==null?null:await inner.HandleAsync(packet,context,token);
            if(routed!=null)
            {
                if(routed.Outcome is not ("LocalEntryTownReady" or "LocalPing"))return routed;
                if(op==1715)
                {
                    var snapshot=context.Session.Snapshot;
                    if(snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor} account)
                        return routed;
                    // A failed login COMMIT cannot publish a timer. Recover from the durable
                    // prize ledger on the next town heartbeat, even after an actor switch.
                    if(snapshot.Get<LocalJoustView>() is {} view&&view.Current(account))
                    {
                        if(view.Next==0&&view.Opens==0||view.Next>(clock??TimeProvider.System).GetUtcNow().ToUnixTimeSeconds())
                            return routed;
                    }
                    else if(actor.Level<50)return routed;
                }
            }
            var cmd=new LocalJoustCommand(op,op==1286?new(packet.Body[13],BitConverter.ToInt32(packet.Body,14),
                BitConverter.ToInt32(packet.Body,18)):null);
            LocalJoustOutcome? result;
            try{result=(await context.Session.SubmitAsync(cmd,token)).Outcome as LocalJoustOutcome;}
            catch(NotSupportedException)when(routed!=null){return routed;}
            if(result?.Book is not {} book||result.View is not {} shown)
            {
                if(routed!=null)return routed;
                await Send(1,op,[0,1,0]);
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(
                    LocalUseItemRules.Notice(result?.Reason)));
                return new("LocalJoustInvalid",result?.Reason);
            }
            if(result.Account!=null)
            {
                if(op==1286)await Send(0,13,LocalAssetsModule.BagPacket(result.Assets!));
                foreach(var (code,body) in LocalCommerceModule.MailboxProjection(result.Account))
                    await Send(0,code,body);
            }
            if(routed==null)await Send(1,op,op==1287?History(book):[1,0,0,0,0]);
            if(shown.Opens!=0&&op!=1287&&(routed==null||result.Stage))
                foreach(var (code,body) in Window(book,shown.Phase,result.Stage))
                    await Send(0,code,body);
            return routed??new("LocalJoust"+result.Status);
        }
    }

    private static byte[] History(LocalJoustState book)
    {
        var data=new byte[3505];
        data[0]=1;
        int at=5;
        foreach(var row in book.History.Reverse().Take(500))
        {
            BitConverter.GetBytes(row.Number).CopyTo(data,at);
            data[at+2]=row.Winner;
            BitConverter.GetBytes(row.Rate).CopyTo(data,at+3);
            at+=7;
        }
        return data;
    }

    private static IEnumerable<(ushort,byte[])> Window(LocalJoustState book,int phase,bool stage)
    {
        var race=book.Race!;
        var number=BitConverter.GetBytes(race.Number);
        // N1232 can cause an immediate C1285. Do not re-enter phase 1 while it is already shown.
        if(stage)yield return (1232,[..number,(byte)phase]);
        var line=new byte[90];
        var paid=new byte[46];
        number.CopyTo(line,0);
        number.CopyTo(paid,0);
        var votes=book.Own();
        var totals=book.Totals();
        BitConverter.GetBytes(votes.Sum()).CopyTo(paid,2);
        for(int i=0;i<8;i++)
        {
            int index=2+i*11,vote=6+i*5;
            byte knight=race.Roster[i];
            line[index]=knight;
            line[index+1]=race.Condition[i];
            BitConverter.GetBytes(LocalJoustRules.Tenths(totals,knight)/10f).CopyTo(line,index+2);
            BitConverter.GetBytes(book.Wins[knight]).CopyTo(line,index+6);
            BitConverter.GetBytes(book.Losses[knight]).CopyTo(line,index+8);
            line[index+10]=(byte)(phase<=2&&knight==race.Hidden?1:0);
            paid[vote]=knight;
            BitConverter.GetBytes(votes[knight]).CopyTo(paid,vote+1);
        }
        yield return (1233,line);
        yield return (1234,paid);
        if(phase>=3)yield return (1235,[..number,(byte)(phase==4?3:0),..race.Results]);
    }
}
