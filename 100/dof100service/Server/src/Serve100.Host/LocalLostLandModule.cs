using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// Install inside LocalRevivalModule's existing projection gate. Unrelated
// dungeons, ordinary inventory items and other shops retain their handlers.
public static class LocalLostLandModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        ILocalQuestCatalog quests,LocalPartyWorld? world=null,LocalGmOperatorService? announcements=null)
    {
        BodyProbes.Register(520,new ParseBodyProbe(body=>LocalLostLandPackets.ReadSummon(body)));
        BodyProbes.Register(25,new ParseBodyProbe(body=>LocalLostLandShopPackets.ReadAssembly(body)));
        var installed=new HashSet<ushort>();
        foreach(var route in inner)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,
                Opcode:4 or 15 or 16 or 21 or 25 or 33 or 35 or 37 or 39 or 43 or 44 or 45 or 46 or 120 or 520 or LocalEntryPackets.TownChangeOpcode})
            {
                installed.Add(route.Key.Opcode);
                yield return new(route.Key,new Handler(route.Value,quests,world,announcements));
            }
            else yield return route;
        }
        foreach(ushort op in new ushort[]{25,520})
            if(!installed.Contains(op))yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(null,quests,world,announcements));
    }

    public static async ValueTask PulseAsync(RouteContext context,LocalLostLandSession island,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(new LocalLostLandRequest(new LocalLostLandClockCommand(),island.Run.Visit),token);
        if(result.Outcome is not LocalLostLandOutcome outcome)return;
        if(outcome.Status=="Expired")
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,31,0,[0]),token);
        if(outcome.Notice is {} text)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
            LocalServerNoticePackets.Opcode,0,LocalServerNoticePackets.Announcement(text)),token);
    }

    private static LocalDungeonWireDrop Wire(LocalLostLandGround drop)=>new(drop.Key,drop.Slot,drop.Item,drop.Quantity,false){IsStackable=true};
    private static SessionCommand? Parse(WirePacket packet,LocalLostLandSession? island,LocalAccountSnapshot? account)
    {
        var body=packet.Body;
        switch(packet.Opcode)
        {
            case 15 when account?.Selected is {Town:40,Area:0}:
                var target=LocalDungeonPackets.ReadSelector(body);
                if(target is 0 or LocalLostLandRun.Dungeon)return new LocalDungeonSelectCommand(target);
                break;
            case 16:
                var entry=RequestParser.Enter(body);
                if(entry.Dungeon==LocalLostLandRun.Dungeon)
                    return new LocalDungeonEnterCommand(entry.Dungeon,LocalDungeonPackets.NormalOptions(entry),entry.QuestHint)
                        {Difficulty=entry.Difficulty,ChallengeStage=entry.Field5};
                break;
            case 21:
                var buy=LocalCommercePackets.ReadBuy(body);
                if(LocalLostLandShop.Handles(buy.Shop,buy.Npc))
                    return new LocalNpcBuyCommand(packet.Sequence,buy.TemplateId,buy.Count,buy.Npc,buy.Shop){Kind=buy.Kind};
                break;
            case 25:return new LocalLostLandAssembleCommand(LocalLostLandShopPackets.ReadAssembly(body));
            case 33:
                var talk=LocalQuestsPackets.ReadTrigger(body);
                if(talk.Id is 13601 or 13609)return new LocalQuestTriggerCommand(talk.Id,talk.Trigger,talk.Increment)
                    {HasExplicitTrigger=talk.HasExplicitTrigger};
                break;
            case 37 when island is not null:
                LocalDungeonPackets.ReadLoaded(body);return new LocalDungeonLoadedCommand();
            case 39 when island is not null:
                if(LocalLostLandQuests.ObjectReport(body))
                    return new LocalDungeonDeathCommand(LocalLostLandQuests.Captive,ushort.MaxValue,body.ToImmutableArray());
                var death=LocalDungeonPackets.ReadDeathReport(body);
                return new LocalDungeonDeathCommand(death.ActorKey,death.ReportedOwnerKey,death.CompleteBody);
            case 43 when island is not null:
                var take=LocalDungeonDropPackets.ReadPickup(body);
                return new LocalDungeonPickupCommand(take.ObjectKey,take.CompleteBody);
            case 44 when body.Length>=11:
                uint id=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(7));
                if(!LocalLostLandItems.Supply(id)&&!LocalLostLandItems.Ticket(id)&&!LocalLostLandEffects.Experience(id))break;
                var use=LocalPotionPackets.Read(body);
                return new LocalPotionUseCommand(packet.Sequence,use.Slot,use.List,use.NativeReference,use.TemplateId,use.Reserved);
            case 45 when island is not null:
                var move=LocalDungeonPackets.ReadMove(body);
                return new LocalDungeonMoveCommand(move.X,move.Y){Layer=move.Layer,Sequence=packet.Sequence};
            case 46 when island is not null:
                var play=LocalDungeonSettlementPackets.ReadPlayResult(body,Serve100.Protocol.Native.NativeGameCodec.Enabled);
                return new LocalDungeonPlayResultCommand(play.RankPoint,play.CompleteBody);
            case 520:
                var s=LocalLostLandPackets.ReadSummon(body);
                return new LocalLostLandSpawnCommand(new(s.Monster,s.Token,s.Source,s.Field14,s.Count));
        }
        return null;
    }

    private sealed class Handler(IFrameHandler? inner,ILocalQuestCatalog quests,LocalPartyWorld? world,
        LocalGmOperatorService? announcements):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            var island=LocalLostLandSession.Current(session.Snapshot);
            ushort op=packet.Opcode,seq=packet.Sequence;
            ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,seq,body),token);
            ValueTask Reply(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,op,seq,body),token);
            async ValueTask Counts(LocalLostLandOutcome outcome)
            {
                if(outcome.Remaining is {} left)await Notice(537,LocalLostLandPackets.Count(left));
                if(outcome.MailId>0)await LocalCommerceModule.ProjectMailAlarmAsync(context,seq,outcome.Account,token);
            }
            var selected=session.Snapshot.Get<LocalAccountSnapshot>();
            SessionCommand? action;
            try{action=Parse(packet,island,selected);}
            catch(ProtocolException error)
            {
                if(island is null&&inner is not null)return await inner.HandleAsync(packet,context,token);
                if(op!=39)await Reply(LocalEntryPackets.Failure(20));
                return new("LocalLostLandRejected",error.Message);
            }
            if(action is null)
            {
                if(inner is null)return new("LocalLostLandIgnored");
                var previous=session.Snapshot.Get<LocalAccountSnapshot>();
                var result=await inner.HandleAsync(packet,context,token);
                var after=session.Snapshot.Get<LocalAccountSnapshot>();
                if(island is null&&after?.Selected is {Level:>=25} character&&
                    (op==4||op==120&&previous?.Phase!=LocalEntryPhase.TownReady&&after.Phase==LocalEntryPhase.TownReady
                    ||op==LocalEntryPackets.TownChangeOpcode&&character is {Town:40,Area:0}
                    ||op==35&&after.Phase==LocalEntryPhase.TownReady&&session.Snapshot.Get<LocalTownRecovery>()?.Current(after)==true))
                {
                    var count=await session.SubmitAsync(new LocalLostLandRequest(new LocalLostLandCountCommand()),token);
                    if(count.Outcome is LocalLostLandOutcome current)await Counts(current);
                }
                return result;
            }
            if(action is LocalDungeonEnterCommand or LocalDungeonSelectCommand&&world is not null
                &&(await world.DungeonRoleAsync(session,token)).Role!=PartyDungeonRole.Solo)
            {
                await Reply(LocalEntryPackets.Failure(20));return new("LocalLostLandSoloOnly");
            }
            if(island is {Ended:false}&&island.Run.Time.Expired)await PulseAsync(context,island,token);
            var execution=await session.SubmitAsync(new LocalLostLandRequest(action,island?.Run.Visit,seq),token);
            if(execution.Outcome is not LocalLostLandOutcome state)throw new ProtocolException("Lost Land session owner absent");
            var status="LocalLostLand"+state.Status;
            await context.RecordResultAsync(status,state.Reason);
            if(state.Status=="Rejected")
            {
                if(op is not (39 or 46))await Reply(action switch
                {
                    LocalLostLandSpawnCommand spawn=>LocalLostLandPackets.Reject(spawn.Request.Token),
                    LocalPotionUseCommand=>LocalPotionPackets.Rejected(LocalPotionPackets.Read(packet.Body)),
                    LocalDungeonPickupCommand=>LocalDungeonDropPackets.PickupRejected(22),
                    LocalQuestTriggerCommand=>LocalQuestsPackets.Rejected(),
                    LocalLostLandAssembleCommand=>LocalEntryPackets.Failure(1),
                    LocalNpcBuyCommand=>LocalCommercePackets.Rejected(4),
                    _=>LocalEntryPackets.Failure(20)
                });
                if(action is LocalLostLandAssembleCommand)
                {
                    var reason=state.Reason is {} message&&message.Any(ch=>ch>127)
                        ?message:"请检查图纸、材料、金币、道具锁和背包空间。";
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(
                        "制作未执行，图纸和材料未扣除。"+reason));
                }
                return new(status,state.Reason);
            }
            var c=state.Account.Selected!;
            if(state.Notice is {} text)await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(text));
            if(state.Status is "Selector" or "Entered" or "EntryReplay" or "Loaded" or "LoadReplay")
            {
                var phase=state.Status switch
                {
                    "Selector"=>LocalDungeonStatus.SelectorOpened,"Entered"=>LocalDungeonStatus.EntryStarted,
                    "EntryReplay"=>LocalDungeonStatus.EntryReplay,"Loaded"=>LocalDungeonStatus.Loaded,_=>LocalDungeonStatus.LoadReplay
                };
                if(phase==LocalDungeonStatus.EntryStarted&&world is not null)await world.SetInDungeonAsync(session,true,token);
                var scene=state.Dungeon??session.Snapshot.Get<LocalDungeonState>()!;
                await Counts(state);
                await LocalDungeonFlow.SendAsync(packet,new(phase,state.Account,scene){Assets=state.Assets},context,token);
                return new(status);
            }
            byte[]? drawingNotice=null;
            switch(action)
            {
                case LocalDungeonMoveCommand:
                {
                    var run=state.Island!.Run;
                    var room=run.Room;
                    await Reply(LocalEntryPackets.Ack());
                    await Notice(29,LocalLostLandPackets.Room(room.X,room.Y,room.MapId,state.Dungeon!.Seed,run.ActorFirst,
                        run.Living.OrderBy(pair=>pair.Key).Select(pair=>(pair.Key,pair.Value.Code,pair.Value.Level,pair.Value.Type)).ToArray()));
                    break;
                }
                case LocalDungeonDeathCommand death when state.Status is "Defeated" or "Removed":
                    await Notice(38,LocalDungeonDropPackets.DeathNotice((ushort)death.ActorKey,state.Drops.Select(Wire).ToArray(),c.Id));break;
                case LocalLostLandSpawnCommand:
                    var wave=state.Wave!;
                    await Reply(LocalLostLandPackets.Summoned(wave.Request.Token,wave.First,wave.Request.Monster,wave.Level,wave.Request.Count));break;
                case LocalDungeonPlayResultCommand:
                    await Notice(34,LocalDungeonSettlementPackets.PlayResult(c.Id,(uint)LocalLostLandTime.Duration,0));
                    await Notice(261,[1]);break;
                case LocalLostLandAssembleCommand:
                {
                    var spent=state.EquipmentAssembly?.Spent??state.DrawingAssembly!.Spent;
                    var products=LocalDrawingCraft.Products(state.Before!,state.Assets!,spent);
                    var all=LocalItemRules.All(state.Assets!).ToDictionary(row=>row.InstanceId);
                    var views=products.Select(product=>
                    {
                        var row=all[product.InstanceId];
                        return new LocalCommerceItemView(row.Slot,row.Template.TemplateId,
                            row.Template.Kind==LocalItemKind.Stackable?product.Granted:row.Attributes.QualitySeed,
                            row.Attributes.Durability,LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row)));
                    }).ToArray();
                    await Reply(LocalLostLandShopPackets.CraftResults(spent,views));
                    if(state.Status=="Assembled")
                        drawingNotice=announcements?.DrawingNotice(c.Id,state.Before!,spent.Select(p=>p.Slot).ToArray(),all[products[0].InstanceId]);
                    else
                        await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(products.IsEmpty
                            ?"制作失败，图纸和材料已消耗。":"制作失败，图纸和材料已消耗，返还物品已放入背包。"));
                    break;
                }
                case LocalPotionUseCommand:
                    await Reply(LocalPotionPackets.Accepted(LocalPotionPackets.Read(packet.Body)));break;
                case LocalDungeonPickupCommand:
                {
                    var granted=LocalAssetMutations.Granted(state.Before!,state.Assets!);
                    var first=granted.First();
                    var item=state.Assets!.Items.Single(row=>row.InstanceId==first.InstanceId);
                    await Reply(LocalDungeonDropPackets.PickupAccepted());
                    await Notice(39,LocalDungeonDropPackets.PickupResult(Wire(state.Pickup!),c.Id,
                        Math.Max(first.Slot,LocalItemRules.BagFirstSlot(item.Template))));
                    break;
                }
                case LocalNpcBuyCommand:
                {
                    var assets=state.Assets!;
                    var first=LocalAssetMutations.Granted(state.Before!,assets).First();
                    var all=LocalItemRules.All(assets);
                    var row=all.Single(r=>r.InstanceId==first.InstanceId);
                    var product=new LocalCommerceItemView(first.Slot,first.TemplateId,
                        row.Template.Kind==LocalItemKind.Stackable?first.Granted:row.Attributes.QualitySeed,
                        row.Attributes.Durability,LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row)));
                    uint medal=all.FirstOrDefault(r=>r.Location==0&&r.Slot==2&&r.Template.TemplateId==2)?.Count??0;
                    await Reply(LocalCommercePackets.Bought((uint)assets.Gold,medal,(uint)assets.Cera,product));
                    break;
                }
                case LocalQuestTriggerCommand talk:
                    await Reply(LocalQuestsPackets.Triggered(talk.Id,LocalQuestsRules.Remaining(c,state.Assets!,quests.Get(talk.Id)!,quests,island is not null)));
                    break;
            }
            if(state.Assets is {} updated)
            {
                if(state.Before is {} old&&!LocalItemRules.SameAssets(old,updated))await Notice(13,LocalAssetsModule.BagPacket(updated));
                if(c.Gameplay.Quests.Active.Keys.Any(id=>id is >=13601 and <=13613))
                {
                    var rows=c.Gameplay.Quests.Active.Keys.Order().Select(id=>new LocalActiveQuestWire(id,
                        LocalQuestsRules.Remaining(c,updated,quests.Get(id)!,quests,island is not null))).ToArray();
                    await Notice(561,LocalQuestsPackets.Active(rows));
                }
            }
            await Counts(state);
            if(drawingNotice is not null&&announcements is not null)
                await announcements.BroadcastNativeNoticeAsync(state.Account,drawingNotice,true,token);
            return new(status);
        }
    }
}
