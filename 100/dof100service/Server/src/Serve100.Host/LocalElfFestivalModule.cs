using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using static Serve100.Game.LocalElfFestival;

namespace Serve100.Host;

public static class LocalElfFestivalModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        PvfResourceProvider resources,LocalPartyWorld? parties=null)
    {
        var scenes=new Lazy<LocalElfScenes>(()=>LocalElfScenes.Detect(resources));
        foreach(var route in routes)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:681 or 1873 or 44 or 507 or 21})
            {
                var handler=new Handler(scenes,route.Value,BodyProbes.For(route.Key.Opcode));
                if(route.Key.Opcode==681)BodyProbes.Register(681,handler);
                yield return new(route.Key,route.Key.Opcode==44?new LocalElfForestHandler(handler,scenes,parties):handler);
            }
            else if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:15 or 16 or 37 or 39 or 45 or 46})
                yield return new(route.Key,new LocalElfForestHandler(route.Value,scenes,parties));
            else yield return route;
        }
        foreach(ushort op in new ushort[]{1953,1954,1955})
        {
            var handler=new Handler(scenes,null,null);
            BodyProbes.Register(op,handler);
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),handler);
        }
    }
    private sealed class Handler(Lazy<LocalElfScenes> scenes,IFrameHandler? inner,IBodyProbe? prior):IFrameHandler,IBodyProbe
    {
        private static int Id(WirePacket p)=>p.Body.Length>=4?BitConverter.ToInt32(p.Body):0;
        public bool Accepts(WirePacket p)=>p.Opcode switch
        {
            1953=>p.Body.Length==30,1954=>p.Body.Length==15,1955=>p.Body.Length==261,
            681 when Id(p)==4182=>p.Body.Length==12,
            681 when Id(p)==4179=>p.Body.Length==8,
            _=>prior?.Accepts(p)??false
        };
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            var body=packet.Body;
            ushort op=packet.Opcode;
            ValueTask<RouteResult> Pass()=>inner!.HandleAsync(packet,context,token);
            ValueTask Send(byte kind,ushort id,byte[] data)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,id,packet.Sequence,data),token);
            RouteResult? original=null;
            Guid source=default;
            LocalPotionUseRequest? potion=null;
            LocalQuestTicketDto? ticket=null;
            var active=LocalElfEvents.At(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            switch(op)
            {
                case 1873:
                    original=await Pass();
                    if(active.Sanctuary&&scenes.Value.Sanctuary&&session.Snapshot.Get<LocalAccountSnapshot>()
                        is {Phase:LocalEntryPhase.TownReady,Selected:{Level:>=100} player})
                        await Send(0,2167,SanctuaryDoors(id=>player.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)id)!=0));
                    if(!active.Song&&!active.Forest&&!active.Tree&&!active.Jewels)return original;
                    op=0;
                    break;
                case 21:
                    if(body.Length!=17||(BitConverter.ToUInt32(body,8),BitConverter.ToUInt32(body,12))
                        is not ((Shop,Elder) or (BhanShop,Bhan)))return await Pass();
                    break;
                case 681:
                    if(Id(packet) is not (4179 or 4182)||!Accepts(packet))return await Pass();
                    break;
                case 44 or 507:
                    if((op==44?body.Length is not (15 or 16):body.Length!=19)||
                        session.Snapshot.Get<LocalAssetsSnapshot>() is not {} bag)return await Pass();
                    var slot=BitConverter.ToUInt16(body);
                    var row=LocalItemRules.All(bag).FirstOrDefault(x=>x.Location==0&&x.Slot==slot);
                    if(row==null||row.Template.TemplateId!=(op==44?ResearchItem:ExtraTicket))return await Pass();
                    if(op==44)potion=new(slot,0,BitConverter.ToUInt32(body,3),ResearchItem,0);
                    else ticket=LocalQuestTicketPackets.Read(body);
                    source=row.InstanceId;
                    break;
            }
            var available=scenes.Value;
            if(op==0&&!active.Tree&&!available.Town)return original!;
            var effect=await session.SubmitAsync(new LocalElfCommand(op,packet.Sequence,body,available.Town,available.Forest,source,
                available.JewelCards&&Serve100.Protocol.Native.NativeGameCodec.Enabled
                    ?static (player,set)=>LocalElfJewelProjection.Apply(LocalEntryModule.CombatView(player),set)!=null:null),token);
            if(effect.Outcome is not LocalElfOutcome result)throw new ProtocolException("Missing elf festival result");
            var change=result.Change;
            bool ok=change!=null;
            if(change!=null)
            {
                if(change.Song!=null)await Send(0,2149,change.Song);
                if(change.Forest!=null)await Send(0,2162,change.Forest);
                if(change.Jewels!=null)await Send(0,1198,change.Jewels);
                if(change.Tree!=null)await Send(0,2163,change.Tree);
            }
            if(op==681)await Send(1,681,LocalSideEventsModule.Reply(681,ok,body));
            if(op is 1953 or 1954 or 1955)await Send(1,op,change?.Reply??[0,1,0]);
            if(potion!=null)await Send(1,44,ok?LocalPotionPackets.Accepted(potion):LocalPotionPackets.Rejected(potion));
            if(ticket!=null)await Send(1,507,ok?LocalQuestTicketPackets.Accepted(ticket):LocalQuestTicketPackets.Rejected(ticket));
            if(op==21)
            {
                if(change==null||result.Assets is not {} assets)await Send(1,21,LocalCommercePackets.Rejected(20));
                else
                {
                    var purchased=assets.Items.Single(x=>x.Template.TemplateId==change.Purchase&&x.Slot==result.Slot);
                    uint medals=assets.Items.FirstOrDefault(x=>x.Location==0&&x.Slot==2&&x.Template.TemplateId==2)?.Count??0;
                    await Send(1,21,LocalCommercePackets.Bought((uint)assets.Gold,medals,(uint)assets.Cera,
                        new(purchased.Slot,change.Purchase,BitConverter.ToUInt32(body,4),purchased.Attributes.Durability,
                            LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(purchased)))));
                }
            }
            if(result.Assets is {} after)
            {
                if(change!.Costs.Count>0)
                {
                    await Send(0,13,LocalAssetsModule.BagPacket(after));
                    if(op is 21 or 681)await Send(0,13,LocalAssetsModule.CommonInventoryPacket(after));
                }
                if(change.Mail.Count>0)
                    foreach(var (id,payload) in LocalCommerceModule.MailboxProjection(result.Account!))await Send(0,id,payload);
            }
            if(original==null&&result.Error!=null)await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(result.Error));
            return original??new RouteResult("ElfFestival"+result.Status,result.Error);
        }
    }
}
