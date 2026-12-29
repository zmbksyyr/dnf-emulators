using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalSideEventsModule
{
    // 37.9.13.0 RVA 007961B4..00796E0B and 00432676..00442F67.
    // The last argument can be an index of zero. Restore block padding by action.
    public static bool Accepts(WirePacket packet)
    {
        var body=packet.Body;
        if(body.Length<8)return false;
        int id=BitConverter.ToInt32(body),action=BitConverter.ToInt32(body,4);
        int bytes=(packet.Opcode,id,action) switch
        {
            (680,601,1 or 2 or 3)=>12,
            (680,2557,_)=>8,
            (681,601,6 or 14 or 17 or 18)=>12,
            (681,601,4 or 7 or 8 or 10 or 11 or 13)=>16,
            (681,601,1 or 2 or 5 or 9 or 15 or 16)=>20,
            (681,601,3)=>24,
            (681,601,12)=>28,
            (681,2557,6 or 8 or 11 or 13)=>8,
            (681,2557,1 or 2 or 3 or 5 or 7 or 12 or 20)=>12,
            (681,2557,21)=>16,
            (681,2557,9 or 10 or >=16 and <=19)=>20,
            (681,2557,14)=>24,
            (681,2557,4)=>28,
            _=>0
        };
        return bytes==body.Length;
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143 or 1715 or 46 or 35}
                ?new(route.Key,new Refresh(route.Value))
                :route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                    ?new(route.Key,new AirSupply(route.Value)):route;
    }

    // C1873 由 NativeFinishedModule.Routes 新增。只在原 ACK 和 N2035 都入队后补发活动。
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> AfterHandshake(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:1873}
                ?new(route.Key,new Refresh(route.Value)):route;
    }

    private sealed class AirSupply(IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body.Length!=19||LocalQuestTicketPackets.Read(packet.Body) is not {List:0} use||
                context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Items.SingleOrDefault(i=>i.Location==0&&i.Slot==use.Slot) is not {} item||
                !LocalSideEvents.IsAirSupply(item.Template.TemplateId))return await inner.HandleAsync(packet,context,token);
            LocalSideEventsOutcome? result=null;
            if(use is {Reserved:0,Argument0:0,Argument1:0})
            {
                var command=new LocalSideEventsCommand(507,packet.Sequence,packet.Body,Supply:item.Template.TemplateId,Instance:item.InstanceId);
                result=(await context.Session.SubmitAsync(command,token)).Outcome as LocalSideEventsOutcome;
            }
            if(result is not {Ok:true,Assets:{} after})
            {
                await Send(1,507,LocalQuestTicketPackets.Rejected(use));
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(LocalUseItemRules.Notice(result?.Reason)));
                return new("AirSupplyRejected",result?.Reason);
            }
            await Send(1,507,LocalQuestTicketPackets.Accepted(use));
            var left=after.Items.SingleOrDefault(i=>i.Location==0&&i.Slot==use.Slot);
            await Send(0,14,left==null?LocalAssetsPackets.OrdinaryBagDelta(null,[],[use.Slot])
                :LocalAssetsPackets.OrdinaryBagUpdate(null,[LocalAssetsModule.ItemView(left)]));
            await PublishAsync(result,packet.Sequence,context,token,mail:false);
            return new("AirSupplyUsed");
            ValueTask Send(byte cls,ushort op,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
        }
    }

    private sealed class Refresh(IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var routed=await inner.HandleAsync(packet,context,token);
            if(routed.Outcome is not ("LocalEntryTownReady" or "LocalPing" or "LocalDungeonSettlementCompleted"
                or "LocalEntryPositionSaved" or "NativeLoginQueryAccepted"))return routed;
            var snapshot=context.Session.Snapshot;
            if(snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} actor} account)return routed;
            var generation=snapshot.Get<LocalChannelState>()?.SelectionGeneration??0;
            var view=snapshot.Get<LocalSideEvents.View>();
            // 首选角的 C35、首个 C1715 可能都在加载画面期间。重选角可从 C120 直接进城。
            if(packet.Opcode==35&&generation<=1)return routed;
            if(packet.Opcode is 1873 or 35&&view?.Pending(actor.Id,account.Epoch,generation,packet.Opcode==1873)!=true)return routed;
            if(packet.Opcode==1715&&view?.Due(actor.Id,account.Epoch,DateTimeOffset.UtcNow,generation)!=true)return routed;
            bool pixel=LocalFestivalCalendar.Active(601),air=LocalFestivalCalendar.Active(2557);
            if(!pixel&&!air)return routed;
            // 若 C143 代替第二个 C120 完成 TownReady，仍只初始化一次；AlreadyTownReady 不走这里。
            ushort op=packet.Opcode==143?(ushort)120:packet.Opcode;
            bool defer=op==120&&Serve100.Protocol.Native.NativeGameCodec.Enabled&&NativeFinishedModule.FirstLoginMode;
            var command=new LocalSideEventsCommand(op,packet.Sequence,[],pixel,air,DeferViews:defer);
            if((await context.Session.SubmitAsync(command,token)).Outcome is LocalSideEventsOutcome outcome)
                await PublishAsync(outcome,packet.Sequence,context,token);
            return routed;
        }
    }

    public static async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        if(!Accepts(packet))return new("LocalSideEventsRejected","Invalid event action length");
        var command=new LocalSideEventsCommand(packet.Opcode,packet.Sequence,packet.Body);
        if((await context.Session.SubmitAsync(command,token)).Outcome is not LocalSideEventsOutcome result)
            throw new ProtocolException("Side activity owner omitted its result");
        await PublishAsync(result,packet.Sequence,context,token);
        var ack=Reply(packet.Opcode,result.Ok,result.Payload);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,ack),token);
        return new("LocalSideEvents"+result.Status,result.Reason??$"event={BitConverter.ToInt32(packet.Body)};action={BitConverter.ToInt32(packet.Body,4)}");
    }

    public static byte[] Reply(ushort op,bool ok,byte[] payload)
    {
        var ack=new byte[ok?45:op==681?47:7];
        if(ok)ack[0]=1;
        else BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(1),19);
        Buffer.BlockCopy(payload,0,ack,ok?1:3,!ok&&op==680?4:payload.Length);
        return ack;
    }

    private static async ValueTask PublishAsync(LocalSideEventsOutcome result,ushort sequence,RouteContext context,CancellationToken token,bool mail=true)
    {
        if(mail&&result.Account!=null)
            foreach(var (op,body) in LocalCommerceModule.MailboxProjection(result.Account))await Send(op,body);
        foreach(var update in result.Updates)await Send(update.Opcode,update.Body);
        foreach(var message in result.Messages)
            await Send(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(message));
        ValueTask Send(ushort op,byte[] body)=>context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,sequence,body),token);
    }
}
