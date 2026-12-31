using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Extends existing entry routes; lifecycle and the account owner remain LocalEntryModule's.</summary>
public static class LocalAssetsModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> entryRoutes,Action<IEnumerable<LocalInventorySortSource>>? prepareSort=null,LocalPartyWorld? world=null)
    {
        foreach(var route in entryRoutes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:143 or 120}
                ? new(route.Key,new ProjectionHandler(route.Value)) : route;
        BodyProbes.Register(20,new ParseBodyProbe(body=>LocalInventorySortPackets.Read(body)));
        BodyProbes.Register(LocalItemProtectionPackets.EquipmentLockOpcode,new ParseBodyProbe(body=>LocalItemProtectionPackets.Read(body)));
        BodyProbes.Register(LocalItemProtectionPackets.EquipmentUnlockedOpcode,new ParseBodyProbe(body=>LocalItemProtectionPackets.ReadUnlock(body)));
        BodyProbes.Register(LocalItemProtectionPackets.PositionLockOpcode,new ParseBodyProbe(body=>LocalItemProtectionPackets.Read(body)));
        BodyProbes.Register(LocalItemProtectionPackets.PositionUnlockOpcode,new ParseBodyProbe(body=>LocalItemProtectionPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,862),new SpaceSyncHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,19),new MoveHandler(world));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,20),new SortHandler(prepareSort));
        foreach(var route in LocalItemProtectionModule.RouteHandlers())yield return route;
    }
    private sealed class SortHandler(Action<IEnumerable<LocalInventorySortSource>>? prepareSort) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalInventorySortPackets.Read(packet.Body);
            var request=new LocalInventorySortCommand(dto.Category,dto.Order){List=dto.List};
            if((dto.Order is 1 or 5 or 6 or 9 or 10 || dto.Order==3&&dto.List==0&&dto.Category==2)
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {} account
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} current)
                prepareSort?.Invoke(LocalInventorySortRules.MetadataSources(account,current,request));
            var result=await context.Session.SubmitAsync(request,token);
            var outcome=result.Outcome as LocalAssetsOutcome??throw new ProtocolException("Inventory sort omitted its result");
            await context.RecordResultAsync("LocalInventorySort"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {dto.List,dto.Category,dto.Order,outcome.Reason,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalAssetsStatus.LeaseLost)throw new ProtocolException("Inventory sort owner is retired");
            if(outcome.Result==LocalAssetsStatus.Sorted&&outcome.Assets is {} assets)
            {
                var character=outcome.Account.Selected!;
                var bag=dto.List switch
                {
                    1=>LocalSpecialAssetsPackets.AvatarBag(character.Gameplay.SpecialAssets.Items.Where(r=>r.Location==1)
                        .Select(LocalSpecialAssetsModule.ItemView).ToArray(),character.Gameplay.SpecialAssets.AvatarExpansion),
                    7=>LocalSpecialAssetsModule.PetBagPacket(character,assets),
                    2=>CargoPacket(assets,2),
                    12=>CargoPacket(assets,12),
                    _=>BagPacket(assets)
                };
                var ack=LocalInventorySortPackets.Accepted(dto.List);
                // Native ACK20 releases pending and refreshes the UI; make the committed bag visible first.
                await Notice(context,packet.Sequence,13,bag,token);
                if(dto.List==7)await Notice(context,packet.Sequence,105,LocalSpecialAssetsPackets.Creatures(
                    character.Gameplay.SpecialAssets.Items.Where(r=>r.Pet is not null)
                        .Select(r=>LocalSpecialAssetsModule.CreatureView(r,character.Gameplay.SpecialAssets.TownDisplay,context.PetNames)).ToArray()),token);
                await Reply(ack);
            }
            else if(outcome.Result is LocalAssetsStatus.Rejected or LocalAssetsStatus.PersistenceFailure)
            {
                await Reply(LocalInventorySortPackets.Rejected(dto.List));
                if(outcome.Reason?.StartsWith("Sort metadata is unavailable",StringComparison.Ordinal)==true)
                    await Notice(context,packet.Sequence,488,LocalServerNoticePackets.SystemLine("该栏位中有暂不支持排序的物品，位置未改变。"),token);
            }
            else throw new ProtocolException("Unexpected inventory sort outcome");
            return new("LocalInventorySort"+outcome.Result,outcome.Reason);
            ValueTask Reply(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,20,packet.Sequence,body),token);
        }
    }
    // Only send a replacement bag after the character's expiry transaction commits.
    internal static async ValueTask ExpireBagAsync(RouteContext context,LocalAssetsSnapshot bag,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {} account || !bag.Current(account)
            || !LocalDungeonCommerceRules.CanManageBag(account,snapshot.Get<LocalDungeonState>(),snapshot.Get<LocalTownRecovery>()))return;
        var effect=await context.Session.SubmitAsync(new LocalInventoryExpiryCommand(),token);
        if(effect.Outcome is not LocalAssetsOutcome {Result:LocalAssetsStatus.Projected,ApplyAccount:true,Assets:{} after})return;
        await Notice(context,0,13,BagPacket(after),token);
    }
    private sealed class ProjectionHandler(IFrameHandler entry) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var result=await entry.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            // Native duel binds gear only on DuelReady. C862 owns the explicit
            // bag refresh, including the worn list, in this channel.
            // Complete bag replacement belongs to this selection's first town
            // projection, whether the client begins with120 or143. Sync retries
            // keep the existing ACK/confirmation contract and never reset a bag.
            if(result.Outcome is not ("LocalEntryTownLoading" or "LocalEntryOculusLoading") || before is not {Phase:LocalEntryPhase.Selected,Selected:{} prior}
                || account is not {Phase:LocalEntryPhase.TownLoading,Selected:{} selected}
                || before.OwnerGuid!=account.OwnerGuid || before.Epoch!=account.Epoch || prior.Id!=selected.Id)return result;
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            // Current() also requires TownReady; here the proven transition is
            // TownLoading, so compare the run's owner identity explicitly.
            if(run is not null && run.Owner==account.OwnerGuid && run.Epoch==account.Epoch && run.CharacterId==selected.Id
                && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)return result;
            var projection=await context.Session.SubmitAsync(new LocalTownInventoryCommand(),token);
            // A committed import changes both the character revision and the shared inventory.
            if(projection.Outcome is LocalAssetsOutcome {Result:LocalAssetsStatus.SharedMaterialsImported})
                projection=await context.Session.SubmitAsync(new LocalInventoryExpiryCommand(),token);
            if(projection.Outcome is not LocalAssetsOutcome {Result:LocalAssetsStatus.Projected,Assets:{} assets} outcome)
                throw new ProtocolException("Asset projection could not prove the current character lease");
            await ProjectGameplayAsync(context,packet.Sequence,outcome.Account,assets,token);
            return result;
        }
    }
    private sealed class MoveHandler(LocalPartyWorld? world) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalAssetsPackets.ReadMove(packet.Body);
            var command=new LocalAssetMove(packet.Sequence,dto.SourceList,dto.SourceSlot,dto.SourceInstance,dto.Count,
                dto.DestinationList,dto.DestinationSlot,dto.DestinationInstance,dto.DestinationStack,dto.ActorIndex,dto.State0,dto.State1);
            var result=await context.Session.SubmitAsync(new LocalAssetsMoveCommand(command),token);
            var outcome=result.Outcome as LocalAssetsOutcome ?? throw new ProtocolException("Asset owner returned an unexpected result");
            await context.RecordResultAsync("LocalAssets"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {outcome.Reason,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,
                command.SourceList,command.SourceSlot,command.SourceTemplate,command.Count,command.DestinationList,command.DestinationSlot,
                command.DestinationTemplate,command.DestinationStack,command.ActorIndex,command.State0,command.State1,
                EntryPhase=outcome.Account.Phase.ToString(),DungeonPhase=context.Session.Snapshot.Get<LocalDungeonState>()?.Phase.ToString(),ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalAssetsStatus.LeaseLost)throw new ProtocolException("Asset account owner is retired");
            if(outcome.Result is LocalAssetsStatus.Rejected or LocalAssetsStatus.PersistenceFailure)
            {
                await Reply(LocalAssetsPackets.MoveRejected(dto.SourceList,dto.DestinationList));
                return new("LocalAssets"+outcome.Result,outcome.Reason);
            }
            if(outcome.Result is not (LocalAssetsStatus.Moved or LocalAssetsStatus.Replayed) || outcome.Assets is not {} assets || outcome.Move is not {} move)
                throw new ProtocolException("Asset result omitted its committed projection");
            await Reply(LocalAssetsPackets.MoveAccepted(move.SourceList,move.SourceSlot,move.Count,move.DestinationList,move.DestinationSlot));
            await Notice(context,packet.Sequence,13,BagPacket(assets),token);
            if(move.SourceList==7||move.DestinationList==7)
                await Notice(context,packet.Sequence,13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets),token);
            if(move.SourceList==LocalMedalInventory.Location||move.DestinationList==LocalMedalInventory.Location)
                await Notice(context,packet.Sequence,13,MedalPacket(assets),token);
            foreach(byte list in new[]{move.SourceList,move.DestinationList}.Distinct().Where(list=>list is 2 or 12))
                await Notice(context,packet.Sequence,13,CargoPacket(assets,list),token);
            await Notice(context,packet.Sequence,14,WornPacket(assets,move.SourceList==LocalMedalInventory.Location||move.DestinationList==LocalMedalInventory.Location),token);
            // ACK19 and N14 update the existing dungeon equipment. Full N2
            // creates another actor; Mode0 belongs to the town appearance path.
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            if(run is not null && run.Current(outcome.Account)
                && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                return new("LocalAssets"+outcome.Result);
            if(move.SourceList==3&&move.SourceSlot==13||move.DestinationList==3&&move.DestinationSlot==13)
            {
                await LocalActorProjection.TitleAsync(context,outcome.Account.Selected!,packet.Sequence,
                    outcome.Result==LocalAssetsStatus.Moved?world:null,true,token);
                return new("LocalAssets"+outcome.Result);
            }
            var view=LocalEntryModule.View(outcome.Account.Selected!);
            await Notice(context,packet.Sequence,2,LocalActorProjection.Mode1(context,view,true),token);
            // Full equipment updates do not refresh the town actor's appearance.
            // Use the same appearance projection as avatar moves, including the
            // empty weapon sentinel on unequip and the committed view on replay.
            if(move.SourceList==3 && move.SourceSlot==12 || move.DestinationList==3 && move.DestinationSlot==12)
                await Notice(context,packet.Sequence,2,LocalActorProjection.Mode0(context,view),token);
            return new("LocalAssets"+outcome.Result);
            ValueTask Reply(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,19,packet.Sequence,body),token);
        }
    }
    public static LocalBagItemView ItemView(LocalItemAsset row)=>new(row.Slot,row.Template.TemplateId,
        row.Template.Kind==LocalItemKind.Stackable?row.Count:row.Attributes.QualitySeed,row.Attributes.Durability,ProjectedCore(row),
        row.Template.Kind!=LocalItemKind.Stackable,row.Attributes.Reinforcement,row.Attributes.Forge,row.Attributes.VisibleAmplificationType,
        row.Attributes.VisibleAmplificationValue,row.Attributes.Binding)
        {Emblem=LocalEmblemRules.IsEmblem(row.Template),Amalgamation=row.Attributes.Amalgamation,
            ChangeAbility=row.Attributes.ChangeAbility,AccountBoundByTrade=row.Attributes.AccountBoundByTrade};
    // 033CF4B7、033D01D0、03F481BE 都以 FF 请求重新同步。客户端 033AAB30
    // 成功分支不再读字段，失败分支在错误码之后还取一个标志字节。
    private sealed class SpaceSyncHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body.Length is <1 or >16||packet.Body[0]!=0xFF||packet.Body.AsSpan(1).IndexOfAnyExcept((byte)0)>=0)
                return await Reject();
            var read=await context.Session.SubmitAsync(new LocalAssetsReadCommand {SpaceSync=true},token);
            if(read.Outcome is not LocalAssetsOutcome {Result:LocalAssetsStatus.Projected,Assets:{} assets,Account.Selected:{} actor})
                return await Reject();
            var special=actor.Gameplay.SpecialAssets;
            LocalSpecialAssetsRules.Validate(special);
            var bags=new List<byte[]>
            {
                BagPacket(assets),
                LocalSpecialAssetsPackets.AvatarBag(special.Items.Where(r=>r.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),special.AvatarExpansion),
                LocalSpecialAssetsModule.PetBagPacket(actor,assets)
            };
            if(assets.PersonalCargoCapacity>0)bags.Add(CargoPacket(assets,2));
            if(assets.AccountCargoCapacity>0)bags.Add(CargoPacket(assets,12));
            if(assets.Items.Any(x=>x.Location==LocalItemRules.CommonInventoryLocation))bags.Add(CommonInventoryPacket(assets));
            if(assets.Items.Any(x=>x.Location==LocalMedalInventory.Location))bags.Add(MedalPacket(assets));
            var worn=WornPacket(assets);
            foreach(var bag in bags)await Notice(context,packet.Sequence,13,bag,token);
            await Notice(context,packet.Sequence,14,worn,token);
            await Reply([1]);
            return new("LocalItemSpaceSynchronized",$"lists={bags.Count}");

            async ValueTask<RouteResult> Reject()
            {
                await Reply([0,1,0,0]);
                return new("LocalItemSpaceRejected");
            }
            ValueTask Reply(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,862,packet.Sequence,body),token);
        }
    }

    public static byte[] BagPacket(LocalAssetsSnapshot assets)=>LocalAssetsPackets.OrdinaryBag(checked((uint)assets.Gold),checked((uint)assets.Coin),
        LocalItemRules.All(assets).Where(row=>row.Location==0).Select(ItemView).ToArray(),assets.BagExpansion);
    public static byte[] CargoPacket(LocalAssetsSnapshot assets,byte list)=>LocalAssetsPackets.Cargo(list,
        list==2?assets.PersonalCargoCapacity:assets.AccountCargoCapacity,LocalItemRules.All(assets).Where(row=>row.Location==list).Select(ItemView).ToArray(),list==12?checked((uint)assets.AccountCargoGold):0);
    public static byte[] WornPacket(LocalAssetsSnapshot assets,bool compactMedal=false)=>LocalAssetsPackets.OrdinaryWornSet(assets.Worn.Select(ItemView).ToArray(),compactMedal);
    public static byte[] MedalPacket(LocalAssetsSnapshot assets)=>LocalMedalPackets.Inventory(
        assets.Items.Where(row=>row.Location==LocalMedalInventory.Location).Select(ItemView).ToArray());
    public static byte[] CommonInventoryPacket(LocalAssetsSnapshot assets)=>LocalCommonInventoryPackets.Full45(
        LocalItemRules.All(assets).Where(row=>row.Location==LocalItemRules.CommonInventoryLocation
            &&row.Template.TemplateId!=LocalNormalFiend.Song).Select(ItemView).ToArray());
    public static LocalEquipmentView EquipmentView(LocalItemAsset row)=>new(checked((byte)row.Slot),row.Template.TemplateId,
        row.Attributes.QualitySeed,row.Attributes.Durability,ProjectedCore(row))
    {Reinforcement=row.Attributes.Reinforcement,Forge=row.Attributes.Forge,AmplificationType=row.Attributes.VisibleAmplificationType,
        AmplificationValue=row.Attributes.VisibleAmplificationValue,Amalgamation=row.Attributes.Amalgamation,
        ChangeAbility=row.Attributes.ChangeAbility};
    private static byte[] ProjectedCore(LocalItemAsset row)
    {
        var raw=row.Attributes.MagicSeal is {} state
            ?LocalMagicSealPackets.UnsealedCore(row.Raw119.AsSpan(),state.Options.Select(o=>new LocalMagicSealOptionView(o.Id,o.FirstRatio,o.SecondRatio)).ToArray(),state.Seed,
                state.Modification is {} change?new LocalMagicSealModificationView(change.Index,change.Seed,
                    new(change.Option.Id,change.Option.FirstRatio,change.Option.SecondRatio)):null)
            :row.Raw119.ToArray();
        if(row.Attributes.Amalgamation!=0)
            for(int i=0;i<5;i++)raw[114+i]=(byte)(row.Attributes.FusionGrades>>(8*i));
        // 旧存档可能只恢复了 typed 期限。仅补齐未写入的装备核心，不改存档和已有字段。
        if(row.Template.Kind is LocalItemKind.Equipment or LocalItemKind.Weapon
            &&row.Attributes.ExpiresAt is >0 and <=int.MaxValue
            &&System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(56))==0)
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)row.Attributes.ExpiresAt.Value));
        if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&LocalFateStageBoxes.ProjectDeadline(row))
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),int.MaxValue);
        return raw;
    }
    // Construct every body before the first send; recovery callers may encode these into one prepared batch.
    public static (ushort Opcode,byte[] Body)[] GameplayPackets(LocalAssetsSnapshot assets,IReadOnlyDictionary<uint,uint>? cashLimits=null,
        LocalCharacter? character=null,IReadOnlyDictionary<uint,uint>? characterLimits=null,IReadOnlyDictionary<uint,LocalCashPurchasePolicy>? cashPolicies=null,
        IReadOnlyDictionary<uint,LocalCashPurchasePolicy>? characterPolicies=null)
    {
        var packets=new List<(ushort,byte[])>{(13,BagPacket(assets)),(14,WornPacket(assets)),(53,LocalEntryPackets.AccountWallet(assets.Cera,assets.EventCera))};
        if(character is not null&&assets.Items.Any(row=>row.Location==7))
            packets.Add((13,LocalSpecialAssetsModule.PetBagPacket(character,assets)));
        if(assets.CashPurchases.Keys.Any(id=>!LocalNpcPurchaseRules.IsCounter(id)) || characterLimits?.Count>0 || cashPolicies?.Count>0)
            packets.Add((851,LocalCommerceModule.CashLimitsPacket(assets,cashLimits,character:character,characterLimits:characterLimits,policies:cashPolicies,characterPolicies:characterPolicies)));
        if(assets.PersonalCargoCapacity>0)packets.Add((13,CargoPacket(assets,2)));
        if(assets.AccountCargoCapacity>0)packets.Add((13,CargoPacket(assets,12)));
        // Ordinary modules do not acquire an empty event container projection.
        // Fate bootstrap explicitly clears45 even when empty; actual shared
        // rows remain part of every complete gameplay asset synchronization.
        if(assets.Items.Any(row=>row.Location==LocalItemRules.CommonInventoryLocation))packets.Add((13,CommonInventoryPacket(assets)));
        // Preserve the native asset-sync order for ordinary characters. An
        // empty medal container is not a required projection and changes the
        // confirmation barrier seen by clients; medal changes are projected
        // explicitly by move, reward, and commerce handlers below.
        if(assets.Items.Any(row=>row.Location==LocalMedalInventory.Location))
            packets.Add((13,MedalPacket(assets)));
        return packets.ToArray();
    }
    public static async ValueTask ProjectGameplayAsync(RouteContext context,ushort sequence,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,CancellationToken token)
    {
        LocalAssetsRules.Validate(assets,account);
        var packets=GameplayPackets(assets,context.CashPurchaseLimits,account.Selected,context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies);
        foreach(var packet in packets)await Notice(context,sequence,packet.Opcode,packet.Body,token);
    }
    private static ValueTask Notice(RouteContext context,ushort sequence,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
}
