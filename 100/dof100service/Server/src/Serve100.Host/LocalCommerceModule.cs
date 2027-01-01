using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalCommerceModule
{
    private static string AccountCargoFailure(LocalCommerceOutcome outcome)
    {
        string reason=outcome.Result==LocalCommerceStatus.PersistenceFailure?"保存失败，请稍后重试。":outcome.Reason switch
        {
            "Account cargo opening state has changed"=>"请重新打开金库核对当前容量。",
            "Account cargo opening level is insufficient"=>"需要角色达到 60 级。",
            "Account cargo upgrade materials are insufficient"=>$"{outcome.Assets?.AccountCargoCapacity} 格升至 {outcome.Assets?.AccountCargoCapacity+8} 格所需的无色小晶块不足。",
            "Account cargo upgrade gold is insufficient"=>$"金币不足，当前有 {outcome.Assets?.Gold} 金币。",
            "Account cargo next stage requires its native cash purchase"=>"下一阶段需要在商城购买对应的扩容服务。",
            "Account cargo is already at its maximum stage"=>$"已达到上限 {outcome.Assets?.AccountCargoCapacity} 格。",
            "Account cargo resource is unavailable"=>"账号金库配置暂不可用。",
            _=>"当前账号金库操作条件不满足，请重新确认。"
        };
        return "帐号金库 · "+reason;
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> WithCatalog(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,ILocalCommerceCatalog catalog)
    {
        var projections=new ConditionalWeakTable<GameSession,PurchaseProjection>();
        return routes.Select(route=>new KeyValuePair<RouteKey,IFrameHandler>(route.Key,new CatalogHandler(route.Value,catalog,
            route.Key is {Transport:TransportKind.Game,Class:1,Opcode:120 or 143 or 64},projections)));
    }
    private sealed class PurchaseProjection
    {public Guid Owner;public long Epoch;public HashSet<uint> Sent=[];}
    private sealed class CatalogHandler(IFrameHandler inner,ILocalCommerceCatalog catalog,bool reportUnknown,
        ConditionalWeakTable<GameSession,PurchaseProjection> projections) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var limits=catalog.CashPurchaseLimits;
            var result=await inner.HandleAsync(packet,context with
                {CashPurchaseLimits=limits,CashPurchasePolicies=catalog.CashPurchasePolicies,CharacterCashPurchaseLimits=catalog.CharacterCashPurchaseLimits,
                    CharacterCashPurchasePolicies=catalog.CharacterCashPurchasePolicies},token);
            if(reportUnknown && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
            {
                uint[] unknown=assets.CashPurchases.Keys.Where(id=>id!=LocalAutumnPurchaseGifts.Counter&&!LocalNpcPurchaseRules.IsCounter(id)&&!LocalMileageRules.IsProductKey(id)&&!limits.ContainsKey(id)&&!catalog.AccountPurchaseCodes.Contains(id)).Order().ToArray();
                if(unknown.Length!=0)await context.RecordResultAsync("LocalCashPurchaseLimitsUnrecognized",
                    System.Text.Json.JsonSerializer.Serialize(new{Restrictions=unknown,Policy="History retained; unsupported products unavailable; snapshot contains qualified limits"}));
            }
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(catalog.AccountPurchaseCodes.Count!=0&&account?.Selected is not null&&LocalEntryRules.Owns(account,context.Session.Id)
                &&account.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} current&&current.Owner==account.OwnerGuid&&current.Epoch==account.Epoch
                &&current.CharacterId==account.Selected.Id)
            {
                var projection=projections.GetOrCreateValue(context.Session);
                if(projection.Owner!=account.OwnerGuid||projection.Epoch!=account.Epoch)
                {projection.Owner=account.OwnerGuid;projection.Epoch=account.Epoch;projection.Sent.Clear();}
                var codes=catalog.AccountPurchaseCodes.Where(code=>current.CashPurchases.TryGetValue(code,out var purchase)
                    &&purchase.Count>0&&!projection.Sent.Contains(code)).Order().ToArray();
                if(codes.Length!=0)
                {
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,68,packet.Sequence,
                        LocalCommercePackets.PurchasedCodes(codes)),token);
                    projection.Sent.UnionWith(codes);
                }
            }
            return result;
        }
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(LocalGmOperatorService? announcements=null)
    {
        // 03A656BF 检查读包状态，03A656C8 取当前包头，03A656E0 只上报类和编号。
        // 保留独立商业宿主原有入口，但任何 C217 都不能进入修理事务。
        var overflow=new LocalNativeGapModule.Statistics(217);
        BodyProbes.Register(217,overflow);
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,217),overflow);
        ushort[] opcodes=[18,21,22,23,26,64,95,96,134,160,305,306,307,308,393,429,510];
        // Native frames are block-padded with trailing zeros. A parser probe
        // lets the transport pick the real body length instead of trimming a
        // legitimate zero tail from fields such as buy kind, repair quick or
        // sale checksum bytes.
        foreach(ushort probeOpcode in opcodes)
            BodyProbes.Register(probeOpcode,new ParseBodyProbe(body=>ValidateBody(probeOpcode,body)));
        foreach(ushort opcode in opcodes)
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(opcode,announcements));
    }
    private static void ValidateBody(ushort opcode,ReadOnlySpan<byte> body)
    {
        switch(opcode)
        {
            case 18:LocalInventoryDiscardPackets.Read(body);break;
            case 21:LocalCommercePackets.ReadBuy(body);break;
            case 22:LocalCommercePackets.ReadSale(body);break;
            case 23:LocalEquipmentRepairPackets.Read(body);break;
            case 26:LocalCommercePackets.ReadDisassembly(body);break;
            case 64:LocalCommercePackets.ReadCashSelections(MileageAsCash(body));break;
            case 95:LocalCommercePackets.ReadMail(body,false);break;
            case 96:LocalEntryPackets.ReadEmptyRequest(body);break;
            case 134:LocalCommercePackets.ReadMail(body,true);break;
            case 160:LocalCommercePackets.ReadGiftBoxUse(body);break;
            case 305:case 306:LocalAccountCargoPackets.Read(body);break;
            case 307:LocalAccountCargoPackets.ReadGold(body);break;
            case 308:LocalAccountCargoPackets.ReadWithdrawGold(body);break;
            case 393:LocalMagicSealPackets.ReadUnseal(body);break;
            case 429:LocalMagicSealPackets.ReadModify(body);break;
            case 510:LocalCommercePackets.ReadGiftBoxOpen(body);break;
        }
    }
    // C64 首字节 01 = 积分付款（成品服抓包 20261217-145343 @1087/@1092），其余格式与点券购物车相同。
    private static ReadOnlySpan<byte> MileageAsCash(ReadOnlySpan<byte> body)
    {if(body.Length==0||body[0]!=1)return body;var copy=body.ToArray();copy[0]=0;return copy;}

    // 3060 123607 #448..452. The result flags are zero even for PVF attach type 1.
    // Restrict the short update to a single ordinary material reward and a source-only debit.
    internal static (byte[] Ack,byte[] Delta,byte[] Common,byte[] Collection)? MaterialGiftResult(
        LocalCashPackageOpenCommand open,LocalCommerceOutcome outcome)
    {
        if(open is not {RequestOpcode:160,RandomRequest:true} || outcome.SingleGiftSourceSlot!=open.Slot
            || outcome.Assets is not {} assets || outcome.GiftGold!=0 || outcome.GiftCoins!=0
            || outcome.RefreshPersonalCargo || outcome.CargoStageGiftApplied || !outcome.GiftSpecialGrants.IsDefaultOrEmpty
            || outcome.GiftRewards is not [{Template:{Kind:LocalItemKind.Stackable,FirstBagSlot:121,LastBagSlot:176},
                Wallet:null,SpecialProduct:null,Broadcast:false,AttachType:0 or 1} reward]
            || outcome.Grants.IsDefaultOrEmpty || outcome.Grants.Any(g=>g.Location!=0 || g.TemplateId!=reward.TemplateId
                || g.Slot is <121 or >176) || outcome.Grants.Sum(g=>(long)g.Granted)!=reward.Count)return null;
        var ids=outcome.Grants.Select(g=>g.InstanceId).ToHashSet();
        var rows=LocalItemRules.All(assets).Where(r=>r.Location==0 && (r.Slot==open.Slot || ids.Contains(r.InstanceId)))
            .Select(View).ToArray();
        bool cleared=rows.All(r=>r.Slot!=open.Slot);
        if(rows.Length!=ids.Count+(cleared?0:1))return null;
        byte[] delta=LocalAssetsPackets.OrdinaryBagUpdate(null,rows);
        if(cleared)
            delta=new PacketWriter(delta.Length+ItemCore.Width).U8(0).U16(checked((ushort)(rows.Length+1)))
                .Raw(ItemCore.Empty(open.Slot)).Raw(delta.AsSpan(3)).Bytes();
        var ack=LocalCommercePackets.SelectionBoxOpened(outcome.OpenedBoxTemplate,open.Slot,
            [new(reward.TemplateId,reward.Count,0)],open.OpenCount);
        return (ack,delta,LocalAssetsModule.CommonInventoryPacket(assets),LocalFateModule.CollectionPacket(assets));
    }

    private sealed class Handler(ushort opcode,LocalGmOperatorService? announcements) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(opcode==64&&LocalMileageModule.IsMileagePurchase(packet))return await LocalMileageModule.BuyAsync(packet,context,token);
            LocalCommerceCommand command;
            try{command=Parse(packet);}catch(ProtocolException ex)
            {
                await context.RecordResultAsync("LocalCommerceRejected",System.Text.Json.JsonSerializer.Serialize(new{Opcode=opcode,Reason=ex.Message,ClientUI="NOT_OBSERVED"}));
                await Ack(opcode==18?LocalInventoryDiscardPackets.Rejected():opcode==64?LocalCommercePackets.CashRejected(packet.Body.Length>=11?BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(7)):0):LocalCommercePackets.Rejected(opcode==429?(ushort)19:opcode is 23 or 393 || opcode==160 && packet.Body.Length==91?(ushort)0:opcode is 307 or 308?(ushort)10:(ushort)4));
                return new("LocalCommerceRejected",ex.Message);
            }
            long mileageBefore=context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Mileage??-1;
            var result=await context.Session.SubmitAsync(command,token);var outcome=result.Outcome as LocalCommerceOutcome??throw new ProtocolException("Commerce owner omitted its result");
            string? diagnostic=outcome.FailedDiscard is {} failed
                ?$"{outcome.Reason} item={failed.Template} slot={failed.Slot} count={failed.Count}":outcome.Reason;
            await context.RecordResultAsync("LocalCommerce"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {Opcode=opcode,Reason=diagnostic,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,
                Purchase=command is LocalNpcBuyCommand buy?new {context.ChannelId,buy.Shop,buy.Npc,buy.Template,buy.Count,buy.Kind}:null,
                ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalCommerceStatus.LeaseLost)throw new ProtocolException("Commerce account owner is retired");
            if(opcode is 307 or 308 && outcome.Result==LocalCommerceStatus.PersistenceFailure)
            {await Ack(LocalCommercePackets.Rejected(10));return new("LocalCommercePersistenceFailure",outcome.Reason);}
            if(opcode is 305 or 306 && outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                await Ack(LocalCommercePackets.Rejected(outcome.Error));
                await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(AccountCargoFailure(outcome)));
                return new("LocalCommerce"+outcome.Result,outcome.Reason);
            }
            if(outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {await Ack(opcode==18?LocalInventoryDiscardPackets.Rejected():opcode==64?LocalCommercePackets.CashRejected(((LocalCashBuyCommand)command).Commodity,outcome.Result==LocalCommerceStatus.PersistenceFailure?(ushort)20:outcome.Error):LocalCommercePackets.Rejected(opcode==429?(ushort)19:opcode is 23 or 393 || opcode==160 && packet.Body.Length==91?(ushort)0:outcome.Error));
                // Native business rejection refreshes the unchanged wallet and limits. A failed commit is separate.
                if(Serve100.Protocol.Native.NativeGameCodec.Enabled && command is LocalCashBuyCommand &&
                    outcome is {Result:LocalCommerceStatus.Rejected,Error:20,Assets:{} previous} && outcome.Account.Selected is {} buyer &&
                    previous.Owner==outcome.Account.OwnerGuid && previous.Epoch==outcome.Account.Epoch && previous.CharacterId==buyer.Id)
                {
                    await Notice(53,LocalEntryPackets.AccountWallet(previous.Cera,previous.EventCera));
                    await CashLimits(previous);
                }
                if(command is LocalMailClaimCommand&&(outcome.Error==0||outcome.Result==LocalCommerceStatus.PersistenceFailure))
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(MailClaimFailure(outcome)));
                if(command is LocalCashBuyCommand {Lines:[{Commodity:LocalSkillStyles.Commodity,Ordinary:true}]}
                    &&outcome is {Result:LocalCommerceStatus.Rejected,Error:20,Reason:LocalSkillStyles.AlreadyPurchasedReason,
                        Account.Selected.Gameplay.SkillStyles:not null})
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine("该角色已永久开通第二套技能，无需重复购买。"));
                if(command is LocalCashPackageOpenCommand or LocalAvatarBoxCommand)
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine("打开失败："+(
                        outcome.Result==LocalCommerceStatus.PersistenceFailure?"物品保存失败，请稍后重试。"
                        :outcome.PlayerMessage??"服务端校验没有通过，礼盒已保留，请联系管理员查看日志。")));
                else if(command is LocalCashBuyCommand&&outcome.PlayerMessage is {} cashReason)
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine("商城 · "+cashReason+"点券未扣除。"));
                if(command is LocalInventoryDiscardCommand or LocalSellCommand or LocalDisassembleCommand or LocalEquipmentRepairCommand {Quick:1}
                    ||command is LocalNpcBuyCommand)
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(InventoryFailure(command,outcome)));
                return new("LocalCommerce"+outcome.Result,diagnostic);}
            var assets=outcome.Assets??throw new ProtocolException("Commerce result omitted its committed assets");
            switch(command)
            {
                case LocalSkillMaterialConsumeCommand skillMaterial:
                    await Ack(LocalInventoryDiscardPackets.SkillMaterialAccepted(skillMaterial.Rows.Select(r=>new LocalDiscardRow(r.Action,r.Slot,r.Template,r.Count)).ToArray()));
                    var cubeSlot=skillMaterial.Rows.Single().Slot;
                    var cube=assets.Items.SingleOrDefault(item=>item.Location==0&&item.Slot==cubeSlot);
                    await Notice(14,LocalAssetsPackets.OrdinaryBagDelta(null,cube is null?[]:[View(cube)],cube is null?[cubeSlot]:[]));
                    break;
                case LocalInventoryDiscardCommand discard:
                    await Ack(LocalInventoryDiscardPackets.Accepted(discard.Rows.Select(r=>new LocalDiscardRow(r.Action,r.Slot,r.Template,r.Count)).ToArray()));
                    await Bag();break;
                case LocalEquipmentRepairCommand repair:
                    await Ack(LocalEquipmentRepairPackets.Repaired(checked((uint)assets.Gold),repair.List,repair.Slot));
                    if(repair.Npc!=ushort.MaxValue)
                    {
                        var target=LocalItemRules.All(assets).Single(row=>row.Location==repair.List && row.Slot==repair.Slot);
                        var tool=assets.Items.SingleOrDefault(row=>row.Location==0 && row.Slot==repair.Npc);
                        await Notice(14,repair.List==3?LocalAssetsPackets.OrdinaryWornUpdate(repair.Slot,View(target))
                            :LocalAssetsPackets.OrdinaryBagUpdate(null,[View(target)]));
                        await Notice(14,LocalAssetsPackets.OrdinaryBagDelta(null,tool is null?[]:[View(tool)],tool is null?[repair.Npc]:[]));
                        break;
                    }
                    await Bag();
                    await Notice(14,LocalAssetsPackets.OrdinaryWornSet(assets.Worn.Select(View).ToArray()));break;
                case LocalAvatarBoxCommand box:
                    await GiftResult(box.Slot);await GiftBags();break;
                case LocalMagicSealCommand or LocalMagicSealModifyCommand:
                    ushort sealSlot=command is LocalMagicSealCommand unseal?unseal.Slot:((LocalMagicSealModifyCommand)command).Slot;
                    var changed=LocalItemRules.All(assets).Single(r=>r.Location==0 && r.Slot==sealSlot);
                    byte[] update=LocalAssetsPackets.OrdinaryBagUpdate(checked((uint)assets.Gold),[View(changed)]);
                    // The result window reads the updated inventory; clear common command pending after the absolute update.
                    await Notice(14,update);await Ack([1]);break;
                case LocalCashPackageOpenCommand open:
                    if(opcode==160&&!outcome.CompassGrants.IsDefaultOrEmpty&&outcome.GiftRewards.All(r=>r.Template is null&&r.Dedicated is null))
                    {
                        // 233256 #1143..1191: N14 only adds the new compasses. The two result
                        // flags are zero even though the granted ticket is account-bound.
                        var added=LocalWeiyangPackets.Inventory(outcome.CompassGrants.Select(t=>t.Core.ToArray()).ToArray());
                        var rows=outcome.GiftRewards.Select(r=>new LocalSelectionBoxReward(r.TemplateId,r.Count,0)).ToArray();
                        var ack=LocalCommercePackets.SelectionBoxOpened(outcome.OpenedBoxTemplate,open.Slot,rows,open.OpenCount);
                        var bag=LocalAssetsModule.BagPacket(assets);
                        await Notice(14,added);
                        await Ack(ack);
                        await Notice(13,bag);
                        break;
                    }
                    if(opcode==160 && Serve100.Protocol.Native.NativeGameCodec.Enabled && MaterialGiftResult(open,outcome) is {} material)
                    {
                        await Ack(material.Ack);
                        await Notice(14,material.Delta);
                        await Notice(13,material.Common);
                        await Notice(13,material.Collection);
                        break;
                    }
                    if(opcode==510 && outcome.OpenedBoxTemplate==LocalCashPackageRules.SaintPackageId)
                    {
                        // This fixed package answers on 160. The window lists new quantities with zero flags,
                        // while inventory updates carry the absolute committed stacks, including a reused source slot.
                        var rewards=outcome.GiftRewards.Select(row=>new LocalSelectionBoxReward(row.TemplateId,row.Count,0)).ToArray();
                        var grantedIds=outcome.Grants.Where(g=>g.Location==0).Select(g=>g.InstanceId).ToHashSet();
                        var rows=LocalItemRules.All(assets).Where(row=>row.Location==0 && (row.Slot==open.Slot || grantedIds.Contains(row.InstanceId)))
                            .Select(View).ToArray();
                        var response=LocalCommercePackets.SelectionBoxOpened(outcome.OpenedBoxTemplate,open.Slot,rewards);
                        var delta=LocalAssetsPackets.OrdinaryBagDelta(null,rows,rows.Any(row=>row.Slot==open.Slot)?[]:[open.Slot]);
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,160,packet.Sequence,response),token);
                        await Notice(14,delta);
                        await Notice(13,LocalAssetsModule.CommonInventoryPacket(assets));
                        await Notice(13,LocalFateModule.CollectionPacket(assets));
                        break;
                    }
                    if(opcode==160&&outcome.CargoStageGiftApplied)await Ack(LocalCommercePackets.CargoStageGiftOpened(open.Slot));
                    else if(opcode==160)await GiftResult(open.Slot,open.OpenCount);
                    else await Ack(LocalCommercePackets.CashPackageOpened(open.Slot));
                    await GiftBags();
                    if(outcome.RefreshPersonalCargo)await Notice(13,LocalAssetsModule.CargoPacket(assets,2));
                    if(outcome.GiftRewards.Any(r=>r.Wallet is {EventCera:>0}))
                        await Notice(53,LocalEntryPackets.AccountWallet(assets.Cera,assets.EventCera));
                    if(outcome.GiftRewards.Any(r=>r.Dedicated is LocalGiftDedicated.Talisman or LocalGiftDedicated.Rune)
                        &&(outcome.Talismans??context.Session.Snapshot.Get<LocalTalismanState>()) is {} stones)
                        await Notice(13,LocalTalismanModule.Inventory(stones));
                    if(!outcome.CompassGrants.IsDefaultOrEmpty)
                        await Notice(14,LocalWeiyangPackets.Inventory(outcome.CompassGrants.Select(t=>t.Core.ToArray()).ToArray()));
                    break;
                case LocalNpcBuyCommand:
                    if(outcome.Grants.IsDefaultOrEmpty)throw new ProtocolException("NPC purchase omitted actual grant rows");
                    var first=outcome.Grants[0];var row=LocalItemRules.All(assets).Single(r=>r.InstanceId==first.InstanceId);
                    uint medal=checked((uint)LocalItemRules.All(assets).Where(r=>r.Location==0 && r.Slot==2 && r.Template.TemplateId==2).Sum(r=>(long)r.Count));
                    await Ack(LocalCommercePackets.Bought(checked((uint)assets.Gold),medal,checked((uint)assets.Cera),
                        new(first.Slot,first.TemplateId,row.Template.Kind==LocalItemKind.Stackable?first.Granted:row.Attributes.QualitySeed,row.Attributes.Durability,LocalAssetsPackets.ItemRow(View(row)))));
                    foreach(var extra in outcome.Grants.Skip(1))
                    {
                        var added=LocalItemRules.All(assets).Single(r=>r.InstanceId==extra.InstanceId);
                        await Notice(14,new PacketWriter().U8(added.Location).U16(1).Raw(LocalAssetsPackets.ItemRow(View(added))).Bytes());
                    }
                    if(!outcome.ExchangeCounts.IsDefaultOrEmpty)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,707,packet.Sequence,
                            LocalFateExchangeModule.CountsBody(outcome.ExchangeCounts)),token);
                    }
                    if(outcome.RefreshCommonInventory||!outcome.ExchangeCounts.IsDefaultOrEmpty)
                        await Notice(13,LocalAssetsModule.CommonInventoryPacket(assets));
                    await Bag();break;
                case LocalCashBuyCommand cash:
                    for(int i=0;i<cash.Commodities.Length;i++)
                        await Ack(LocalCommercePackets.CashBought(cash.Commodities[i],(uint)i,(uint)(cash.Commodities.Length-1)));
                    await Notice(53,LocalEntryPackets.AccountWallet(assets.Cera,assets.EventCera));
                    // 成品服：0/53 之后紧跟 0/524 积分变动（点券实际扣除额的 1%）。
                    if(mileageBefore>=0&&assets.Mileage>mileageBefore)
                    {
                        var (earned,daily)=await LocalMileageLedger.EarnAsync(context,assets.Mileage-mileageBefore,assets.Mileage,token);
                        await Notice(524,LocalMileagePackets.Change(mileageBefore,assets.Mileage,earned,daily));
                    }
                    // 145343:1296-1302,1366-1372. Send the committed stack count, then the list-1 snapshot.
                    bool stackUpdate=Serve100.Protocol.Native.NativeGameCodec.Enabled &&
                        cash.Lines is [{Ordinary:true,Commodity:105313,CouponTemplate:0}] && outcome.Grants is [{Location:0}];
                    if(stackUpdate)
                    {
                        var stack=LocalItemRules.All(assets).Single(item=>item.InstanceId==outcome.Grants[0].InstanceId);
                        await Notice(14,LocalAssetsPackets.OrdinaryBagUpdate(null,[View(stack)]));
                    }
                    else if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&cash.Lines.Length==1&&cash.Commodity is 105772 or 105773)
                        await Notice(14,LocalAssetsPackets.OrdinaryBagUpdate(checked((uint)assets.Gold),[]));
                    else await Bag();
                    if(outcome.RefreshCharacterSlots)await Notice(66,LocalPremiumPackets.CharacterSlots(LocalCharacterSlots.Capacity(assets.Premium)));
                    if(outcome.RefreshPersonalCargo)await Notice(13,LocalAssetsModule.CargoPacket(assets,2));
                    if(outcome.RefreshAccountCargo)await Notice(13,LocalAssetsModule.CargoPacket(assets,12));
                    if(stackUpdate || outcome.RefreshAvatarCapacity || cash.Lines.Any(row=>!row.Ordinary))await Notice(13,LocalSpecialAssetsPackets.AvatarBag(
                        outcome.Account.Selected!.Gameplay.SpecialAssets.Items.Where(row=>row.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),outcome.Account.Selected!.Gameplay.SpecialAssets.AvatarExpansion));
                    if(outcome.RefreshNameTag)
                    {
                        var actor=LocalEntryModule.View(outcome.Account.Selected!);
                        await Notice(2,LocalActorProjection.Mode1(context,actor));await Notice(2,LocalActorProjection.Mode0(context,actor));
                        if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&actor.NameTag is {} tag)
                            await Notice(833,LocalEquipmentPackets.NameTagStatus(tag));
                    }
                    if(outcome.RefreshSkillStyles)
                    {
                        // Native Mode1 skips the local actor style; Mode0 applies its durable entitlement.
                        var actor=LocalEntryModule.View(outcome.Account.Selected!);
                        await Notice(2,LocalActorProjection.Mode1(context,actor));
                        await Notice(2,LocalActorProjection.Mode0(context,actor));
                        await LocalSkillsModule.ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,token);
                    }
                    if(outcome.RefreshPets)
                    {
                        var special=outcome.Account.Selected!.Gameplay.SpecialAssets;
                        await Notice(13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets));
                        await Notice(105,LocalSpecialAssetsPackets.Creatures(special.Items.Where(row=>row.Pet is not null).Select(row=>LocalSpecialAssetsModule.CreatureView(row,special.TownDisplay,context.PetNames)).ToArray()));
                    }
                    if(stackUpdate || assets.CashPurchases.Count!=0 || context.CharacterCashPurchaseLimits?.Count>0 || context.CashPurchasePolicies?.Count>0)
                        await CashLimits(assets);
                    break;
                case LocalAccountCargoGoldCommand transfer:
                    await Ack(LocalAccountCargoPackets.GoldTransferred(transfer.Amount));
                    // Native ACK mutates carried gold by delta; absolute projections must follow it.
                    await Bag();await Notice(13,LocalAssetsModule.CargoPacket(assets,12));break;
                case LocalAccountCargoUpgradeCommand:
                    await Ack(LocalAccountCargoPackets.Accepted());await Bag();
                    await Notice(13,LocalAssetsModule.CargoPacket(assets,12));break;
                case LocalSellCommand sale:
                    await Ack(LocalCommercePackets.Sold(checked((uint)assets.Gold),sale.Rows.Select(r=>new LocalSaleRow(r.List,r.Slot,r.Count,0)).ToArray()));
                    await Bag();
                    if(sale.Rows.Any(r=>r.List==LocalTalismanPackets.List)
                        &&(outcome.Talismans??context.Session.Snapshot.Get<LocalTalismanState>()) is {} inventory)
                        await Notice(13,LocalTalismanModule.Inventory(inventory));
                    break;
                case LocalDisassembleCommand dis:
                    await Ack(LocalCommercePackets.Disassembled(dis.List,dis.Tool,dis.Slots,outcome.Grants.Select(g=>(g.Slot,g.TemplateId,g.Granted)).ToArray()));await Bag();break;
                case LocalMailReadCommand:
                    await Ack(LocalMailPackets.OpenAccepted(LocalMailboxRules.Project(outcome.Account.Selected!.Gameplay.Mailbox).NotLoaded));await Mail(true);break;
                case LocalMailClaimCommand:
                    // 旧超长信尚有附件时，保留原信并刷新下一批，不能把它作为整封已领移除。
                    await Notice(14,ClaimBagUpdate(outcome));
                    await Ack(LocalCommercePackets.Claimed(outcome.Claims));
                    var mailIds=outcome.Claims.Select(claim=>claim.Mail).Distinct().ToArray();
                    var pending=outcome.Account.Selected!.Gameplay.Mailbox.Mails
                        .Where(m=>m.Attachments.Length>LocalMailboxRules.AttachmentSlots&&!m.FullyClaimed&&mailIds.Contains(m.MailId))
                        .Select(m=>m.MailId).ToHashSet();
                    if(pending.Count<mailIds.Length)await Notice(98,LocalMailPackets.Removed(mailIds.Where(id=>!pending.Contains(id)).ToArray()));
                    if(pending.Count!=0)await Mail(true);
                    if(outcome.Grants.Any(grant=>grant.Location==LocalItemRules.PetConsumableLocation))
                        await Notice(13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets));
                    if(outcome.Grants.Any(grant=>grant.Location==LocalMedalInventory.Location))
                        await Notice(13,LocalAssetsModule.MedalPacket(assets));
                    if(outcome.Grants.Any(grant=>grant.Location==LocalItemRules.CommonInventoryLocation))
                        await Notice(13,LocalAssetsModule.CommonInventoryPacket(assets));
                    break;
                case LocalMailChangeCommand change:
                    await Ack(LocalCommercePackets.MailChanged(change.Ids,change.State));
                    if(change.State!=0)await Mail();break;
                default:throw new ProtocolException("Commerce wire command unsupported");
            }
            if(!outcome.Grants.IsDefaultOrEmpty&&outcome.Grants.Any(grant=>grant.TemplateId==LocalWeiyangCompass.FirstFloor))
                await LocalWeiyangModule.InventoryAsync(context,packet.Sequence,false,token);
            if(opcode==160 && announcements is not null && outcome.Account.Selected is {} giftActor)
            {
                // 本版仅女枪手目标达成礼盒设置 [use broadcast] 1。获得礼盒、等级变更及开盒重放不触发。
                if(outcome is {Apply:true,Result:LocalCommerceStatus.PackageOpened,BroadcastBoxUse:true,
                    OpenedBoxTemplate:LocalEventNoticePackets.GunnerBox})
                    await announcements.BroadcastNativeNoticeAsync(outcome.Account,
                        LocalEventNoticePackets.FemaleGunnerGift(giftActor.Id),true,token);
                foreach(var gift in LocalGiftBoxRules.Notices(outcome))
                {
                    var message=gift.UpgradedGift
                        ?LocalGiftNoticePackets.UpgradedGift(giftActor.Id,outcome.OpenedBoxTemplate,gift.TemplateId,gift.Upgrade)
                        :LocalGiftNoticePackets.Opened(giftActor.Id,outcome.OpenedBoxTemplate,gift.TemplateId,gift.Upgrade);
                    await announcements.BroadcastNativeNoticeAsync(outcome.Account,message,true,token);
                }
            }
            return new("LocalCommerce"+outcome.Result);
            ValueTask Ack(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,body),token);
            ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,packet.Sequence,body),token);
            ValueTask CashLimits(LocalAssetsSnapshot current)=>Notice(851,CashLimitsPacket(current,context.CashPurchaseLimits,
                character:outcome.Account.Selected,characterLimits:context.CharacterCashPurchaseLimits,policies:context.CashPurchasePolicies,
                characterPolicies:context.CharacterCashPurchasePolicies));
            async ValueTask Bag()
            {
                await Notice(13,LocalAssetsModule.BagPacket(assets));
                if(assets.Items.Any(row=>row.Location==7))await Notice(13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets));
                if(assets.Items.Any(row=>row.Location==LocalMedalInventory.Location))await Notice(13,LocalAssetsModule.MedalPacket(assets));
            }
            ValueTask GiftResult(ushort sourceSlot,uint openCount=1)
            {
                List<LocalSelectionBoxReward> all;
                if(!outcome.GiftRewards.IsDefaultOrEmpty)
                {
                    // 以实际抽到的奖励为准。背包差异反推会漏掉帐号共同库存/共享材料的合并行
                    // （那些行不在Location==0），导致回包缺项或为空、客户端断线。
                    var grantedById=new Dictionary<uint,LocalAssetGrantResult>();
                    foreach(var g in outcome.Grants)grantedById.TryAdd(g.TemplateId,g);
                    var specialById=new Dictionary<uint,LocalSpecialAsset>();
                    foreach(var s in outcome.GiftSpecialGrants)specialById.TryAdd(s.Template.TemplateId,s);
                    all=new List<LocalSelectionBoxReward>();
                    foreach(var r in outcome.GiftRewards)
                    {
                        if(r.Wallet is {} w)
                        {
                            if(w.Gold>0)all.Add(new(0,(uint)w.Gold,0));
                            if(w.Coin>0)all.Add(new(1,(uint)w.Coin,0));
                            if(w.EventCera>0)all.Add(new(LocalGiftBoxRules.EventCeraItem,(uint)w.EventCera,0));
                            continue;
                        }
                        byte attach=outcome.GiftRewardAttachTypes.GetValueOrDefault(r.TemplateId,r.AttachType);
                        uint quantity;
                        if(r.SpecialProduct is {} sp)
                            quantity=sp.Template.Kind==LocalSpecialItemKind.Avatar?1u:
                                specialById.TryGetValue(r.TemplateId,out var sa)?sa.Pet?.NativeSerial??sa.Attributes.QualitySeed:0u;
                        else if(r.Template is {Kind:LocalItemKind.Stackable})
                            quantity=r.Count;
                        else
                            quantity=grantedById.TryGetValue(r.TemplateId,out var g)?g.Granted:r.Count;
                        all.Add(new(r.TemplateId,quantity,attach));
                    }
                }
                else
                {
                    var ordinary=outcome.Grants.Select(grant=>
                    {
                        var item=LocalItemRules.All(assets).Single(r=>r.InstanceId==grant.InstanceId);
                        return new LocalSelectionBoxReward(grant.TemplateId,item.Template.Kind==LocalItemKind.Stackable?grant.Granted:item.Attributes.QualitySeed,
                            outcome.GiftRewardAttachTypes[grant.TemplateId]);
                    });
                    var special=outcome.GiftSpecialGrants.Select(row=>new LocalSelectionBoxReward(row.Template.TemplateId,
                        row.Template.Kind==LocalSpecialItemKind.Avatar?1:row.Pet?.NativeSerial??row.Attributes.QualitySeed,
                        outcome.GiftRewardAttachTypes[row.Template.TemplateId]));
                    var wallet=new List<LocalSelectionBoxReward>();
                    if(outcome.GiftGold>0)wallet.Add(new(0,outcome.GiftGold,0));
                    if(outcome.GiftCoins>0)wallet.Add(new(1,outcome.GiftCoins,0));
                    all=ordinary.Concat(special).Concat(wallet).ToList();
                }
                return Ack(LocalCommercePackets.SelectionBoxOpened(outcome.OpenedBoxTemplate,sourceSlot,all.ToArray(),openCount));
            }
            async ValueTask GiftBags()
            {
                await Bag();var special=outcome.Account.Selected!.Gameplay.SpecialAssets;
                if(outcome.GiftSpecialGrants.Any(row=>row.Template.Kind==LocalSpecialItemKind.Avatar))
                    await Notice(13,LocalSpecialAssetsPackets.AvatarBag(special.Items.Where(row=>row.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),special.AvatarExpansion));
                if(outcome.GiftSpecialGrants.Any(row=>row.Template.Kind!=LocalSpecialItemKind.Avatar))
                {
                    await Notice(13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets));
                    await Notice(105,LocalSpecialAssetsPackets.Creatures(special.Items.Where(row=>row.Pet is not null).Select(row=>LocalSpecialAssetsModule.CreatureView(row,special.TownDisplay,context.PetNames)).ToArray()));
                }
            }
            ValueTask Mail(bool opening=false)=>ProjectMailboxAsync(context,packet.Sequence,outcome.Account,token,opening);
        }
        internal static string MailClaimFailure(LocalCommerceOutcome outcome)
            =>"邮箱 · 本次领取未取出，"+(outcome.Result==LocalCommerceStatus.PersistenceFailure?"背包变动未能保存，请稍后重试。":outcome.Reason switch
            {
                "Carried inventory weight would exceed the character limit"=>"负重已满，请先整理背包。",
                "Carried gold would exceed the prepared level limit"=>"领取后金币余额会超过上限。",
                "Mail transfer requires an exact unlocked, unexpired committed escrow instance"=>"邮件里的物品已过期。",
                "Mail claim is outside the published mailbox page" or "Mail claim is absent, deleted or already claimed"
                    or "Mail assets are already claimed"=>"邮件状态有变化，请重新打开邮箱。",
                "Saved ordinary asset has no authoritative weight metadata"=>"请核对附件资料或数量。",
                _=>"服务端校验没有通过，不是背包空间问题，请联系管理员查看日志。"
            });
        private static string InventoryFailure(LocalCommerceCommand command,LocalCommerceOutcome outcome)
        {
            string action=command switch
            {
                LocalSellCommand=>"出售",LocalInventoryDiscardCommand=>"丢弃",LocalDisassembleCommand=>"分解",LocalNpcBuyCommand=>"购买",LocalEquipmentRepairCommand=>"紧急修理",
                _=>throw new InvalidOperationException("Unsupported inventory failure command")
            };
            string reason=outcome.Result==LocalCommerceStatus.PersistenceFailure?"物品保存失败，请稍后重试。":command is LocalNpcBuyCommand&&outcome.PlayerMessage is {} text0?text0:outcome.Reason switch
            {
                "Disassembly requires equipment from the bag"=>"请重新选择装备栏中要分解的物品。",
                "Acquired equipment forbids disassembly"=>"所选装备中含有禁止分解的物品。",
                "Fused equipment cannot be disassembled"=>"所选装备已融合，请先分离。",
                "PVF prohibits equipment disassembly"=>"所选装备中含有禁止分解的物品。",
                "Asset destination category is full"=>"分解产物放不下，请检查材料栏空位和叠放上限。",
                "Carried gold would exceed the prepared level limit"=>"角色携带金币已达到上限，请先存入金库或减少携带金币。",
                "Sale product is unavailable or requires unsupported rules"=>"该物品不允许出售或出售规则尚未接入。",
                "Talisman sale source is locked or invalid"=>"只能出售背包中未锁定的护石和符文。",
                "NPC/shop has no supported binding in the declared dungeon room"=>"当前地下城的商店与资源不符，请重新打开商店。",
                "Commerce requires a ready town or qualified dungeon merchant"=>"当前场景还不能交易，请在城镇或通关后打开商店。",
                "Inventory discard source changed"=>"物品位置或数量已变化，请重新打开背包。",
                "Inventory discard protected category"=>"特殊物品不能从普通背包丢弃。",
                "Inventory discard locked"=>"物品已锁定，请先解锁。",
                "Inventory discard expired"=>"物品已到期，不能手动丢弃。",
                "Inventory discard resource unavailable"=>"无法核对当前物品资源，请向管理员反馈物品ID。",
                "Inventory discard template changed"=>"物品属性与当前资源不符，请向管理员反馈物品ID。",
                "Inventory discard not permitted"=>"当前物品规则不允许丢弃。",
                "Asset source expired"=>"物品已超过使用期限。",
                "Asset source locked"=>"物品已锁定，请先解锁。",
                "Asset source quantity or identity changed"=>"物品或数量已变化，请重新打开背包。",
                "Sale source is absent" or "Inventory discard source is absent"=>"该位置已没有物品，请重新打开背包。",
                "Shop wire NPC has no visible qualified placement in the current area/story phase"=>"当前商店不可用，请重新打开可交易的NPC商店。",
                "NPC/shop/job/product is unavailable or has unsupported rules"=>"该商店没有可供当前职业购买的此商品。",
                "NPC purchase limit reached" or "Seria account daily purchase limit reached"=>"该商品已达到限购数量。",
                "Insufficient unexpired Seria account common coins"=>"可用的账号兑换硬币不足。",
                "Insufficient NPC purchase gold" or "Insufficient gold" or "Insufficient gold for equipment repair"=>"金币不足。",
                "Emergency repair requires a ready town or a living character in a loaded dungeon room"=>"当前场景不能修理，请在房间加载完成且角色存活时再试。",
                {} text when text.StartsWith("Insufficient eligible NPC purchase material",StringComparison.Ordinal)=>"可用兑换材料不足，请检查数量、锁定和使用期限。",
                _=>"当前物品状态不满足操作条件，请重新确认物品数量及所在位置。"
            };
            return action+"失败："+reason+(outcome.FailedDiscard is {} row?$"（物品ID：{row.Template}，格位：{row.Slot}）":"");
        }
        private LocalCommerceCommand Parse(WirePacket packet)
        {
            switch(opcode)
            {
                case 307:case 308:
                    return new LocalAccountCargoGoldCommand(packet.Sequence,opcode==307,opcode==307?LocalAccountCargoPackets.ReadGold(packet.Body):LocalAccountCargoPackets.ReadWithdrawGold(packet.Body));
                case 305:case 306:
                    LocalAccountCargoPackets.Read(packet.Body);return new LocalAccountCargoUpgradeCommand(packet.Sequence,opcode==305);
                case 18:
                    var discard=LocalInventoryDiscardPackets.Read(packet.Body);
                    var rows=discard.Rows.Select(r=>new LocalInventoryDiscardLine(r.Action,r.Slot,r.Template,r.Count)).ToImmutableArray();
                    return rows.All(r=>LocalSkillMaterialConsumeRules.IsMaterialOperation(r.Action))
                        ?new LocalSkillMaterialConsumeCommand(packet.Sequence,discard.List,discard.Context,discard.State,rows)
                        :new LocalInventoryDiscardCommand(packet.Sequence,discard.List,discard.Context,discard.State,rows);
                case 23:var repair=LocalEquipmentRepairPackets.Read(packet.Body);return new LocalEquipmentRepairCommand(packet.Sequence,repair.List,repair.Slot,repair.Npc,repair.Mode,repair.Quick);
                case 393:var unseal=LocalMagicSealPackets.ReadUnseal(packet.Body);return new LocalMagicSealCommand(packet.Sequence,unseal.EquipmentSlot,unseal.ScrollSlot);
                case 429:var modify=LocalMagicSealPackets.ReadModify(packet.Body);return new LocalMagicSealModifyCommand(packet.Sequence,modify.EquipmentSlot,modify.Index);
                case 160:var selected=LocalCommercePackets.ReadGiftBoxUse(packet.Body);return new LocalCashPackageOpenCommand(packet.Sequence,selected.Slot)
                    {RequestOpcode=160,OpenCount=selected.OpenCount,Category=selected.Category,Subcategory=selected.Subcategory,RandomRequest=selected.Random,
                        Candidates=selected.Candidates.Select(c=>new LocalGiftBoxRequestChoices(
                            c.Items.Select(id=>new LocalGiftBoxSelection(id,0)).ToImmutableArray(),
                            c.Attributes.Select(a=>new LocalGiftBoxAttributeSelection(a.TemplateId,a.Ability)).ToImmutableArray())).ToImmutableArray()};
                case 510:var box=LocalCommercePackets.ReadGiftBoxOpen(packet.Body);return new LocalCashPackageOpenCommand(packet.Sequence,box.Slot)
                    {Selections=box.Selections.Select(s=>new LocalGiftBoxSelection(s.TemplateId,s.Option)).ToImmutableArray()};
                case 21:var buy=LocalCommercePackets.ReadBuy(packet.Body);return new LocalNpcBuyCommand(packet.Sequence,buy.TemplateId,buy.Count,buy.Npc,buy.Shop){Kind=buy.Kind};
                case 22:var sale=LocalCommercePackets.ReadSale(packet.Body);return new LocalSellCommand(packet.Sequence,sale.Npc,sale.Shop,sale.Rows.Select(r=>new LocalSaleInput(r.List,r.Slot,r.Count)).ToImmutableArray());
                case 26:var dis=LocalCommercePackets.ReadDisassembly(packet.Body);return new LocalDisassembleCommand(packet.Sequence,dis.List,dis.ToolSlot,dis.Npc,dis.Slots.ToImmutableArray());
                case 64:
                    var cash=LocalCommercePackets.ReadCashSelections(packet.Body);
                    return new LocalCashBuyCommand(packet.Sequence,cash.Select(row=>row.Commodity).ToImmutableArray())
                        {Selections=cash.Select(row=>new LocalCashBuySelection(row.Commodity,row.AvatarFlag,row.AbilityId,row.PurchaseModel)
                            {CouponTemplate=row.CouponTemplate,CouponSlot=row.CouponSlot}).ToImmutableArray()};
                case 95:var claim=LocalCommercePackets.ReadMail(packet.Body,false);return new LocalMailClaimCommand(packet.Sequence,claim.Ids.ToImmutableArray());
                case 96:LocalEntryPackets.ReadEmptyRequest(packet.Body);return new LocalMailReadCommand();
                case 134:var change=LocalCommercePackets.ReadMail(packet.Body,true);return new LocalMailChangeCommand(packet.Sequence,change.Ids.ToImmutableArray(),change.State);
                default:throw new ProtocolException("Commerce opcode unsupported");
            }
        }
    }
    private static LocalBagItemView View(LocalItemAsset row)=>LocalAssetsModule.ItemView(row);
    public static byte[] CashLimitsPacket(LocalAssetsSnapshot assets,IReadOnlyDictionary<uint,uint>? limits=null,DateTimeOffset? now=null,
        LocalCharacter? character=null,IReadOnlyDictionary<uint,uint>? characterLimits=null,IReadOnlyDictionary<uint,LocalCashPurchasePolicy>? policies=null,
        IReadOnlyDictionary<uint,LocalCashPurchasePolicy>? characterPolicies=null)
    {
        // The no-catalog overload retains the preexisting, proven schema9 restriction only.
        limits??=System.Collections.Immutable.ImmutableDictionary<uint,uint>.Empty.Add(310,1);
        if(limits.Any(row=>row.Key is 0 or >int.MaxValue || row.Value is 0 or >byte.MaxValue))
            throw new ProtocolException("Cash purchase limit definition is invalid");
        if(policies is not null && policies.Any(row=>row.Value is null || !limits.TryGetValue(row.Key,out uint limit)
            || limit!=row.Value.Limit))
            throw new ProtocolException("Account cash purchase period disagrees with the frozen catalog");
        var instant=now??DateTimeOffset.UtcNow;
        var rows=limits.Select(row=>
        {
            var period=policies?.GetValueOrDefault(row.Key)?.Period??LocalCashPurchasePeriod.Weekly;
            var purchase=assets.CashPurchases.GetValueOrDefault(row.Key);
            var window=LocalCashPurchaseLimits.Resolve(period,instant,purchase);
            uint remaining=window.Future || window.Used>=row.Value?0:row.Value-window.Used;
            return(row.Key,checked((uint)window.Reset),remaining);
        }).ToList();
        if(characterLimits is {Count:>0})
        {
            if(character is null || character.Gameplay.CharacterCashPurchases is not {} purchases
                || characterLimits.Any(row=>row.Key is 0 or >int.MaxValue || row.Value is 0 or >byte.MaxValue || limits.ContainsKey(row.Key))
                || purchases.Count>4096 || purchases.Any(row=>row.Key is 0 or >int.MaxValue || row.Value is null
                    || row.Value.PeriodStart<=0 || row.Value.Count>byte.MaxValue))
                throw new ProtocolException("Character cash purchase projection is unavailable or invalid");
            if(characterPolicies is not null&&characterPolicies.Any(row=>row.Value is null||!characterLimits.TryGetValue(row.Key,out uint limit)
                ||limit!=row.Value.Limit))
                throw new ProtocolException("Character cash period disagrees with the frozen catalog");
            foreach(var row in characterLimits)
            {
                var purchase=purchases.GetValueOrDefault(row.Key);
                var period=characterPolicies?.GetValueOrDefault(row.Key)?.Period??LocalCashPurchasePeriod.Daily;
                var window=LocalCashPurchaseLimits.Resolve(period,instant,purchase);
                uint remaining=window.Future||window.Used>=row.Value?0:row.Value-window.Used;
                rows.Add((row.Key,checked((uint)window.Reset),remaining));
            }
        }
        return LocalCommercePackets.CashPurchaseLimits(rows.OrderBy(row=>row.Key).ToArray());
    }
    public static (ushort Opcode,byte[] Body)[] MailboxProjection(LocalAccountSnapshot account,bool announceUnread=true)
    {
        var page=LocalMailboxRules.Project(account.Selected!.Gameplay.Mailbox);
        var pages=LocalMailPackets.MailboxPages(Mails(page),page.NotLoaded).Select(body=>((ushort)97,body));
        return announceUnread?[..pages,(99,LocalMailPackets.AlarmCount(page.Unread))]:[..pages];
    }
    public static async ValueTask ProjectMailboxAsync(RouteContext context,ushort sequence,LocalAccountSnapshot account,CancellationToken token,bool opening=false,bool reset=false)
    {
        var page=LocalMailboxRules.Project(account.Selected!.Gameplay.Mailbox);
        var bodies=LocalMailPackets.MailboxPages(Mails(page),page.NotLoaded);
        var effect=await context.Session.SubmitAsync(new LocalMailAlarmCommand(opening,reset),token);
        var plan=(effect.Outcome as LocalMailAlarmOutcome)?.Plan??throw new ProtocolException("Mailbox projection lost its notification owner");
        if(plan.Next.Owner!=account.OwnerGuid || plan.Next.Epoch!=account.Epoch || plan.Next.CharacterId!=account.Selected.Id
            || plan.Revision!=account.Selected.Revision || plan.UnreadStamp!=page.UnreadStamp)
            throw new ProtocolException("Mailbox projection differs from its current notification owner");
        byte[]? alarm=plan.Count is {} count?LocalMailPackets.AlarmCount(count):null;
        foreach(var body in bodies)await Notice(97,body);
        if(alarm is not null)await Notice(99,alarm);
        await context.Session.SubmitAsync(new LocalMailAlarmSentCommand(plan),token);
        ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,sequence,body),token);
    }
    public static async ValueTask ProjectMailAlarmAsync(RouteContext context,ushort sequence,LocalAccountSnapshot account,CancellationToken token)
    {
        var page=LocalMailboxRules.Project(account.Selected!.Gameplay.Mailbox);
        var effect=await context.Session.SubmitAsync(new LocalMailAlarmCommand(),token);
        var plan=(effect.Outcome as LocalMailAlarmOutcome)?.Plan??throw new ProtocolException("Mail alarm lost its notification owner");
        if(plan.Next.Owner!=account.OwnerGuid||plan.Next.Epoch!=account.Epoch||plan.Next.CharacterId!=account.Selected.Id
            ||plan.Revision!=account.Selected.Revision||plan.UnreadStamp!=page.UnreadStamp)
            throw new ProtocolException("Mail alarm differs from its current committed mailbox");
        if(plan.Count is {} count)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,99,sequence,LocalMailPackets.AlarmCount(count)),token);
        await context.Session.SubmitAsync(new LocalMailAlarmSentCommand(plan),token);
    }
    // NOTI14 carries absolute post-claim rows for the ordinary bag. Only rows actually
    // changed by this claim are sent, plus the wallet row when a claimed letter carries gold.
    private static byte[] ClaimBagUpdate(LocalCommerceOutcome outcome)
    {
        var assets=outcome.Assets??throw new ProtocolException("Mail claim omitted its committed assets");
        var changed=outcome.Grants.Where(grant=>grant.Location==0).Select(grant=>grant.InstanceId).ToHashSet();
        var rows=LocalItemRules.All(assets).Where(row=>row.Location==0 && changed.Contains(row.InstanceId)).Select(View).ToArray();
        var mailbox=outcome.Account.Selected!.Gameplay.Mailbox;
        bool wallet=outcome.Claims.Any(claim=>mailbox.Mails.Any(mail=>mail.MailId==claim.Mail && mail.Gold>0));
        return LocalAssetsPackets.OrdinaryBagUpdate(wallet?checked((uint)assets.Gold):null,rows);
    }
    private static LocalMailView[] Mails(LocalMailboxPage page)=>page.Mails.Select(m=>new LocalMailView(m.MailId,m.Sender,m.Body,m.Gold,m.Created,
        m.Attachments.Where(a=>page.ClaimToMail.ContainsKey(a.ClaimId)).Select(a=>new LocalMailAttachmentView(a.ClaimId,new(a.Asset.Slot,a.Asset.Template.TemplateId,a.Asset.Template.Kind==LocalItemKind.Stackable?a.Asset.Count:a.Asset.Attributes.QualitySeed,
            a.Asset.Attributes.Durability,LocalAssetsPackets.ItemRow(View(a.Asset))),a.Claimed)).ToArray(),m.Read,m.Saved,m.Deleted,m.GoldClaimed)).ToArray();
}
