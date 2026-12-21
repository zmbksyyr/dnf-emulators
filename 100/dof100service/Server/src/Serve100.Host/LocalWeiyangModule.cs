using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalWeiyangModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143})
                yield return new(route.Key,new Login(route.Value));
            else if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:19 or 26})
                yield return new(route.Key,new LocalWeiyangCraftHandler(route.Value));
            else yield return route;
        }
        BodyProbes.Register(26,new ParseBodyProbe(body=>
        {
            if(!body.IsEmpty&&body[0]==47)LocalWeiyangCraftPackets.ReadDisassembly(body);
            else LocalCommercePackets.ReadDisassembly(body);
        }));
        foreach(ushort opcode in new ushort[]{1783,1784,1822,1823})
        {
            BodyProbes.Register(opcode,new ParseBodyProbe(body=>LocalWeiyangCraftPackets.Read(opcode,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new LocalWeiyangCraftHandler(null));
        }
        BodyProbes.Register(LocalWeiyangPackets.Opcode,new ParseBodyProbe(body=>LocalWeiyangPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalWeiyangPackets.Opcode),new Compass());
    }

    internal static async ValueTask<LocalWeiyangOutcome?> InventoryAsync(RouteContext context,ushort sequence,bool login,CancellationToken token)
    {
        if(!login&&context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Items.Any(LocalWeiyangCompass.IsBagTicket)!=true)return null;
        var read=await context.Session.SubmitAsync(new LocalWeiyangInventoryCommand(),token);
        if(read.Outcome is not LocalWeiyangOutcome {Status:"Inventory"} inventory)return null;
        if(inventory.Imported is {} assets)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,sequence,LocalAssetsModule.BagPacket(assets)),token);
        if(login&&!inventory.Odd.IsEmpty)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,sequence,
                LocalWeiyangCraftPackets.Delta(47,inventory.Odd.Select(x=>x.Core.ToArray()).ToArray())),token);
        if(inventory.Inventory.Length>0&&(login||inventory.Imported is not null))
        {
            var body=LocalWeiyangPackets.Inventory(inventory.Inventory.Select(row=>row.Core.ToArray()).ToArray());
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,sequence,body),token);
            await context.RecordResultAsync("WeiyangInventory",$"list=48 count={inventory.Inventory.Length} imported={inventory.Imported is not null}");
        }
        return inventory;
    }

    private sealed class Login(IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome!="LocalEntryTownReady")return result;
            var inventory=await InventoryAsync(context,packet.Sequence,true,token);
            if(context.ChannelId==LocalChannelCatalog.WeiyangId&&inventory is LocalWeiyangOutcome
                {Status:"Inventory",Account:{Selected:{} character} account})
            {
                var owner=context.Session;
                var target=new LocalGmSelection(owner.Id,account.Account,character.Id,account.Epoch,
                    owner.Snapshot.Get<LocalChannelState>()?.SelectionGeneration);
                var moved=await owner.SubmitAsync(new LocalWeiyangLobbyCommand(target),token);
                if(moved.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.TownAreaChanged or LocalEntryStatus.TownAreaReplay,
                    State.Selected:{Town:126,Area:2} arrived}&&target.Matches(owner.Id,owner.Snapshot))
                {
                    var actor=LocalEntryModule.View(arrived);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,23,packet.Sequence,LocalEntryPackets.Area(actor)),token);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,24,packet.Sequence,LocalEntryPackets.Town(actor)),token);
                    await context.RecordResultAsync("WeiyangLobby","town=126 area=2");
                }
                else await context.RecordResultAsync("WeiyangLobbyRejected",moved.Status);
            }
            return result;
        }
    }

    private sealed class Compass:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            (byte mode,ushort slot) action;
            try{action=LocalWeiyangPackets.Read(packet.Body);}
            catch(ProtocolException){return await Reject("Malformed");}
            if(context.ChannelId!=LocalChannelCatalog.WeiyangId)return await Reject("Channel");
            var response=await context.Session.SubmitAsync(new LocalWeiyangCommand(action.mode,action.slot),token);
            if(response.Outcome is not LocalWeiyangOutcome outcome)return await Reject("Unavailable");
            var reply=LocalWeiyangPackets.Reply(action.mode,action.slot);
            if(outcome is {Status:"Selected",Ticket:{} selected})
            {
                await Notice(1927,LocalWeiyangPackets.Selection(selected.Core.AsSpan()));
                await Notice(1926,LocalWeiyangPackets.RunState(selected.Core.AsSpan(),selected.Population,selected.Floor));
                await Ack(reply);
            }
            else if(outcome.Status=="Removed")await Ack(reply);
            else if(outcome is {Status:"Entered",Entry:{Run:{Definition:{} definition} run,Assets:{} assets} entry,Ticket:{} ticket})
            {
                // 042118 conn29 frames 2240..2253. This path replaces C15/C16,
                // then joins ordinary C37/C45 with the committed actor range.
                var actor=LocalEntryModule.View(entry.Account.Selected!);
                var start=definition.Start;
                var scene=new LocalDungeonWireRun(definition.Id,definition.MazeIndex,definition.BossX,definition.BossY,
                    start.X,start.Y,start.MapId,run.Seed,[],run.ActorFirst){Difficulty=definition.Difficulty};
                await Notice(27,LocalDungeonPackets.SelectorPreparation47());
                await Notice(14,LocalWeiyangPackets.Deleted(ticket.Slot));
                await Notice(1926,LocalWeiyangPackets.RunState(ticket.Core.AsSpan(),ticket.Population,ticket.Floor));
                await Notice(5,LocalDungeonPackets.Permissions([definition.Id]));
                await Notice(2,LocalActorProjection.Mode0(context,actor));
                await Notice(2,LocalActorProjection.Mode1(context,actor));
                await Notice(28,LocalDungeonPackets.Info(scene));
                await Notice(29,LocalDungeonPackets.Start(scene));
                await Notice(36,LocalEntryPackets.Fatigue(actor));
                await Notice(120,LocalEntryPackets.TownScene());
                await Notice(14,LocalAssetsModule.WornPacket(assets));
                await Notice(13,LocalAssetsModule.BagPacket(assets));
                await Ack(reply);
                await Notice(1330,Convert.FromHexString("01010000000000000000000000000000"));
                return new("LocalWeiyangEntered",$"slot={ticket.Slot} dungeon={definition.Id} maze={definition.MazeIndex} map={start.MapId}");
            }
            else return await Reject(outcome.Status);
            return new("LocalWeiyang"+outcome.Status,$"slot={action.slot}");

            ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
            ValueTask Ack(byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalWeiyangPackets.Opcode,packet.Sequence,body),token);
            async ValueTask<RouteResult> Reject(string reason)
            {
                await Ack([0,4,0]);return new("LocalWeiyangRejected",reason);
            }
        }
    }
}
