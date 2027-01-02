using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalWeiyangModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,LocalPartyWorld? world=null)
    {
        foreach(var route in inner)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143})
                yield return new(route.Key,new Login(route.Value,world));
            else if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:19 or 26})
                yield return new(route.Key,new LocalWeiyangCraftHandler(route.Value));
            else if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:35 or 42 or 72 or 132})
                yield return new(route.Key,new Leave(route.Value));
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
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalWeiyangPackets.Opcode),new Compass(world));
        BodyProbes.Register(LocalWeiyangPackets.FundingOpcode,new ParseBodyProbe(body=>LocalWeiyangPackets.ReadFunding(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalWeiyangPackets.FundingOpcode),new Funding());
    }

    public static LocalCharacterView Decorate(RouteContext context,LocalCharacterView character)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {} account||character.Id!=account.Selected?.Id
            ||snapshot.Get<LocalWeiyangWorn>() is not {} worn||!worn.Current(account))return character;
        return character with {Jades=worn.Rows.Select(x=>new LocalWornJadeView((byte)x.Slot,x.Template,x.Core.AsSpan(128,16).ToArray())).ToArray()};
    }

    /// <summary>离开未央后结算那张票。通关的组队票发碎片，没打完的票退回损坏司南。</summary>
    internal static async ValueTask SettleAsync(RouteContext context,ushort sequence,bool login,CancellationToken token)
    {
        for(int i=0;i<100;i++)
        {
            var reply=await context.Session.SubmitAsync(new LocalWeiyangReturnCommand(),token);
            if(reply.Outcome is not LocalWeiyangCraftOutcome {Assets:{} assets,Change:{} change} outcome)return;
            await context.RecordResultAsync("WeiyangSettled",outcome.Status);
            if(outcome.Status=="Closed")continue;
            if(!login)
            {
                if(!change.Put.IsEmpty)await Notice(14,LocalWeiyangCraftPackets.Delta(48,change.Put.Select(x=>x.Core.ToArray()).ToArray()));
                else await Notice(13,outcome.Grants.Any(g=>g.Location==LocalItemRules.CommonInventoryLocation)
                    ?LocalAssetsModule.CommonInventoryPacket(assets):LocalAssetsModule.BagPacket(assets));
            }
            await Notice(488,LocalServerNoticePackets.SystemLine(change.Put.IsEmpty
                ?$"未央幻境 · 获得{Grade(outcome.Grants[0].TemplateId)}品司南碎片 {outcome.Grants.Sum(g=>(long)g.Granted)} 个，已放入账号共用材料栏。"
                :$"未央幻境 · 挑战中断，已退回{(LocalWeiyangTicket.Find(change.Put[0].Template) is {Special:true}?"单人试炼司南":"损坏的司南")}。"));
            LocalItemGainNoticeModule.Settle(context.Session);
        }
        ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
        static string Grade(uint item)=>LocalWeiyangReturn.Fragments.IndexOf(item) switch{0=>"A",1=>"S",2=>"SS",_=>"SSS"};
    }

    private sealed class Leave(IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            var snapshot=context.Session.Snapshot;
            if(snapshot.Get<LocalWeiyangAdmission>() is not null&&snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle}
                &&snapshot.Get<LocalWeiyangAdmission>()!.RunId!=snapshot.Get<LocalWeiyangSettled>()?.RunId)
                await SettleAsync(context,packet.Sequence,false,token);
            return result;
        }
    }

    private sealed class Funding:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            byte[] ack=[0,19,0];
            uint price=0;
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            bool accepted=false;
            try{price=LocalWeiyangPackets.ReadFunding(packet.Body);accepted=context.ChannelId==LocalChannelCatalog.WeiyangId&&account?.Selected is not null;}
            catch(ProtocolException){}
            if(accepted)
            {
                // 目前只有单人入场，众筹价只回显给自己，不发生扣款。
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2051,packet.Sequence,
                    LocalWeiyangPackets.Funding(account!.Selected!.Id,price)),token);
                ack=[1];
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalWeiyangPackets.FundingOpcode,packet.Sequence,ack),token);
            return new(accepted?"LocalWeiyangFunding":"LocalWeiyangFundingRejected",$"price={price}");
        }
    }

    internal static async ValueTask<LocalWeiyangOutcome?> InventoryAsync(RouteContext context,ushort sequence,bool login,CancellationToken token)
    {
        if(!login&&context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Items.Any(LocalWeiyangCompass.IsBagTicket)!=true)return null;
        var read=await context.Session.SubmitAsync(new LocalWeiyangInventoryCommand(),token);
        if(read.Outcome is not LocalWeiyangOutcome {Status:"Inventory"} inventory)return null;
        await ProjectInventoryAsync(context,sequence,inventory,login,token);
        return inventory;
    }

    internal static async ValueTask ProjectInventoryAsync(RouteContext context,ushort sequence,LocalWeiyangOutcome inventory,bool login,CancellationToken token)
    {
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
    }

    private sealed class Login(IFrameHandler inner,LocalPartyWorld? world):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome!="LocalEntryTownReady")return result;
            await SettleAsync(context,packet.Sequence,true,token);
            var inventory=await InventoryAsync(context,packet.Sequence,true,token);
            // 进城时的 Mode1 早于玉石读取，佩戴属性由 Mode1 应用，补发一次。
            if(inventory?.Worn is {Rows.IsEmpty:false}&&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} wearer)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                    LocalActorProjection.Mode1(context,LocalSpecialAssetsModule.Decorate(wearer,LocalEntryModule.View(wearer)),true)),token);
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
                    if(world!=null)await world.UpdateTownAsync(owner,actor,token);
                    await context.RecordResultAsync("WeiyangLobby","town=126 area=2");
                }
                else await context.RecordResultAsync("WeiyangLobbyRejected",moved.Status);
            }
            return result;
        }
    }

    private sealed class Compass(LocalPartyWorld? world):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            (byte mode,ushort slot) action=default;
            try{action=LocalWeiyangPackets.Read(packet.Body);}
            catch(ProtocolException){return await Reject("Malformed");}
            if(context.ChannelId!=LocalChannelCatalog.WeiyangId)return await Reject("Channel");
            byte count=1;
            var qualified=new HashSet<Guid>();
            if(world!=null)
            {
                var party=await world.DungeonRoleAsync(context.Session,token);
                if(party.Role==PartyDungeonRole.Member||party.Count is <1 or >4)return await Reject("NotLeader");
                count=(byte)party.Count;
                if(action.mode==2&&count>1)
                {
                    if(context.Session.Snapshot.Get<LocalWeiyangSelection>()?.Ticket is not {Info.Party:true} preview||
                        preview.Slot!=action.slot)return await Reject("PartyTicket");
                    var (mates,busy)=await world.MatesAsync(context.Session,token);
                    if(busy!=null||mates.Count+1!=count)return await Reject("Busy");
                    foreach(var (_,mate) in mates)
                    {
                        if(mate.ChannelId!=context.ChannelId)return await Reject("Channel");
                        var ready=await mate.Session.SubmitAsync(new LocalWeiyangFollowCommand(preview,null),token);
                        if(ready.Outcome is not LocalWeiyangOutcome {Status:"Ready"})
                            return await Reject("MemberNotReady",(ready.Outcome as LocalWeiyangOutcome)?.Error??0);
                        qualified.Add(mate.Session.Id);
                    }
                }
            }
            var response=await context.Session.SubmitAsync(new LocalWeiyangCommand(action.mode,action.slot){PartySize=count},token);
            if(response.Outcome is not LocalWeiyangOutcome outcome)return await Reject("Unavailable");
            var reply=LocalWeiyangPackets.Reply(action.mode,action.slot);
            if(outcome is {Status:"Selected",Ticket:{} selected})
            {
                await Notice(1927,LocalWeiyangPackets.Selection(selected.Core.AsSpan()));
                await Notice(1926,RunState(selected));
                await Ack(reply);
            }
            else if(outcome.Status=="Removed")await Ack(reply);
            else if(outcome is {Status:"Entered",Entry:{Run.Definition:{} definition,Assets:not null} entry,Ticket:{} ticket})
            {
                if(world!=null)await world.SetInDungeonAsync(context.Session,true,token);
                await Enter(context,entry,ticket,packet.Sequence,true,token);
                return new("LocalWeiyangEntered",$"slot={ticket.Slot} dungeon={definition.Id} maze={definition.MazeIndex} map={definition.Start.MapId}");
            }
            else return await Reject(outcome.Status,outcome.Error);
            return new("LocalWeiyang"+outcome.Status,$"slot={action.slot}");

            async ValueTask Enter(RouteContext target,LocalDungeonOutcome entered,LocalWeiyangCompass compass,ushort sequence,bool leader,CancellationToken ct)
            {
                var run=entered.Run;
                var map=run.Definition!;
                var assets=entered.Assets!;
                ValueTask Send(ushort opcode,byte[] body)=>target.SendAsync(
                    PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),ct);
                // 042118 conn29 frames 2240..2253. This path replaces C15/C16,
                // then joins ordinary C37/C45 with the committed actor range.
                var actor=LocalEntryModule.View(entered.Account.Selected!);
                var start=map.Start;
                var scene=new LocalDungeonWireRun(map.Id,map.MazeIndex,map.BossX,map.BossY,
                    start.X,start.Y,start.MapId,run.Seed,[],run.ActorFirst){Difficulty=map.Difficulty};
                await Send(27,LocalDungeonPackets.SelectorPreparation47());
                if(leader)await Send(14,LocalWeiyangPackets.Deleted(compass.Slot));
                await Send(1926,RunState(compass));
                await Send(5,LocalDungeonPackets.Permissions([map.Id]));
                await Send(2,LocalActorProjection.Mode0(target,actor));
                await Send(2,LocalActorProjection.Mode1(target,actor));
                await Send(28,LocalDungeonPackets.Info(scene));
                if(world!=null&&count>1)
                {
                    if(leader)
                        await world.StartPartyDungeonAsync(target.Session,run,ct,new(
                            async(party,mate,followToken)=>
                            {
                                if(!qualified.Contains(mate.Session.Id)||party.Count!=count)return null;
                                var followed=await mate.Session.SubmitAsync(new LocalWeiyangFollowCommand(compass,party),followToken);
                                return (followed.Outcome as LocalWeiyangOutcome)?.Entry;
                            },
                            (follow,mate,followToken)=>Enter(mate,follow,compass,0,false,followToken)){BindActors=true});
                    else await world.BindMapActorsAsync(run.RunId,target.Session,ct);
                }
                await Send(29,LocalDungeonPackets.Start(scene));
                await Send(36,LocalEntryPackets.Fatigue(actor));
                await Send(120,LocalEntryPackets.TownScene());
                await Send(14,LocalAssetsModule.WornPacket(assets));
                await Send(13,LocalAssetsModule.BagPacket(assets));
                if(leader)await Ack(reply);
                await Send(1330,Convert.FromHexString("01010000000000000000000000000000"));
            }

            ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
            ValueTask Ack(byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalWeiyangPackets.Opcode,packet.Sequence,body),token);
            static byte[] RunState(LocalWeiyangCompass compass)
            {
                var (common,follower,power)=compass.Population;
                return LocalWeiyangPackets.RunState(compass.Core.AsSpan(),common,compass.Floor,follower,power);
            }
            async ValueTask<RouteResult> Reject(string reason,byte error=0)
            {
                await Ack(error==0?[0,4,0]:LocalWeiyangPackets.Reply(action.mode,action.slot,error));return new("LocalWeiyangRejected",reason);
            }
        }
    }
}
