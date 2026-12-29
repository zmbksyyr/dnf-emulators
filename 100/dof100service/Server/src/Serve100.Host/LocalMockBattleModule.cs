using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Game.MonsterMockBattleCN;

namespace Serve100.Host;

public static class LocalMockBattleModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:21 or 507 or 120 or 46}
                ?new(route.Key,new Handler(route.Value)):route;
        // 37.9.13.0 140BF8FC0 / 140BF9160 both write a 13-byte prefix and a 52-byte command.
        BodyProbes.Register(1760,new ParseBodyProbe(body=>
        {
            if(body.Length!=65)throw new ProtocolException("C1760 length");
        }));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1760),new Handler(null));
    }

    private sealed class Handler(IFrameHandler? inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>packet.Opcode==1760?packet.Body.Length==65:inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            ValueTask Send(byte cls,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
            ValueTask Sync(MockBattleBook book,bool refresh=false)=>Send(0,1812,BuildNoti1812(book,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),refresh));
            if(packet.Opcode is 120 or 46)
            {
                var result=await inner!.HandleAsync(packet,context,token);
                if(result.Outcome is "LocalEntryTownReady" or "LocalDungeonSettlementCompleted"&&LocalFestivalCalendar.Active(Event)&&
                    (await session.SubmitAsync(new LocalMockBattleQuery(),token)).Outcome is LocalMockBattleOutcome {Accepted:true,Book:{} initial})
                    await Sync(initial);
                return result;
            }

            SessionCommand command;
            LocalQuestTicketDto? potion=null;
            int cmd=-1;
            if(packet.Opcode==21)
            {
                var buy=LocalCommercePackets.ReadBuy(packet.Body);
                if(!NolanShopIds.Contains(buy.Shop))return await inner!.HandleAsync(packet,context,token);
                command=new LocalMockBattleBuy(buy.TemplateId,buy.Count,buy.Shop,buy.Npc);
            }
            else if(packet.Opcode==507)
            {
                if(packet.Body.Length!=19)return await inner!.HandleAsync(packet,context,token);
                var use=LocalQuestTicketPackets.Read(packet.Body);
                if(use.Action!=276)return await inner!.HandleAsync(packet,context,token);
                if(use is not {List:0,Reserved:0,Argument0:0,Argument1:0}||session.Snapshot.Get<LocalAssetsSnapshot>() is not {} inventory||
                    LocalItemRules.All(inventory).FirstOrDefault(r=>r.Location==0&&r.Slot==use.Slot) is not {} source)
                {
                    await Send(1,507,LocalQuestTicketPackets.Rejected(use));
                    return new("LocalMockBattleRejected","Invalid potion slot or arguments");
                }
                potion=use;
                command=new LocalMockBattlePotion(use.Slot,source.InstanceId);
            }
            else
            {
                if(packet.Body.Length!=65)throw new ProtocolException("C1760 length");
                cmd=BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(13));
                command=new LocalMockBattleCommand(packet.Body);
            }
            var effect=await session.SubmitAsync(command,token);
            var outcome=(LocalMockBattleOutcome)effect.Outcome!;
            if(!outcome.Accepted)
            {
                await Send(1,packet.Opcode,packet.Opcode switch
                {
                    21=>LocalCommercePackets.Rejected(),507=>LocalQuestTicketPackets.Rejected(potion!),
                    _=>outcome.Plan?.Ack??BuildAck1760(1,cmd)
                });
                return new("LocalMockBattleRejected",outcome.Reason);
            }
            if(potion!=null)await Send(1,507,LocalQuestTicketPackets.Accepted(potion));
            if(outcome.Assets is {} assets)
            {
                if(command is LocalMockBattleBuy)
                {
                    var grant=LocalAssetMutations.Granted(outcome.Before!,assets).First();
                    var row=LocalItemRules.All(assets).Single(i=>i.InstanceId==grant.InstanceId);
                    uint medals=LocalItemRules.All(assets).SingleOrDefault(i=>i.Location==0&&i.Slot==2&&i.Template.TemplateId==2)?.Count??0;
                    await Send(1,21,LocalCommercePackets.Bought((uint)assets.Gold,medals,(uint)assets.Cera,
                        new(row.Slot,grant.TemplateId,grant.Granted,row.Attributes.Durability,LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row)))));
                }
                await Send(0,13,LocalAssetsModule.BagPacket(assets));
                await Send(0,13,LocalAssetsModule.CommonInventoryPacket(assets));
            }
            if(outcome.Plan is {} plan)
            {
                if(cmd==14&&session.Snapshot.Get<LocalAssetsSnapshot>() is {} current)
                    await Send(0,13,LocalAssetsModule.CommonInventoryPacket(current));
                // 140BEB340 looks up the returned card slot immediately.
                if(plan.Display!=null)await Sync(plan.Display,cmd==13);
                await Send(1,1760,plan.Ack);
                if(plan.Candidates!=null)await Send(0,1814,BuildNoti1814(plan.Candidates));
                if(cmd==8)await Send(0,1815,BuildNoti1815(plan.Opponent));
                if(cmd==10)await Send(0,1816,BuildNoti1816(plan.Opponent,plan.RankState));
            }
            else if(potion!=null)await Sync(outcome.Book!);
            return new("LocalMockBattleApplied",$"op={packet.Opcode};cmd={cmd}");
        }
    }
}
