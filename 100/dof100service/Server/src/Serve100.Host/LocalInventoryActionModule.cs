using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalInventoryActionModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,ILocalQuestCatalog quests,LocalTitleQuestModule titles,SqliteStateStore store,
        ILocalInventoryActionCatalog catalog,ILocalAvatarDyeCatalog? dyes=null)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:44 or 272 or 507}
                ?new(route.Key,new Handler(quests,titles,store,catalog,route.Value,dyes))
                :route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:26 or 80 or 120 or 143}
                ?new(route.Key,new EpicProjection(store,route.Value)):route;
        foreach(ushort opcode in new ushort[]{404,405,549,780,1788,1902})
        {
            BodyProbes.Register(opcode,new ParseBodyProbe(body=>Parse(opcode,0,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(quests,titles,store,catalog,null,dyes));
        }
    }
    public static byte[] EpicList(IReadOnlyDictionary<uint,uint> pieces)
    {
        var writer=new PacketWriter().U8(0).U32((uint)pieces.Count);
        foreach(var (id,amount) in pieces.OrderBy(p=>p.Key))writer.U32(id).U32(amount);
        return writer.Bytes();
    }
    private static async ValueTask Pieces(SqliteStateStore store,RouteContext context,ushort sequence,CancellationToken token)
    {
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:not null} account
            &&await store.ReadEpicPiecesAsync(account,token) is {} pieces)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1140,sequence,EpicList(pieces)),token);
    }
    private sealed class EpicProjection(SqliteStateStore store,IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome is "LocalEntryTownReady" or "LocalCommerceDisassembled" or "LocalEquipmentDestroyed")await Pieces(store,context,packet.Sequence,token);
            return result;
        }
    }
    public static LocalInventoryActionCommand? Parse(ushort opcode,ushort sequence,ReadOnlySpan<byte> body,Func<uint,bool>? opensWindow=null,
        Func<ushort,uint>? bagTemplate=null,Func<uint,LocalInventoryAction?>? dungeonTicket=null)
    {
        if(opcode==44)
        {
            var use=LocalPotionPackets.Read(body);
            if(use.List!=0)return null;
            if(dungeonTicket?.Invoke(use.TemplateId)==LocalInventoryAction.DaybreakExtra)
                return new(LocalInventoryAction.DaybreakExtra,sequence,use.Slot,Template:use.TemplateId);
            if(LocalInventoryActionRules.GunbladerBook(use.TemplateId))
                return new(LocalInventoryAction.Open,sequence,use.Slot,Template:use.TemplateId);
            if(LocalInventoryActionRules.Volume(use.TemplateId))
                return new(LocalInventoryAction.StoryBook,sequence,use.Slot,Template:use.TemplateId);
            return use.TemplateId is LocalInventoryActionRules.Ticket or LocalInventoryActionRules.Converter||opensWindow?.Invoke(use.TemplateId)==true
                ?new(LocalInventoryAction.Open,sequence,use.Slot,Template:use.TemplateId):null;
        }
        if(opcode==507)
        {
            var book=LocalQuestTicketPackets.Read(body);
            // FreshRoot Revelation.cs 的 C507 按普通背包实物分流，动作值仅回显，服务端再核对当前槽和 PVF。
            if(book.List==0&&bagTemplate?.Invoke(book.Slot) is >0 and var ticket&&dungeonTicket?.Invoke(ticket) is {} action
                &&action is LocalInventoryAction.RevelationExtra or LocalInventoryAction.RevelationRewardExtra)
            {
                if(book.Reserved!=0||book.Argument0!=0||book.Argument1!=0||book.Action==139)
                    throw new ProtocolException("Invalid Revelation voucher operands");
                return new(action,sequence,book.Slot,Template:ticket);
            }
            // This build dispatches [story book] at 139 (03A07D61), not 115's 137.
            if(book.Action!=139)return null;
            if(book.List!=0||book.Reserved!=0||book.Argument0 is 0 or >=30000||book.Argument1!=0)
                throw new ProtocolException("Invalid story book chapter or source");
            return new(LocalInventoryAction.StoryBook,sequence,book.Slot,Target:(ushort)book.Argument0);
        }
        if(opcode==272)
        {
            var bead=LocalEquipmentCraftPackets.ReadBead(body);
            if(bead.TargetList!=7&&!(bead.TargetList==3&&bead.TargetSlot==26))return null;
            if(bead.SourceList!=0||bead.Selection!=0)throw new ProtocolException("Invalid creature enchantment source or choice");
            return new(LocalInventoryAction.PetBead,sequence,bead.SourceSlot,bead.TargetList,bead.TargetSlot);
        }
        if(opcode==780&&body.Length==4)
            return new(LocalInventoryAction.CraftEpic,sequence,0,Template:new PacketReader(body).U32());
        if(opcode is 404 or 405&&body.Length==20)
        {
            var r=new PacketReader(body);
            int list=r.I32(),slot=r.I32();uint item=r.U32();int category=r.I32(),cell=r.I32();
            if(list is not (0 or 3)||slot is <-1 or >=ushort.MaxValue||slot==-1&&(list!=0||opcode!=405)
                ||category is <0 or >4||cell is <0 or >=256||item==uint.MaxValue
                ||item==0&&!(opcode==405&&list==3&&slot==13))
                throw new ProtocolException("Invalid title coordinates");
            return new(opcode==404?LocalInventoryAction.DepositTitle:LocalInventoryAction.WithdrawTitle,
                sequence,slot==-1?ushort.MaxValue:(ushort)slot,(byte)list,(ushort)category,(ushort)cell,Template:item);
        }
        if(opcode==1788&&body.Length==29)
        {
            var r=new PacketReader(body[13..]);
            uint gear=r.U32(),socket=r.U32(),emblem=r.U32(),ticket=r.U32();
            if(gear>ushort.MaxValue||socket>1||emblem>ushort.MaxValue||ticket>ushort.MaxValue)
                throw new ProtocolException("Invalid bright emblem selection");
            return new(LocalInventoryAction.BrightUpgrade,sequence,(ushort)ticket,Target:(ushort)gear,Material:(ushort)emblem,Extra:(ushort)socket);
        }
        if(opcode==1902&&body.Length is 12 or 25)
        {
            var r=new PacketReader(body[^12..]);
            ushort a=r.U16(),b=r.U16(),c=r.U16();
            if(r.U32()!=0)throw new ProtocolException("Invalid pattern converter reserved bits");
            return new(LocalInventoryAction.Pattern,sequence,r.U16(),Target:a,Material:b,Extra:c);
        }
        if(opcode==549&&body.Length==9)
        {
            var r=new PacketReader(body);
            ushort source=r.U16(),gear=r.U16();
            if(r.U8()!=0||r.U32()!=0)throw new ProtocolException("Unsupported vault target");
            return new(LocalInventoryAction.Transport,sequence,source,Target:gear);
        }
        throw new ProtocolException("Invalid inventory use body");
    }

    private sealed class Handler(ILocalQuestCatalog quests,LocalTitleQuestModule titles,SqliteStateStore store,
        ILocalInventoryActionCatalog catalog,IFrameHandler? inner,ILocalAvatarDyeCatalog? dyes=null):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var opcode=packet.Opcode;
            ValueTask Send(byte cls,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
            LocalInventoryActionCommand? use=null;
            async ValueTask<RouteResult> Failure(string? reason,ushort titleError=20)
            {
                await Send(1,opcode,opcode is 404 or 405?new PacketWriter().U8(0).U16(titleError).U32(use?.List??0).U32(use?.Target??0).Bytes()
                    :opcode==44?LocalPotionPackets.Rejected(LocalPotionPackets.Read(packet.Body))
                    :opcode==507?LocalQuestTicketPackets.Rejected(LocalQuestTicketPackets.Read(packet.Body))
                    :LocalEquipmentCraftPackets.Rejected(opcode switch {1788=>1,780=>3,_=>20}));
                return new("LocalInventoryActionRejected",reason);
            }
            uint Template(ushort slot)=>context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Items
                .SingleOrDefault(item=>item.Location==0&&item.Slot==slot)?.Template.TemplateId??0;
            try{use=Parse(opcode,packet.Sequence,packet.Body,id=>catalog.StoneType(id) is not null||catalog.OpensConverter(id)||dyes?.GetDye(id) is not null,Template,catalog.DungeonTicket);}
            catch(ProtocolException ex)
            {
                if(opcode==44||opcode==507&&packet.Body.Length!=19)return await inner!.HandleAsync(packet,context,token);
                return await Failure(ex.Message);
            }
            if(use is null)return await inner!.HandleAsync(packet,context,token);
            // 03B43F27：卸下时紧随 C404 的 C405 针对客户端原先的空格。成功会把刚存回的称号再穿上。
            // 033E0F93：错误 2 静默解锁穿戴栏和指定页，不能把 0 当作任意物品号。
            if(opcode==405&&use.Template==0)return await Failure("Empty worn title selection",2);
            if(opcode is 404 or 405&&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} owner
                &&titles.ImportedCell(context.Session,owner,use.Target,use.Material))
                return await Failure("Imported title entry has no verified inventory identity");
            var displayed=opcode is 404 or 405?context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.CloneTitle:null;
            var effect=await context.Session.SubmitAsync(use,token);
            var result=effect.Outcome as LocalInventoryActionResult??throw new ProtocolException("Item action omitted its result");
            if(result.Status=="LeaseLost")throw new ProtocolException("Inventory owner retired");
            if(result.Status is not ("Used" or "Opened" or "TitleReplayed")||result.Assets is not {} assets)return await Failure(result.Reason??result.Status);
            var actor=result.Account.Selected!;
            if(opcode is 404 or 405)
            {
                var row=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==use.List&&x.Slot==result.Slot);
                var view=row is null?null:LocalAssetsModule.ItemView(row);
                await Send(1,opcode,new PacketWriter().U8(1).U32(use.List).U32(result.Slot).U32(use.Target).U32(use.Material).Bytes());
                if(use.List==0)
                    await Send(0,14,view is null?LocalAssetsPackets.OrdinaryBagDelta(null,[],[result.Slot])
                        :LocalAssetsPackets.OrdinaryBagUpdate(null,[view]));
                else
                {
                    if(result.ReturnedToBag is {} bagSlot)
                    {
                        var displaced=assets.Items.Single(x=>x.Location==0&&x.Slot==bagSlot);
                        await Send(0,14,LocalAssetsPackets.OrdinaryBagUpdate(null,[LocalAssetsModule.ItemView(displaced)]));
                    }
                    await Send(0,14,LocalAssetsPackets.OrdinaryWornUpdate(result.Slot,view));
                    await titles.RefreshTitleAsync(context,actor,packet.Sequence,token,worn:true,replay:result.Status=="TitleReplayed");
                }
                // 右键和「佩戴称号」共用 S404/S405。客户端按坐标移动原对象，再在 033E0F5F 重算佩戴标记。
                // 精灵 GameServer.TitleBook：正常穿脱不要在两次回执之间用 N344 清空整页并重建对象。
                bool refreshPage=use.List==0||result.ReturnedToBag!=null||result.Status=="TitleReplayed";
                if(refreshPage)await Send(0,LocalTitleQuestPackets.Category,titles.Project(context.Session,actor,use.Target));
                // 穿戴分支已给本人发过 Mode1。重建整页才需恢复动画，取走展示物仍同步清除。
                if(use.List==0&&displayed!=actor.Gameplay.CloneTitle)
                    await titles.RefreshTitleAsync(context,actor,packet.Sequence,token);
                if(displayed is not null&&(refreshPage||displayed!=actor.Gameplay.CloneTitle))
                    await Send(1,LocalTitleQuestPackets.Clone,LocalTitleQuestPackets.CloneResult(actor.Gameplay.CloneTitle?.Visible(
                        actor.Gameplay.StoredTitles,DateTimeOffset.UtcNow.ToUnixTimeSeconds())??0));
                return new(result.Status=="TitleReplayed"?"LocalPhysicalTitleReplayed":"LocalPhysicalTitleMoved");
            }
            if(opcode==44)
            {
                await Send(1,44,LocalPotionPackets.Accepted(LocalPotionPackets.Read(packet.Body)));
                if(result.Status=="Opened")
                {
                    if(LocalInventoryActionRules.GunbladerBook(use.Template))
                    {
                        var retained=LocalItemRules.All(assets).Single(i=>i.Location==0&&i.Slot==use.Source);
                        await Send(0,14,LocalAssetsPackets.OrdinaryBagUpdate(null,[LocalAssetsModule.ItemView(retained)]));
                    }
                    return new("LocalInventoryActionOpened");
                }
            }
            if(opcode==507)await Send(1,507,LocalQuestTicketPackets.Accepted(LocalQuestTicketPackets.Read(packet.Body)));
            if(use.Action is LocalInventoryAction.DaybreakExtra or LocalInventoryAction.RevelationExtra or LocalInventoryAction.RevelationRewardExtra)
            {
                await Send(0,14,LocalAssetsPackets.OrdinaryBagDelta(null,[],[use.Source]));
                if(use.Action==LocalInventoryAction.DaybreakExtra)
                    await LocalHarlemModule.PublishAsync(context,packet.Sequence,assets,token);
                else
                {
                    await LocalDungeonSpecialRewardsModule.ProjectAsync(context,packet.Sequence,token,revelation:true);
                    await Send(0,707,[]);
                }
                return new("LocalInventoryActionUsed");
            }
            if(opcode==549)
            {
                uint left=assets.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==use.Source)?.Count??0;
                await Send(1,549,new PacketWriter().U8(1).U16(use.Source).U16(use.Target).U16(checked((ushort)left)).U16(result.Slot).U8(0).Bytes());
            }
            if(use.Action==LocalInventoryAction.StoryBook)
            {
                var chapters=LocalStoryBooks.Read(result.Account,actor,quests.StoryBookIds);
                foreach(var packetPart in LocalQuestsModule.StoryPackets(chapters,actor.Name))
                    await Send(0,packetPart.Opcode,packetPart.Body);
                actor=LocalStoryBooks.ForOffers(actor,chapters);
            }
            await Send(0,13,LocalAssetsModule.BagPacket(assets));
            switch(opcode)
            {
                case 44:
                case 507:
                    await Send(0,21,LocalQuestsModule.ProjectionPackets(actor,assets,quests).Single(p=>p.Opcode==21).Body);
                    break;
                case 272:
                    await Send(0,13,LocalSpecialAssetsModule.PetBagPacket(actor,assets));
                    if(use.List==3)
                    {
                        LocalSpecialItemView? Worn(ushort slot)=>actor.Gameplay.SpecialAssets.Items
                            .SingleOrDefault(r=>r.Location==3&&r.Slot==slot&&r.Pet is not null) is {} pet?LocalSpecialAssetsModule.ItemView(pet):null;
                        await Send(0,14,LocalSpecialAssetsPackets.PetWorn(Worn(26),Worn(33),actor.Gameplay.PetSkinUnlocked));
                        await LocalQuestsModule.ProjectEquipmentSlotsAsync(context,packet.Sequence,actor,token);
                    }
                    await Send(1,272,LocalEquipmentCraftPackets.BeadSucceeded(use.List,use.Target));
                    break;
                case 549:await Send(0,13,LocalAssetsModule.CargoPacket(assets,12));break;
                case 780:
                    await Pieces(store,context,packet.Sequence,token);
                    await Send(1,780,[1]);
                    break;
                case 1788:await Send(1,1788,new PacketWriter().U8(1).U32(0).U32(use.Target).Bytes());break;
                case 1902:await Send(1,1902,new PacketWriter().U8(1).U16(result.Slot).U32(result.Item).U8(3).Bytes());break;
            }
            return new("LocalInventoryActionUsed");
        }
    }
}
