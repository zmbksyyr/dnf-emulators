using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Game.LocalNeoDimensionRules;

namespace Serve100.Host;

public static class LocalNeoDimensionModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:21 or 27 or 44 or 120}
                ?new(route.Key,new Handler(route.Value)):route;
        var relics=new Handler(null);
        foreach(ushort opcode in new ushort[]{1938,1939,1940,1941,1942})
        {
            BodyProbes.Register(opcode,relics);
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),relics);
        }
    }
    private sealed class Handler(IFrameHandler? inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>packet.Opcode switch
        {
            1938 or 1940=>packet.Body.Length==15,
            1939=>packet.Body.Length>=3&&packet.Body.Length==1+2*packet.Body[0],
            1941=>packet.Body.Length==14,
            1942=>packet.Body.Length==19,
            _=>inner is not IBodyProbe probe||probe.Accepts(packet)
        };

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ushort op=packet.Opcode;
            var req=new LocalNeoDimensionCommand(op,packet.Sequence,context.ChannelId,packet.Body);
            LocalPotionUseRequest? use=null;
            RouteResult? prior=null;
            switch(op)
            {
                case 120:
                    prior=await inner!.HandleAsync(packet,context,token);
                    if(prior.Outcome!="LocalEntryTownReady"||!LocalFestivalCalendar.Active(Event)
                        ||!Unlocked(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected))return prior;
                    req=req with {Opcode=0};
                    break;
                case 21:
                    var buy=LocalCommercePackets.ReadBuy(packet.Body);
                    if(!Counter(buy.Shop))return await inner!.HandleAsync(packet,context,token);
                    req=req with {Buy=new(packet.Sequence,buy.TemplateId,buy.Count,buy.Npc,buy.Shop)};
                    break;
                case 27:
                    var slot=LocalLotteryPackets.Read(packet.Body).SourceSlot;
                    var row=context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Items.SingleOrDefault(a=>a.Location==0&&a.Slot==slot);
                    if(row==null||!Source(row.Template.TemplateId))return await inner!.HandleAsync(packet,context,token);
                    req=req with {Slot=slot,SourceItem=row.Template.TemplateId};
                    break;
                case 44:
                    use=LocalPotionPackets.Read(packet.Body);
                    if(use.List!=0||!Source(use.TemplateId))return await inner!.HandleAsync(packet,context,token);
                    req=req with {Slot=use.Slot,SourceItem=use.TemplateId};
                    break;
            }
            var outcome=(await context.Session.SubmitAsync(req,token)).Outcome as LocalNeoDimensionOutcome;
            bool ok=outcome?.Status=="Changed";
            if(op is 1938 or 1939 or 1942)
            {
                var answer=new byte[op switch {1938=>5,1939=>9,_=>6}];
                answer[0]=1;
                answer[1]=(byte)(ok?0:context.ChannelId!=Channel?1:context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}?5:4);
                await Send(1,op,answer);
            }
            else if(op==44)await Send(1,op,ok?LocalPotionPackets.Accepted(use!):LocalPotionPackets.Rejected(use!));
            else if(op==27)await Send(1,op,ok?new PacketWriter(160).U8(1).U16(req.Slot)
                .Raw(LocalCommercePackets.Item119(new(req.Slot,outcome!.Prize,1,0,new byte[119]))).Raw(new byte[34]).U32(0).Bytes()
                :LocalLotteryPackets.Rejected(20));
            else if(op==21)await Send(1,op,outcome is {Product:{} product,Assets:{} bag}
                ?LocalCommercePackets.Bought(checked((uint)bag.Gold),0,checked((uint)bag.Cera),
                    new(product.Slot,product.Template.TemplateId,req.Buy!.Count,product.Attributes.Durability,
                        LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(product))))
                :LocalCommercePackets.Rejected());
            if(op is 21 or 27 or 44 or 1939&&outcome?.Assets is {} assets)
            {
                await Send(0,13,LocalAssetsModule.BagPacket(assets));
                await Send(0,13,LocalAssetsModule.CommonInventoryPacket(assets));
            }
            if(outcome is {Account.Selected:{} actor,State:{} book})await Send(0,2144,book.Info(actor.Id));
            if(prior!=null)return prior;
            if(outcome?.Reason is {} note)await Send(0,488,LocalServerNoticePackets.SystemLine(note));
            return new("LocalNeoDimension"+(outcome?.Status??"Rejected"),outcome?.Reason);
            ValueTask Send(byte cls,ushort opcode,byte[] data)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,data),token);
        }
    }
}
