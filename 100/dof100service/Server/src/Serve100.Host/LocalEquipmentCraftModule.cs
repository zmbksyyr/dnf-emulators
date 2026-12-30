using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalEquipmentCraftModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(LocalGmOperatorService? announcements=null,LocalPartyWorld? world=null)
    {
        // 原生打造请求体按加密块补齐，末尾槽位、模式与选项常为 0；按各解析器判定应用层长度。
        BodyProbes.Register(LocalEquipmentCraftPackets.UpgradeOpcode,new ParseBodyProbe(body=>LocalEquipmentCraftPackets.ReadUpgrade(body)));
        BodyProbes.Register(LocalEquipmentCraftPackets.ForgeOpcode,new ParseBodyProbe(body=>LocalEquipmentCraftPackets.ReadForge(body)));
        BodyProbes.Register(LocalEquipmentCraftPackets.BeadOpcode,new ParseBodyProbe(body=>LocalEquipmentCraftPackets.ReadBead(body)));
        BodyProbes.Register(LocalEquipmentPurifyPackets.Opcode,new ParseBodyProbe(body=>LocalEquipmentPurifyPackets.Read(body)));
        BodyProbes.Register(LocalEquipmentCraftPackets.AmplifyBookOpcode,new ParseBodyProbe(body=>LocalEquipmentCraftPackets.ReadAmplifyBook(body)));
        BodyProbes.Register(LocalEquipmentCraftPackets.RemodelOpcode,new ParseBodyProbe(body=>LocalEquipmentCraftPackets.ReadRemodel(body)));
        BodyProbes.Register(LocalEquipmentCraftPackets.InheritOpcode,new ParseBodyProbe(body=>LocalEquipmentCraftPackets.ReadInherit(body)));
        BodyProbes.Register(LocalEquipmentTransferPackets.Carve,new ParseBodyProbe(body=>LocalEquipmentTransferPackets.ReadCarve(body)));
        BodyProbes.Register(LocalEquipmentTransferPackets.Convert,new ParseBodyProbe(body=>LocalEquipmentTransferPackets.ReadConversion(body)));
        BodyProbes.Register(LocalEquipmentTransferPackets.Breath,new ParseBodyProbe(body=>LocalEquipmentTransferPackets.ReadBreath(body)));
        BodyProbes.Register(LocalEquipmentCraftPackets.TextureOpcode,new ParseBodyProbe(body=>LocalEquipmentCraftPackets.ReadTexture(body)));
        BodyProbes.Register(823,new ParseBodyProbe(body=>LocalMedalPackets.ReadGem(body)));
        foreach(ushort op in new ushort[]{LocalPreyCraftPackets.Upgrade,LocalPreyCraftPackets.Imprint,LocalPreyCraftPackets.Fusion,LocalPreyCraftPackets.Dark})
        {
            BodyProbes.Register(op,new ParseBodyProbe(body=>LocalPreyCraftPackets.Read(op,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(op,announcements,world));
        }
        foreach(ushort opcode in new ushort[]{80,430,272,LocalEquipmentPurifyPackets.Opcode,205,1734,LocalEquipmentCraftPackets.InheritOpcode,LocalEquipmentCraftPackets.TextureOpcode,
            LocalEquipmentTransferPackets.Carve,LocalEquipmentTransferPackets.Convert,LocalEquipmentTransferPackets.Breath})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(opcode,announcements,world));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,823),new MedalGemHandler());
    }
    private sealed class Handler(ushort opcode,LocalGmOperatorService? announcements,LocalPartyWorld? world) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalEquipmentCraftCommand command;
            try{command=Parse(packet);}catch(ProtocolException ex)
            {await Send(1,opcode,LocalEquipmentCraftPackets.Rejected(Error()));return new("LocalEquipmentCraftRejected",ex.Message);}
            var effect=opcode==80&&world!=null&&command.Method==LocalEquipmentCraftMethod.Reinforce
                ?await world.SubmitUpgradeAsync(context.Session,command,token)
                :await context.Session.SubmitAsync(command,token);
            var outcome=effect.Outcome as LocalEquipmentCraftOutcome??throw new ProtocolException("Crafting owner omitted its result");
            if(opcode==80 && outcome.Result?.Consumable is LocalEquipmentTicketKind.Forge or LocalEquipmentTicketKind.PortableForge)
                command=command with {Method=LocalEquipmentCraftMethod.Forge};
            await context.RecordResultAsync("LocalEquipmentCraft"+outcome.Status,System.Text.Json.JsonSerializer.Serialize(new
                {Opcode=opcode,Method=command.Method.ToString(),command.RawMethod,command.Mode,command.List,command.Slot,command.TemplateId,command.MaterialSlot,command.Npc,
                    MaterialId=outcome.Result?.MaterialId??(outcome.BeforeAssets??outcome.Assets)?.Items.FirstOrDefault(x=>x.Location==0 && x.Slot==command.MaterialSlot)?.Template.TemplateId,
                    command.ProtectionSlot,command.SourceSlot,command.InheritTargetId,command.InheritDeviceId,command.TextureType,command.TextureDeviceId,
                    outcome.Reason,Character=outcome.Account.Selected?.Id,
                    Revision=outcome.Assets?.Revision,Result=outcome.Result,ClientUI="NOT_OBSERVED"}));
            if(outcome.LeaseLost)throw new ProtocolException("Equipment crafting account owner is retired");
            if(outcome.Result is not {} result || outcome.Assets is not {} assets)
            {
                await Send(1,opcode,LocalEquipmentCraftPackets.Rejected(Error()));
                if(opcode==80&&world!=null&&!outcome.Replayed)
                    await world.FinishUpgradeRoomAsync(context.Session,command,null,token);
                if(opcode==LocalEquipmentTransferPackets.Carve)
                    await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(
                        command.Mode==1?"升级失败，请在杜罗西处检查原装备、堇青石、暗魂水晶与铭刻之石。":"铭刻失败，请在诺顿处检查材料与目标装备、堇青石和铭刻之石。"));
                if(opcode==LocalEquipmentCraftPackets.InheritOpcode)
                    await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(
                        command.InheritDeviceId==uint.MaxValue?"继承失败，请在诺顿处检查装备条件和堇青石。":"继承失败，请检查两件装备的部位、等级、打造和锁定状态，以及背包中的继承装置。"));
                if(opcode==LocalEquipmentCraftPackets.AmplifyBookOpcode && outcome.BookLevelError is {} level)
                    await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(
                        $"该增幅书要求装备至少{level.Required}级，当前装备为{level.Actual}级，未消耗增幅书。"));
                return new("LocalEquipmentCraftRejected",outcome.Reason);
            }
            byte[] ack;
            bool prey=LocalPreyCraftPackets.Handles(opcode);
            if(prey)ack=LocalPreyCraftPackets.Success(opcode,command.Slot,result.ProducedTemplate);
            else if(opcode==LocalEquipmentCraftPackets.TextureOpcode)
                ack=LocalEquipmentCraftPackets.TextureChanged();
            else if(opcode==LocalEquipmentCraftPackets.InheritOpcode)
                ack=LocalEquipmentCraftPackets.Inherited(command.Slot,command.TemplateId,command.SourceSlot,command.InheritTargetId);
            else if(opcode==LocalEquipmentTransferPackets.Carve)
                ack=LocalEquipmentTransferPackets.Carved(command.Mode,command.Mode==1?command.Slot:command.SourceSlot,result.ProducedTemplate);
            else if(opcode==LocalEquipmentTransferPackets.Breath)
                ack=LocalEquipmentTransferPackets.Refined((ushort)result.MaterialSlot,result.MaterialRemaining,command.List,command.Slot);
            else if(opcode==LocalEquipmentTransferPackets.Convert)
            {
                var receipt=assets.Receipts[$"equipment-craft:{assets.CharacterId}:{assets.Revision}"];
                var input=System.Text.Json.JsonSerializer.Deserialize<LocalEquipmentCraftInput>(receipt.Input)!;
                var slots=LocalItemRules.All(outcome.BeforeAssets!).ToDictionary(row=>row.InstanceId,row=>row.Slot);
                ack=LocalEquipmentTransferPackets.Converted(result.Succeeded,
                    input.Payments.Select(d=>new LocalConversionDebit(slots[d.InstanceId],d.Count)).ToArray());
            }
            else if(opcode is 80 or 1734)
            {
                var receipt=assets.Receipts[$"equipment-craft:{assets.CharacterId}:{assets.Revision}"];
                byte method=command.RawMethod;
                byte kind=result.Consumable is LocalEquipmentTicketKind.Reinforce or LocalEquipmentTicketKind.Amplify?(byte)1:(byte)0;
                ack=LocalEquipmentCraftPackets.Upgraded(new(method,
                    command.List,command.Slot,result.MaterialSlot,result.MaterialRemaining,result.ConsumedProtectionSlot??-1,kind,result.PreviousLevel,result.ResultCode,result.NewLevel)
                {
                    ProtectionRemaining=result.ConsumedProtectionSlot is {} slot
                        ?assets.Items.SingleOrDefault(row=>row.Location==0&&row.Slot==slot)?.Count??0u:0u,
                    Rewards=result.ResultCode==3?receipt.Grants.Select(grant=>new LocalEquipmentUpgradeReward(checked((short)grant.Slot),grant.TemplateId,grant.Granted)).ToArray():[]
                });
            }
            else if(opcode==LocalEquipmentPurifyPackets.Opcode)
            {
                var target=LocalItemRules.All(assets).Single(row=>row.Location==0 && row.Slot==command.Slot);
                ack=LocalEquipmentPurifyPackets.Success(result.MaterialSlot,result.MaterialRemaining,command.Slot,
                    target.Attributes.AmplificationType,target.Attributes.AmplificationValue);
            }
            else if(opcode==205)
            {
                var target=LocalItemRules.All(assets).Single(row=>row.Location==0 && row.Slot==command.Slot);
                ack=LocalEquipmentCraftPackets.AmplifyBooked(command.RawMethod,result.MaterialSlot,result.MaterialRemaining,
                    checked((short)command.Slot),target.Attributes.AmplificationType,target.Attributes.AmplificationValue,result.NewLevel);
            }
            else ack=opcode==430?LocalEquipmentCraftPackets.Forged(command.List,command.Slot,result.MaterialSlot,result.MaterialRemaining,
                result.PreviousLevel,result.Succeeded,result.NewLevel,result.Consumable==LocalEquipmentTicketKind.Forge):LocalEquipmentCraftPackets.BeadSucceeded(command.List,command.Slot);
            // Prepare every projection before sending; no post-commit retry may draw
            // another outcome or charge the click again if a socket write fails.
            if(opcode is 80 or LocalEquipmentPurifyPackets.Opcode or 205 or 1734 or LocalEquipmentCraftPackets.InheritOpcode or LocalEquipmentCraftPackets.TextureOpcode
                or LocalEquipmentTransferPackets.Carve or LocalEquipmentTransferPackets.Convert or LocalEquipmentTransferPackets.Breath
                || prey || opcode==430 && result.Consumable is not null)
            {
                var before=outcome.BeforeAssets??throw new ProtocolException("Upgrade omitted its committed inventory input");
                var oldRows=LocalItemRules.All(before).Where(row=>row.Location==0)
                    .ToDictionary(row=>row.Slot,row=>LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row)));
                var current=LocalItemRules.All(assets).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
                var changes=current.Values.Select(LocalAssetsModule.ItemView)
                    .Where(row=>!oldRows.TryGetValue(row.Slot,out var old) || !old.AsSpan().SequenceEqual(LocalAssetsPackets.ItemRow(row))).ToArray();
                // 轮回设计图成功后，客户端会在应答处理期间读取原格的新装备。
                if(opcode==LocalEquipmentTransferPackets.Convert&&result.Succeeded&&result.ResultCode==24)
                {
                    await Send(0,14,LocalAssetsPackets.OrdinaryBagDelta(checked((uint)assets.Gold),
                        [LocalAssetsModule.ItemView(current[command.Slot])],[]));
                    changes=changes.Where(row=>row.Slot!=command.Slot).ToArray();
                }
                byte[] delta=LocalAssetsPackets.OrdinaryBagDelta(checked((uint)assets.Gold),changes,oldRows.Keys.Except(current.Keys).ToArray());
                byte[]? wornDelta=null,actorDelta=null,appearanceDelta=null;
                if(command.List==3)
                {
                    var target=assets.Worn.SingleOrDefault(row=>row.Slot==command.Slot);
                    wornDelta=LocalAssetsPackets.OrdinaryWornUpdate(command.Slot,target is null?null:LocalAssetsModule.ItemView(target));
                    actorDelta=LocalActorProjection.Mode1(context,LocalEntryModule.View(outcome.Account.Selected!),true);
                    if(command.Slot==12)appearanceDelta=LocalActorProjection.Mode0(context,LocalEntryModule.View(outcome.Account.Selected!));
                }
                // ACK80/1734 changes the existing native item. NOTI13 would destroy
                // that object and invalidate the still-open upgrade window.
                if(prey||opcode==LocalEquipmentTransferPackets.Carve||opcode==LocalEquipmentCraftPackets.InheritOpcode&&command.InheritDeviceId==uint.MaxValue)
                {await Send(0,14,delta);await Send(1,opcode,ack);}
                else {await Send(1,opcode,ack);await Send(0,14,delta);}
                if(command.Method==LocalEquipmentCraftMethod.MedalUpgrade)
                    await Send(0,13,LocalAssetsModule.MedalPacket(assets));
                if(wornDelta is not null)await Send(0,14,wornDelta);
                if(actorDelta is not null)await Send(0,2,actorDelta);
                if(appearanceDelta is not null)await Send(0,2,appearanceDelta);
                if(opcode==80&&world!=null&&!outcome.Replayed)
                    await world.FinishUpgradeRoomAsync(context.Session,command,result,token);
                if(opcode is 80 or 430 or 1734 && command.Method!=LocalEquipmentCraftMethod.MedalUpgrade && announcements is not null && !outcome.Replayed)
                    await announcements.BroadcastEquipmentUpgradeAsync(command,outcome,token);
                return new(opcode==80&&result.ResultCode==3?"LocalEquipmentDestroyed":"LocalEquipmentCrafted");
            }
            byte[] bag=LocalAssetsModule.BagPacket(assets),worn=LocalAssetsModule.WornPacket(assets);
            byte[] actor=LocalActorProjection.Mode1(context,LocalEntryModule.View(outcome.Account.Selected!),true);
            byte[]? appearance=command.List==3 && command.Slot==12?LocalActorProjection.Mode0(context,LocalEntryModule.View(outcome.Account.Selected!)):null;
            if(opcode!=272)await Send(1,opcode,ack);
            await Send(0,13,bag);await Send(0,14,worn);await Send(0,2,actor);
            if(appearance is not null)await Send(0,2,appearance);
            if(opcode==272)await Send(1,opcode,ack);
            if(opcode==430 && announcements is not null && !outcome.Replayed)
                await announcements.BroadcastEquipmentUpgradeAsync(command,outcome,token);
            return new("LocalEquipmentCrafted");
            // Empty requests have a distinct observed error. A failed attempt or
            // a nonempty invalid request cannot be classified from that evidence.
            ushort Error()=>opcode==LocalEquipmentCraftPackets.TextureOpcode?
                    (packet.Body.Length==0?(ushort)21:packet.Body.AsSpan().IndexOfAnyExcept((byte)0)<0?(ushort)3:(ushort)19):
                opcode==LocalEquipmentPurifyPackets.Opcode?(ushort)20:
                opcode==LocalEquipmentTransferPackets.Carve||LocalPreyCraftPackets.Handles(opcode)?(ushort)20:
                opcode is LocalEquipmentTransferPackets.Convert or LocalEquipmentTransferPackets.Breath?(ushort)22:
                opcode==LocalEquipmentCraftPackets.InheritOpcode?(ushort)2:
                opcode==LocalEquipmentCraftPackets.AmplifyBookOpcode?(ushort)17:
                packet.Body.Length==0?(ushort)2:(ushort)19;
            ValueTask Send(byte @class,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,@class,op,packet.Sequence,body),token);
        }
        private LocalEquipmentCraftCommand Parse(WirePacket packet)
        {
            if(LocalPreyCraftPackets.Handles(opcode))
            {
                var r=LocalPreyCraftPackets.Read(opcode,packet.Body);
                var method=opcode switch
                {
                    LocalPreyCraftPackets.Upgrade=>LocalEquipmentCraftMethod.PreyUpgrade,
                    LocalPreyCraftPackets.Imprint=>LocalEquipmentCraftMethod.PreyImprint,
                    LocalPreyCraftPackets.Fusion=>LocalEquipmentCraftMethod.PreyFusion,
                    _=>LocalEquipmentCraftMethod.DarkRevelation
                };
                return new(packet.Sequence,method,0,r.Slot,r.Equipment,SourceSlot:r.Second,
                    Selection:opcode==LocalPreyCraftPackets.Dark?r.Index:-1,Mode:r.Effect)
                {
                    InheritTargetId=r.Target,
                    PreySelection=opcode==LocalPreyCraftPackets.Upgrade?new(r.Amplified!=0,r.Level,r.Forge,r.Enchant!=0,r.Emblems!=0):null
                };
            }
            if(opcode==LocalEquipmentTransferPackets.Carve)
            {
                var r=LocalEquipmentTransferPackets.ReadCarve(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Carve,0,r.Source,r.Equipment,SourceSlot:r.Destination,
                    Selection:r.KeepLevel|r.KeepForge<<1,Mode:r.Mode){InheritTargetId=r.Product};
            }
            if(opcode==LocalEquipmentTransferPackets.Convert)
            {
                var r=LocalEquipmentTransferPackets.ReadConversion(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Convert,0,r.Slot,r.Equipment,r.TicketSlot)
                    {BookItemId=r.Ticket,RawMethod=r.InstanceFlag};
            }
            if(opcode==LocalEquipmentTransferPackets.Breath)
            {
                var r=LocalEquipmentTransferPackets.ReadBreath(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.ChronicleBreath,r.List,r.Slot,r.Equipment,r.MaterialSlot,
                    Selection:r.Option){BookItemId=r.Material};
            }
            if(opcode==LocalEquipmentCraftPackets.TextureOpcode)
            {
                var r=LocalEquipmentCraftPackets.ReadTexture(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.TextureChange,0,r.Slot,0)
                    {TextureType=r.TextureType,TextureDeviceId=r.DeviceId};
            }
            if(opcode==LocalEquipmentCraftPackets.InheritOpcode)
            {
                var r=LocalEquipmentCraftPackets.ReadInherit(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Inherit,0,r.MaterialSlot,r.MaterialId,SourceSlot:r.TargetSlot)
                    {InheritTargetId=r.TargetId,InheritDeviceId=r.DeviceId};
            }
            if(opcode==80)
            {
                var r=LocalEquipmentCraftPackets.ReadUpgrade(packet.Body);
                var method=r.Method switch{0=>LocalEquipmentCraftMethod.Reinforce,1=>LocalEquipmentCraftMethod.Amplify,
                    2=>LocalEquipmentCraftMethod.Forge,
                    _=>throw new ProtocolException("Unsupported equipment upgrade method")};
                if(r.Method==0 && r.List==LocalMedalInventory.Location)method=LocalEquipmentCraftMethod.MedalUpgrade;
                return new(packet.Sequence,method,r.List,r.Slot,r.TemplateId,r.MaterialSlot,r.ProtectionSlot,r.Npc,r.NpcMaterialSlot,
                    DisplayName:r.DisplayName){RawMethod=r.Method};
            }
            if(opcode==LocalEquipmentPurifyPackets.Opcode)
            {
                var r=LocalEquipmentPurifyPackets.Read(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Purify,0,r.TargetSlot,r.TargetId,r.MaterialSlot)
                    {BookItemId=r.MaterialId};
            }
            if(opcode==205)
            {
                var r=LocalEquipmentCraftPackets.ReadAmplifyBook(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Ticket,0,checked((ushort)r.TargetSlot),checked((uint)r.TargetItemId),r.BookSlot,
                    Selection:r.SelectedOption,DisplayName:r.DisplayName){RawMethod=r.Action,BookAction=r.Action,BookItemId=r.BookItemId};
            }
            if(opcode==430)
            {
                var r=LocalEquipmentCraftPackets.ReadForge(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Forge,r.List,r.Slot,r.TemplateId,r.MaterialSlot,DisplayName:r.DisplayName,Mode:r.Mode);
            }
            if(opcode==1734)
            {
                var r=LocalEquipmentCraftPackets.ReadRemodel(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Remodel,r.Space,r.Slot,r.ItemId,r.MaterialSlot);
            }
            var bead=LocalEquipmentCraftPackets.ReadBead(packet.Body);
            return new(packet.Sequence,LocalEquipmentCraftMethod.Enchant,bead.TargetList,bead.TargetSlot,0,
                SourceList:bead.SourceList,SourceSlot:bead.SourceSlot,Selection:bead.Selection);
        }
    }
    private sealed class MedalGemHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalMedalGemRequest request;
            try{request=LocalMedalPackets.ReadGem(packet.Body);}
            catch(ProtocolException ex)
            {
                await SendAsync(context,packet,LocalMedalPackets.GemRejected(),token);
                await context.RecordResultAsync("LocalMedalGemRejected",ex.Message);
                return new("LocalMedalGemRejected",ex.Message);
            }
            var command=new LocalEquipmentCraftCommand(packet.Sequence,LocalEquipmentCraftMethod.MedalGem,
                LocalMedalInventory.Location,request.Socket,request.Medal,checked((short)request.GemSlot))
                {GemTemplate=request.Gem};
            var effect=await context.Session.SubmitAsync(command,token);
            var outcome=effect.Outcome as LocalEquipmentCraftOutcome??throw new ProtocolException("Medal gem owner omitted its result");
            if(outcome.LeaseLost)throw new ProtocolException("Medal gem account owner is retired");
            if(outcome.Result is not {} result || outcome.Assets is not {} assets || outcome.Account.Selected is not {} character)
            {
                await SendAsync(context,packet,LocalMedalPackets.GemRejected(),token);
                await context.RecordResultAsync("LocalMedalGemRejected",outcome.Reason);
                return new("LocalMedalGemRejected",outcome.Reason);
            }
            LocalAssetsRules.Validate(assets,outcome.Account);
            var worn=LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==3&&row.Slot==32);
            await SendAsync(context,packet,0,13,LocalAssetsModule.MedalPacket(assets),token);
            await SendAsync(context,packet,0,14,LocalAssetsPackets.OrdinaryWornUpdate(32,worn is null?null:LocalAssetsModule.ItemView(worn)),token);
            await SendAsync(context,packet,0,2,LocalActorProjection.Mode1(context,LocalEntryModule.View(character),true),token);
            await SendAsync(context,packet,1,823,LocalMedalPackets.GemAccepted(),token);
            await context.RecordResultAsync("LocalMedalGemUsed",System.Text.Json.JsonSerializer.Serialize(new
                {request.Medal,request.GemSlot,request.Gem,request.Socket,result.MaterialRemaining,assets.Revision,outcome.Replayed,ClientUI="NOT_OBSERVED"}));
            return new("LocalMedalGemUsed",null);
        }
        private static ValueTask SendAsync(RouteContext context,WirePacket packet,byte[] body,CancellationToken token)
            =>SendAsync(context,packet,1,packet.Opcode,body,token);
        private static ValueTask SendAsync(RouteContext context,WirePacket packet,byte @class,ushort opcode,byte[] body,CancellationToken token)
            =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,@class,opcode,packet.Sequence,body),token);
    }
}
