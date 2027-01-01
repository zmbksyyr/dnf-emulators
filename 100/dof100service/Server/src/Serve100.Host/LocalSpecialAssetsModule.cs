using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class LocalSpecialAssetsModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,Action<IEnumerable<uint>>? prepareClones=null)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:19}
                ?new(route.Key,new MoveHandler(route.Value,prepareClones)):route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:143 or 120}
                    ?new(route.Key,new ProjectionHandler(route.Value)):route;
    }
    // Pure adapter: root builds ordinary/stat facts first. This method never calls root View and cannot recurse.
    public static LocalCharacterView Decorate(LocalCharacter c,LocalCharacterView basic)
    {
        var state=c.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        var ordinary=basic.Worn.Where(r=>r.Slot>11 && r.Slot is not (>=27 and <=29)).ToList();
        if(ordinary.Count==0)ordinary.AddRange(c.Worn.Select(LocalAssetsModule.EquipmentView));
        if(ordinary.All(r=>r.Slot!=12) && basic.Weapon is {} weapon)ordinary.Add(new(12,weapon.TemplateId,weapon.QualitySeed,weapon.Durability,new byte[119]));
        var now=DateTimeOffset.UtcNow;
        var worn=state.Items.Where(r=>r.Location==3 && r.Template.Kind!=LocalSpecialItemKind.Pet)
            .Select(r=>EquipmentView(r,now)).ToArray();
        // Native appearance rows have a separate linked template and socket
        // block on slot 9. Keep both real inventory rows and their own sockets.
        if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&c.Gameplay.AuraSkinUnlocked
            &&worn.SingleOrDefault(r=>r.Slot==11&&r.AvatarLifetimeSeconds>=0) is {} appearance)
        {
            int main=Array.FindIndex(worn,r=>r.Slot==9&&r.AvatarLifetimeSeconds>=0);
            if(main>=0&&worn[main].TemplateId!=appearance.TemplateId)
                worn[main]=worn[main] with {LinkedTemplateId=appearance.TemplateId,LinkedRaw=appearance.AvatarSockets};
        }
        var pet=state.Items.SingleOrDefault(r=>r.Location==3 && r.Slot==26 && r.Template.Kind==LocalSpecialItemKind.Pet);
        var skin=state.Items.SingleOrDefault(r=>r.Location==3 && r.Slot==33 && r.Template.Kind==LocalSpecialItemKind.Pet);
        return basic with {Worn=ordinary.Concat(worn).OrderBy(r=>r.Slot).ToArray(),Pet=pet is null?null:CreatureView(pet,true),
            PetSkin=skin is null?null:CreatureView(skin),
            Skills=LocalSkillStyles.Page(c.Gameplay,0).Skills.Select(s=>new LocalActorSkillView(s.Slot,s.Id,s.Level)).ToArray(),
            SecondSkills=c.Gameplay.SkillStyles is null?null:LocalSkillStyles.Page(c.Gameplay,1).Skills.Select(s=>new LocalActorSkillView(s.Slot,s.Id,s.Level)).ToArray(),
            SkillStyle=LocalSkillStyles.NativeIndex(c.Gameplay),
            NameTag=LocalCashNameTagRules.Project(c.Gameplay,DateTimeOffset.UtcNow) is {} tag
                ?new LocalNameTagView(tag.TemplateId,checked((uint)tag.ExpiresAt)):null};
    }
    public static LocalEquipmentView EquipmentView(LocalSpecialAsset row)=>EquipmentView(row,DateTimeOffset.UtcNow);
    public static LocalEquipmentView EquipmentView(LocalSpecialAsset row,DateTimeOffset now)
    {
        if(row.Template.Kind==LocalSpecialItemKind.Pet)throw new InvalidDataException("Creature belongs to the dedicated actor endpoint");
        return new(checked((byte)row.Slot),row.Template.TemplateId,row.Attributes.QualitySeed,row.Attributes.Durability,ProjectedCore(row,119))
        {Reinforcement=row.Attributes.Reinforcement,Forge=row.Attributes.Forge,AmplificationType=row.Attributes.VisibleAmplificationType,
            AmplificationValue=row.Attributes.VisibleAmplificationValue,AvatarSockets=row.Avatar?.Sockets.ToArray()??[],AvatarColors=row.Avatar?.Colors.ToArray()??[],
            AvatarLifetimeSeconds=AvatarRemainingSeconds(row,now.ToUnixTimeSeconds()),
            LinkedTemplateId=row.Template.WornSlot<=10&&row.Avatar is {Option:<uint.MaxValue} avatar?avatar.Option:0};
    }
    public static LocalCreatureView CreatureView(LocalSpecialAsset row,bool display=false,ILocalPetNameCatalog? names=null)
        =>CreatureView(row,DateTimeOffset.UtcNow,display,names);
    private static LocalCreatureView CreatureView(LocalSpecialAsset row,DateTimeOffset now,bool display=false,ILocalPetNameCatalog? names=null)
    {
        var p=row.Pet??throw new InvalidDataException("Creature lacks its complete typed detail");
        int remaining=row.Attributes.ExpiresAt is {} expiry
            ?checked((int)Math.Clamp(expiry-now.ToUnixTimeSeconds(),0,int.MaxValue)):-1;
        // TownDisplay in the legacy snapshot has no request owner and defaults false for every account.
        // Project the equipped, unexpired creature; never turn that dormant field into a universal hide switch.
        string nickname=names?.DefaultName(row.Template.TemplateId,row.Template.ResourceHash) is {} defaultName && p.Name==defaultName?"":p.Name;
        return new(row.Template.TemplateId,p.NativeSerial,nickname,p.Level,p.Exp,p.Satiety,p.ModeFlag,p.Evolution,p.EvolutionProgress,p.TailFlag,
            display&&remaining!=0,ProjectedCore(row,119),remaining);
    }
    // 与普通装备一致：旧档只有 typed 期限时只补发送副本，绝不重算到期日。
    private static byte[] ProjectedCore(LocalSpecialAsset row,int length)
    {
        var core=row.Core153.AsSpan(0,length).ToArray();
        if(row.Attributes.ExpiresAt is >0 and <=int.MaxValue
            &&System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(core.AsSpan(56))==0)
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(56),checked((int)row.Attributes.ExpiresAt.Value));
        return core;
    }
    public static LocalSpecialItemView ItemView(LocalSpecialAsset row)=>ItemView(row,DateTimeOffset.UtcNow);
    public static int AvatarRemainingSeconds(LocalSpecialAsset row,long now)
    {
        if(row.Avatar is null || row.Attributes.ExpiresAt is not {} expiry)return 0;
        return expiry<=now?-1:checked((int)Math.Min(expiry-now,int.MaxValue));
    }
    public static LocalSpecialItemView ItemView(LocalSpecialAsset row,DateTimeOffset now)=>new(row.Slot,row.Template.TemplateId,row.Attributes.QualitySeed,row.Attributes.Durability,ProjectedCore(row,153),
        row.Avatar is {} avatar?new(avatar.Sockets.ToArray(),avatar.Colors.ToArray(),avatar.Option):null,row.Pet is null?null:CreatureView(row,now),
        row.Attributes.Reinforcement,row.Attributes.Forge,row.Attributes.VisibleAmplificationType,row.Attributes.VisibleAmplificationValue,row.Attributes.Binding)
        {AvatarLifetimeSeconds=AvatarRemainingSeconds(row,now.ToUnixTimeSeconds())};
    // Every body is built before sending. Root can compose this with ordinary assets, actor, skills and scene restoration.
    public static byte[] PetBagPacket(LocalCharacter c,LocalAssetsSnapshot assets)=>LocalSpecialAssetsPackets.PetBag(
        c.Gameplay.SpecialAssets.Items.Where(r=>r.Location==7).Select(ItemView).ToArray(),
        assets.Items.Where(r=>r.Location==7&&r.Template.PetConsumable).Select(LocalAssetsModule.ItemView).ToArray());
    public static (ushort Opcode,byte[] Body)[] BuildProjection(LocalCharacter c,LocalAssetsSnapshot assets,ILocalPetNameCatalog? names=null)
    {
        var state=c.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);var rows=state.Items;
        return [(13,LocalSpecialAssetsPackets.AvatarBag(rows.Where(r=>r.Location==1).Select(ItemView).ToArray(),state.AvatarExpansion)),
            (13,PetBagPacket(c,assets)),
            (105,LocalSpecialAssetsPackets.Creatures(rows.Where(r=>r.Pet is not null).Select(r=>CreatureView(r,state.TownDisplay,names)).ToArray())),
            (14,LocalSpecialAssetsPackets.ArtifactWorn(rows.Where(r=>r.Location==3 && r.Artifact is not null).Select(ItemView).ToArray())),
            (14,LocalSpecialAssetsPackets.PetWorn(rows.SingleOrDefault(r=>r.Location==3 && r.Slot==26 && r.Pet is not null) is {} pet?ItemView(pet):null,
                rows.SingleOrDefault(r=>r.Location==3 && r.Slot==33 && r.Pet is not null) is {} skin?ItemView(skin):null,c.Gameplay.PetSkinUnlocked)),
            (14,LocalSpecialAssetsPackets.AvatarWorn(rows.Where(r=>r.Location==3 && r.Avatar is not null).Select(ItemView).ToArray(),preserveActorAura:true))];
    }
    private sealed class ProjectionHandler(IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();var result=await inner.HandleAsync(packet,context,token);var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(result.Outcome is not ("LocalEntryTownLoading" or "LocalEntryOculusLoading") || before is not {Phase:LocalEntryPhase.Selected,Selected:{} prior}
                || account is not {Phase:LocalEntryPhase.TownLoading,Selected:{} character} || before.OwnerGuid!=account.OwnerGuid || before.Epoch!=account.Epoch || prior.Id!=character.Id)return result;
            var read=await context.Session.SubmitAsync(new LocalSpecialAssetsReadCommand(),token);
            if(read.Outcome is not LocalSpecialAssetsOutcome {Result:LocalSpecialAssetsStatus.Projected,Assets:{} assets})throw new ProtocolException("Special town projection lost its account lease");
            foreach(var body in BuildProjection(character,assets,context.PetNames))await Notice(context,packet.Sequence,body.Opcode,body.Body,token);
            await LocalCommerceModule.ProjectMailboxAsync(context,packet.Sequence,account,token,reset:true);
            return result;
        }
    }
    private sealed class MoveHandler(IFrameHandler ordinary,Action<IEnumerable<uint>>? prepareClones) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalAssetsPackets.ReadMove(packet.Body);var request=new LocalAssetMove(packet.Sequence,dto.SourceList,dto.SourceSlot,dto.SourceInstance,dto.Count,
                dto.DestinationList,dto.DestinationSlot,dto.DestinationInstance,dto.DestinationStack,dto.ActorIndex,dto.State0,dto.State1);
            if(!LocalSpecialMoveRules.IsSpecialRoute(request))return await ordinary.HandleAsync(packet,context,token);
            if(prepareClones is not null)
            {
                var rows=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.SpecialAssets.Items??[];
                var endpoints=rows.Where(x=>x.Avatar is not null&&x.Template.WornSlot<=7&&
                    (x.Location==(request.SourceList==17?3:request.SourceList)&&x.Slot==request.SourceSlot
                    ||x.Location==(request.DestinationList==17?3:request.DestinationList)&&x.Slot==request.DestinationSlot)).ToArray();
                var ids=endpoints.SelectMany(x=>new[]{x.Template.TemplateId,x.Avatar!.Option}).Where(x=>x!=0).Distinct().ToArray();
                try{await Task.Run(()=>prepareClones(ids),token);}
                catch(InvalidDataException ex)
                {await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,19,packet.Sequence,LocalAssetsPackets.MoveRejected(dto.SourceList,dto.DestinationList)),token);return new("LocalSpecialAssetsRejected",ex.Message);}
            }
            var effect=await context.Session.SubmitAsync(new LocalSpecialAssetsMoveCommand(request),token);
            var result=effect.Outcome as LocalSpecialAssetsOutcome??throw new ProtocolException("Special owner returned an unexpected result");
            await context.RecordResultAsync("LocalSpecialAssets"+result.Result,System.Text.Json.JsonSerializer.Serialize(new{result.Reason,
                Character=result.Account.Selected?.Id,Revision=result.Account.Selected?.Revision,request.SourceList,request.SourceSlot,request.DestinationList,request.DestinationSlot,ClientUI="NOT_OBSERVED"}));
            if(result.Result==LocalSpecialAssetsStatus.LeaseLost)throw new ProtocolException("Special asset owner is retired");
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            bool inDungeon=run is {Phase:LocalDungeonPhase.Ready or LocalDungeonPhase.Loading} && run.Current(result.Account);
            if(result.Result is LocalSpecialAssetsStatus.Rejected or LocalSpecialAssetsStatus.PersistenceFailure)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,19,packet.Sequence,LocalAssetsPackets.MoveRejected(dto.SourceList,dto.DestinationList)),token);
                if((result.RefreshPets||result.RefreshAuras) && result.Account.Selected is {} owner && result.Assets is {} current)
                {
                    var projection=BuildProjection(owner,current,context.PetNames);
                    if(inDungeon)
                    {
                        foreach(var body in DungeonNotices(request,projection))
                            await Notice(context,packet.Sequence,body.Opcode,body.Body,token);
                        return new("LocalSpecialAssets"+result.Result,result.Reason);
                    }
                    var actor=LocalEntryModule.View(owner);
                    if(result.RefreshAuras)
                    {
                        await Notice(context,packet.Sequence,2,LocalActorProjection.Mode1(context,actor,true),token);
                        foreach(int i in new[]{0,5})await Notice(context,packet.Sequence,projection[i].Opcode,projection[i].Body,token);
                        await Notice(context,packet.Sequence,2,LocalActorProjection.Mode0(context,actor),token);
                        return new("LocalSpecialAssets"+result.Result,result.Reason);
                    }
                    if(Serve100.Protocol.Native.NativeGameCodec.Enabled)
                    {
                        foreach(var body in NativePetNotices(context,actor,projection))
                            await Notice(context,packet.Sequence,body.Opcode,body.Body,token);
                        return new("LocalSpecialAssets"+result.Result,result.Reason);
                    }
                    // Mode1 先建立已穿对象，再同步宠物背包、穿戴栏和序列号详情。客户端须重新发起交换。
                    await Notice(context,packet.Sequence,2,LocalActorProjection.Mode1(context,actor,true),token);
                    foreach(int i in new[]{1,4,2})await Notice(context,packet.Sequence,projection[i].Opcode,projection[i].Body,token);
                    await Notice(context,packet.Sequence,2,LocalActorProjection.Mode0(context,actor),token);
                }
                return new("LocalSpecialAssets"+result.Result,result.Reason);
            }
            if(result.Result is not (LocalSpecialAssetsStatus.Moved or LocalSpecialAssetsStatus.Replayed) || result.Move is not {} move || result.Assets is not {} assets)
                throw new ProtocolException("Special move omitted its committed complete projection");
            var c=result.Account.Selected!;var special=BuildProjection(c,assets,context.PetNames);
            List<(ushort Opcode,byte[] Body)> notices;
            if(inDungeon)
                notices=DungeonNotices(request,special);
            else if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&(move.SourceList==3&&move.SourceSlot is 26 or 33
                ||move.DestinationList==3&&move.DestinationSlot is 26 or 33))
                notices=NativePetNotices(context,LocalEntryModule.View(c),special);
            else
            {
                var view=LocalEntryModule.View(c);
                notices=[(13,LocalAssetsModule.BagPacket(assets)),(2,LocalActorProjection.Mode1(context,view,true))];
                if(move.SourceList==7 || move.DestinationList==7 || move.SourceList==3 && move.SourceSlot is 26 or 33)
                {notices.Add(special[1]);notices.Add(special[3]);notices.Add(special[4]);notices.Add(special[2]);notices.Add((2,LocalActorProjection.Mode0(context,view)));}
                // 光环与幻化栏直接互换时，两端都在穿戴栏，仍须同步时装和角色外观。
                if(move.SourceList==1 || move.DestinationList==1 || move.SourceList is 3 or 17 && move.SourceSlot<=11)
                {notices.Add(special[0]);notices.Add(special[5]);notices.Add((2,LocalActorProjection.Mode0(context,view)));}
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,19,packet.Sequence,LocalAssetsPackets.MoveAccepted(move.SourceList,move.SourceSlot,move.Count,move.DestinationList,move.DestinationSlot)),token);
            foreach(var body in notices)await Notice(context,packet.Sequence,body.Opcode,body.Body,token);return new("LocalSpecialAssets"+result.Result);
        }
        // ACK19 moves the instance on the active actor. Only replace its affected
        // bag and worn rows here, including pet serials before the pet slots.
        private static List<(ushort Opcode,byte[] Body)> DungeonNotices(LocalAssetMove request,(ushort Opcode,byte[] Body)[] projection)
        {
            ushort slot=request.SourceList is 3 or 17?request.SourceSlot:request.DestinationSlot;
            return slot switch
            {
                9 or 10 or 11 when Serve100.Protocol.Native.NativeGameCodec.Enabled=>[],
                <=11=>[projection[0],projection[5]],
                26 or 33=>[projection[1],projection[2],projection[4]],
                >=27 and <=29=>[projection[1],projection[3]],
                _=>throw new ProtocolException("Missing special worn endpoint in dungeon")
            };
        }
    }
    private static ValueTask Notice(RouteContext context,ushort sequence,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
}
