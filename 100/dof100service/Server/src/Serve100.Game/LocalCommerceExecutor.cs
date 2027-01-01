using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public abstract record LocalCommerceCommand(ushort Sequence) : SessionCommand
{
    // 内辅直接出售、分解时由服务端设置，不经过 NPC；网络包里没有这个字段，客户端无法指定。
    // 每次操作用新的编号，避免和上一批相同格子的请求被当成重放。
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public Guid Shortcut {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public long? ExpectedRevision {get;init;}
}
public sealed record LocalCashPackageOpenCommand(ushort Seq,ushort Slot) : LocalCommerceCommand(Seq)
{
    public ImmutableArray<LocalGiftBoxSelection> Selections { get; init; }=[];
    public ushort RequestOpcode { get; init; }=510;
    public uint OpenCount { get; init; }=1;
    public byte Category { get; init; }
    public byte Subcategory { get; init; }
    public bool RandomRequest { get; init; }
    public ImmutableArray<LocalGiftBoxRequestChoices> Candidates { get; init; }=[];
}
public sealed record LocalNpcBuyCommand(ushort Seq,uint Template,uint Count,uint Npc,uint Shop) : LocalCommerceCommand(Seq)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte Kind {get;init;}
}
public sealed record LocalCashBuyCommand(ushort Seq,ImmutableArray<uint> Commodities) : LocalCommerceCommand(Seq)
{
    public LocalCashBuyCommand(ushort seq,uint commodity) : this(seq,[commodity]) { }
    public uint Commodity=>Commodities.IsDefaultOrEmpty?0:Commodities[0];
    public ImmutableArray<LocalCashBuySelection> Selections {get;init;}=[];
    public ImmutableArray<LocalCashBuySelection> Lines=>Selections.IsDefaultOrEmpty
        ?Commodities.Select(id=>new LocalCashBuySelection(id,0,255,0)).ToImmutableArray():Selections;
}
public sealed record LocalCashBuySelection(uint Commodity,byte AvatarFlag,byte AbilityId,byte PurchaseModel)
{
    public uint CouponTemplate { get; init; }
    public ushort CouponSlot { get; init; }
    public bool Ordinary=>AvatarFlag==0 && AbilityId==255 && PurchaseModel is 0 or 255;
}
public sealed record LocalSaleInput(byte List,ushort Slot,uint Count);
public sealed record LocalSellCommand(ushort Seq,uint Npc,uint Shop,ImmutableArray<LocalSaleInput> Rows) : LocalCommerceCommand(Seq);
public sealed record LocalDisassembleCommand(ushort Seq,byte List,ushort Tool,uint Npc,ImmutableArray<ushort> Slots) : LocalCommerceCommand(Seq);
public sealed record LocalMailReadCommand() : LocalCommerceCommand(0);
public sealed record LocalMailClaimCommand(ushort Seq,ImmutableArray<long> Ids) : LocalCommerceCommand(Seq);
public sealed record LocalMailChangeCommand(ushort Seq,ImmutableArray<long> Ids,ushort State) : LocalCommerceCommand(Seq);
public sealed record LocalSystemMailCommand(string DeliveryKey,LocalSystemMailDraft Draft,uint Created) : LocalCommerceCommand(0);
public enum LocalCommerceStatus { Bought,CashBought,PackageOpened,Sold,Disassembled,MailRead,MailClaimed,MailChanged,MailDelivered,Replayed,Rejected,LeaseLost,PersistenceFailure,MagicSealRemoved,AvatarBoxOpened,GoldExpanded,EquipmentRepaired,InventoryDiscarded,SkillMaterialConsumed,AccountCargoUpgraded,AccountCargoGoldTransferred,MagicSealModified }
public sealed record LocalCommerceReplay(string Request,long Revision,long AccountRevision,LocalCommerceOutcome Result) : IModuleState
{
    public string Scene { get; init; }="";
}
public sealed record LocalCommerceOutcome(LocalCommerceStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    ImmutableArray<LocalAssetGrantResult> Grants=default,ImmutableArray<(long Mail,long Claim)> Claims=default,long MailId=0,
    bool Apply=false,string? Reason=null,ushort Error=4,LocalCommerceReplay? Replay=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public bool RefreshSkillStyles {get;init;}
    public bool RefreshCharacterSlots {get;init;}
    public bool RefreshPets { get; init; }
    public bool RefreshCommonInventory {get;init;}
    public bool RefreshPersonalCargo { get; init; }
    public bool CargoStageGiftApplied { get; init; }
    public bool RefreshAccountCargo { get; init; }
    public bool RefreshAvatarCapacity { get; init; }
    public bool RefreshNameTag { get; init; }
    public bool PremiumChanged { get; init; }
    public uint OpenedBoxTemplate { get; init; }
    public bool BroadcastBoxUse { get; init; }
    public LocalInventoryDiscardLine? FailedDiscard { get; init; }
    // Retain the committed debit shape on replay. Additional material costs require full projection.
    public ushort? SingleGiftSourceSlot { get; init; }
    public ImmutableDictionary<uint,byte> GiftRewardAttachTypes { get; init; }=ImmutableDictionary<uint,byte>.Empty;
    public ImmutableArray<LocalFateExchangeCount> ExchangeCounts { get; init; }=[];
    public ImmutableArray<LocalSpecialAsset> GiftSpecialGrants { get; init; }=[];
    // 开包实际抽到的完整奖励列表。回包必须用它，不能从背包差异反推：
    // 帐号共同库存/共享材料的合并行不在 Location==0，反推会漏项，导致回包空或数量不符。
    public ImmutableArray<LocalGiftBoxReward> GiftRewards { get; init; }=[];
    // Keep the exact committed rows for the list-48 delta, including command replay.
    public ImmutableArray<LocalWeiyangCompass> CompassGrants { get; init; }=[];
    /// <summary>礼盒发放护石、符文后的完整列表 46。</summary>
    public LocalTalismanState? Talismans { get; init; }
    /// <summary>失败时直接发给玩家的中文原因。</summary>
    public string? PlayerMessage { get; init; }
    public uint GiftCoins { get; init; }
    public uint GiftGold { get; init; }
    public ImmutableArray<IModuleState> StateChanges=>!Apply || Assets is null?[]:
        [Account,Assets,..Replay is null?[]:new IModuleState[]{Replay},..Talismans is null?[]:new IModuleState[]{Talismans}];
}

/// <summary>All commerce goes through the existing session and the shared actual asset prepared transaction.</summary>
public sealed class LocalCommerceExecutor(ILocalAssetsStore store,ILocalCommerceCatalog catalog,ILocalItemTemplates templates,ICommandExecutor inner,
    ILocalCashAvatarCatalog? avatars=null,Func<DateTimeOffset>? clock=null,
    ILocalOculusCatalog? oculus=null,TimeProvider? timeProvider=null,ILocalSkillCatalog? skills=null) : ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    /// <summary>司南词条表，开高阶司南礼盒时用来生成词条。</summary>
    public Func<LocalWeiyangData?>? WeiyangData {get;init;}
    public ILocalTalismanCatalog? TalismanCatalog {get;init;}
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalFateExchangeQueryCommand query)
        {
            var current=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
            if(!LocalEntryRules.Owns(current,context.SessionId))return new("LocalCommerce",new LocalFateExchangeQueryOutcome(LocalFateExchangeQueryStatus.LeaseLost,current,[]));
            try
            {
                var queryRun=context.Snapshot.Get<LocalDungeonState>();
                bool queryTown=LocalAssetsRules.CanMove(current,queryRun,context.Snapshot.Get<LocalTownRecovery>());
                if(query.Trading)
                {
                    bool visible=queryTown && current.Selected is {} buyer
                        && catalog.TradingAvailable(buyer,query.Npc);
                    return new("LocalCommerce",new LocalFateExchangeQueryOutcome(visible?LocalFateExchangeQueryStatus.Projected:
                        LocalFateExchangeQueryStatus.Rejected,current,[]));
                }
                if(!queryTown&&LocalDungeonCommerceRules.CurrentRoom(current,queryRun,context.Snapshot.Get<LocalTownRecovery>()) is null)
                    throw new InvalidDataException("NPC count query requires a qualified merchant scene");
                // 希洛克（20261221-222433 #7058）和魔界大战（20261222-002751 #2470）的指挥官没有兑换店，成品服回空列表。
                if(queryTown&&query.Npc is (100000557 or 100000610))
                    return new("LocalCommerce",new LocalFateExchangeQueryOutcome(LocalFateExchangeQueryStatus.Projected,current,[]));
                var assets=await store.ReadAssetsAsync(current,token);LocalAssetsRules.Validate(assets,current);
                if(context.Snapshot.Get<LocalChannelState>() is {} lobby&&LocalRaid.IsLobby(lobby.Kind))
                {
                    // 攻坚频道只投影已确认的商店查询。角色存档保留的是离开普通城镇时的位置。
                    if(queryTown&&lobby.Ready&&queryRun is null or {Phase:LocalDungeonPhase.Idle})
                    {
                        if(lobby is {Kind:LocalChannelKind.Siroco,Position:{Town:83,Area:1 or 2}}&&query.Npc==uint.MaxValue)
                            return new("LocalCommerce",new LocalFateExchangeQueryOutcome(LocalFateExchangeQueryStatus.Rejected,current,[]){Error=7});
                        if(lobby is {Kind:LocalChannelKind.Ozma,Position:{Town:98,Area:2}}&&query.Npc==0x05F5E400
                            &&context.Snapshot.Get<LocalRaidState>() is {Key:>0,Options:{Raid:7}})
                            return new("LocalCommerce",new LocalFateExchangeQueryOutcome(LocalFateExchangeQueryStatus.Projected,current,[]));
                    }
                }
                var counts=LocalNpcPurchaseExecutor.Counts(catalog,current.Selected!,assets,query.Npc,clock?.Invoke()??DateTimeOffset.UtcNow,queryTown?null:queryRun);
                return new("LocalCommerce",new LocalFateExchangeQueryOutcome(LocalFateExchangeQueryStatus.Projected,current,counts){Assets=assets});
            }
            catch(LocalEntryLeaseException){return new("LocalCommerce",new LocalFateExchangeQueryOutcome(LocalFateExchangeQueryStatus.LeaseLost,current,[]));}
            catch(Exception error) when(error is InvalidDataException or LocalEntryPersistenceException)
            {return new("LocalCommerce",new LocalFateExchangeQueryOutcome(LocalFateExchangeQueryStatus.Rejected,current,[],error.Message));}
        }
        if(command is not LocalCommerceCommand commerce)return await inner.ExecuteAsync(command,context,token);
        if(commerce is LocalSkillMaterialConsumeCommand)return await new LocalSkillMaterialConsumeExecutor(store,templates).ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Failure(LocalCommerceStatus result,string? reason=null,ushort error=4)=>new("LocalCommerce",new LocalCommerceOutcome(result,account,published,Reason:reason,Error:error));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalCommerceStatus.LeaseLost);
        var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
        bool oculusScene=LocalOculusCommerceRules.IsDungeon(run)||context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus;
        bool town=!oculusScene&&LocalAssetsRules.CanMove(account,run,recovery);
        bool deathCoin=commerce is LocalCashBuyCommand && run is not null && LocalRevivalRules.Active(account,run)
            && run.Death is not null && !LocalRevivalRules.Due(run,_time.GetTimestamp(),_time.TimestampFrequency)
            && recovery?.Current(account)!=true && account.Selected!.Gameplay.Initialized && account.Selected.Gameplay.Progression.Hp==0
            && context.Snapshot.Get<LocalDungeonSettlementState>()?.Current(account,run)!=true
            && run.Room is {} deathRoom && run.InitializedRooms.Contains((deathRoom.X,deathRoom.Y))
            && LocalDungeonNavigation.OrderedRooms(run.Definition!).Contains(deathRoom);
        try
        {
            ILocalCommerceCatalog repairCatalog=catalog;
            bool tool=commerce is LocalEquipmentRepairCommand {Npc:not ushort.MaxValue};
            // 应急晶块战斗中即可购买，只要求角色存活且房间已就绪，不要求通关或商人。
            bool emergencyCube=LocalEmergencyCubeRules.IsRequest(commerce);
            if(emergencyCube)_=LocalSkillMaterialConsumeRules.RequireRun(account,run);
            bool emergencyRepair=LocalEquipmentRepairRules.IsEmergency(commerce);
            if(emergencyRepair&&!LocalDungeonCommerceRules.CanManageBag(account,run,recovery))
                return Failure(LocalCommerceStatus.Rejected,"Emergency repair requires a ready town or a living character in a loaded dungeon room",0);
            // 普通出售只结算角色实际持有的物品。洞察商人另核对本局救援状态。
            bool inventoryAction=tool||emergencyCube||emergencyRepair||LocalMagicSealRules.CanUnsealInDungeon(commerce,account,run,recovery)
                ||(commerce is LocalInventoryDiscardCommand or LocalDisassembleCommand
                    ||commerce is LocalSellCommand&&!oculusScene)&&LocalAssetsRules.CanExchangeInDungeon(account,run,recovery);
            // 副本内商城：角色存活、房间已加载时允许点券商城购买（与背包操作同一门禁）。
            bool cashInDungeon=commerce is LocalCashBuyCommand&&LocalDungeonCommerceRules.CanManageBag(account,run,recovery);
            var dungeonRoom=town||oculusScene||deathCoin||inventoryAction?null:LocalDungeonCommerceRules.CurrentRoom(account,run,recovery);
            if(!town && !deathCoin && !inventoryAction && !cashInDungeon && ((!oculusScene&&dungeonRoom is null)
                ||commerce is not (LocalNpcBuyCommand or LocalSellCommand or LocalEquipmentRepairCommand)))
                return Failure(LocalCommerceStatus.Rejected,"Commerce requires a ready town or qualified dungeon merchant",
                    commerce switch {LocalCashBuyCommand=>20,LocalNpcBuyCommand=>0,_=>4});
            if(!tool&&!emergencyRepair&&town&&commerce is LocalEquipmentRepairCommand && (run is not null && run.Current(account) && run.Phase!=LocalDungeonPhase.Idle
                || recovery is not null && recovery.Current(account)))
                return Failure(LocalCommerceStatus.Rejected,"Equipment repair is unavailable during dungeon selection or town recovery",0);
            if(commerce is LocalEquipmentRepairCommand repairInput)
            {
                LocalEquipmentRepairRules.RequireRequest(repairInput);
                if(tool)repairCatalog=new LocalRepairToolCatalog(catalog,repairInput,account,run,recovery,
                    context.Snapshot.Get<LocalDungeonSettlementState>());
                else if(!oculusScene&&!emergencyRepair)catalog.RequireRepair(account.Selected!,repairInput.Npc);
            }
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            if(commerce.ExpectedRevision is {} revision&&before.Revision!=revision)throw new InvalidDataException("Inventory changed before the shortcut");
            if(oculusScene&&!deathCoin&&!inventoryAction)
            {
                dungeonRoom=LocalOculusCommerceRules.RequireRoom(account,before,context.Snapshot.Get<LocalChannelState>(),
                    context.Snapshot.Get<LocalOculusState>(),run,recovery,
                    oculus??throw new InvalidDataException("Oculus merchant scene rules are unavailable"),_time.GetTimestamp(),_time.TimestampFrequency);
                if(commerce is LocalEquipmentRepairCommand)
                    repairCatalog=new LocalOculusRepairCatalog(catalog,account,before,context.Snapshot.Get<LocalChannelState>(),
                        context.Snapshot.Get<LocalOculusState>(),run,recovery,oculus,_time);
            }
            // Validate the current merchant before replay too: a cached transaction
            // cannot authorize another room, run or NPC with the same frame sequence.
            if(dungeonRoom is not null&&(commerce is LocalNpcBuyCommand||oculusScene&&commerce is LocalSellCommand))
            {
                var (npc,shop)=commerce switch
                {LocalNpcBuyCommand buy=>(buy.Npc,buy.Shop),LocalSellCommand sale=>(sale.Npc,sale.Shop),_=>throw new InvalidDataException("Dungeon commerce command is unsupported")};
                catalog.RequireDungeonShop(account.Selected!,run!.Definition!,dungeonRoom,npc,shop);
            }
            string scene=tool?"repair-tool:"+LocalPotionRules.Scene(account,run)
                :emergencyCube?"emergency-cube:"+LocalPotionRules.Scene(account,run)
                :emergencyRepair?"emergency-repair:"+LocalPotionRules.Scene(account,run)
                :inventoryAction?"inventory:"+LocalPotionRules.Scene(account,run)
                :deathCoin?$"death-coin:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{run!.RunId:N}:{run.DeathCycle}"
                :dungeonRoom is null?$"town:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}"
                :$"dungeon:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{run!.RunId:N}:{run.Definition!.Id}:{run.Definition.MazeIndex}:{dungeonRoom.X}:{dungeonRoom.Y}:{dungeonRoom.MapId}:{run.Definition.ResourceHash}";
            // Default ImmutableArray cannot be serialized. Reject malformed public commands before freezing their request.
            if(commerce is LocalCashPackageOpenCommand boxInput && (boxInput.Selections.IsDefault || boxInput.Selections.Length>255 || boxInput.Selections.Any(s=>s is null)
                    || boxInput.Candidates.IsDefault || boxInput.Candidates.Length>255 || boxInput.OpenCount is 0 or >4096
                    || boxInput.OpenCount!=1&&(boxInput.RequestOpcode!=160||!boxInput.RandomRequest||boxInput.Category!=0||boxInput.Subcategory!=0)
                    || boxInput.Candidates.Any(c=>c is null || c.Items.IsDefault || c.Attributes.IsDefault || c.Items.Any(i=>i is null) || c.Attributes.Any(a=>a is null)))
                || commerce is LocalAvatarBoxCommand avatarInput && (avatarInput.Choices.IsDefaultOrEmpty || avatarInput.Choices.Length>255 || avatarInput.Choices.Any(c=>c is null))
                || commerce is LocalSellCommand saleInput && (saleInput.Rows.IsDefault || saleInput.Rows.Any(r=>r is null))
                || commerce is LocalDisassembleCommand disInput && disInput.Slots.IsDefault
                || commerce is LocalInventoryDiscardCommand discardInput && (discardInput.Rows.IsDefault || discardInput.Rows.Length>64 || discardInput.Rows.Any(r=>r is null))
                || commerce is LocalMailClaimCommand claimInput && claimInput.Ids.IsDefault
                || commerce is LocalMailChangeCommand changeInput && changeInput.Ids.IsDefault
                || commerce is LocalCashBuyCommand cashInput && (cashInput.Commodities.IsDefaultOrEmpty || cashInput.Commodities.Length>255
                    || cashInput.Commodities.Any(id=>id is 0 or uint.MaxValue) || cashInput.Selections.IsDefault
                    || !cashInput.Selections.IsEmpty && (cashInput.Selections.Length!=cashInput.Commodities.Length
                        || cashInput.Selections.Where((row,i)=>row is null || row.Commodity!=cashInput.Commodities[i] || row.AvatarFlag>1).Any())))
                throw new InvalidDataException("Commerce batch is unavailable");
            // Native death-dialog C64 buys the single countdown coin, not a general dungeon shopping cart.
            if(deathCoin && commerce is LocalCashBuyCommand deathCash && (deathCash.Lines.Length!=1
                || deathCash.Lines[0] is not {Commodity:100004,Ordinary:true,CouponTemplate:0,CouponSlot:0}))
                throw new InvalidDataException("Death purchase requires the single countdown revival coin");
            DateTimeOffset? seriaPurchaseTime=null;
            if(commerce is LocalNpcBuyCommand {Npc:2,Shop:15,Template:LocalSeriaExchangeRules.Product})
            {
                seriaPurchaseTime=clock?.Invoke()??DateTimeOffset.UtcNow;
                scene+=$":seria:{LocalCashPurchaseLimits.DayStart(seriaPurchaseTime.Value)}";
            }
            string request=commerce is LocalSystemMailCommand or LocalMailReadCommand?string.Empty:JsonSerializer.Serialize(commerce,commerce.GetType());
            if(commerce is not (LocalSystemMailCommand or LocalMailReadCommand) && context.Snapshot.Get<LocalCommerceReplay>() is {} replay
                && replay.Scene==scene && replay.Request==request && replay.Revision==before.Revision && replay.AccountRevision==before.AccountRevision)
                return new("LocalCommerce",replay.Result with {Result=LocalCommerceStatus.Replayed,Account=account,Assets=before,Apply=true,Replay=replay,Talismans=null});
            var character=account.Selected!;var nextCharacter=character;LocalAssetsSnapshot next=before;
            LocalSeriaExchangeProof? seriaPurchase=null;
            LocalCashFreePurchaseProof? freePurchase=null;
            LocalPremiumPurchase? premiumPurchase=null;
            LocalSkillStylePurchase? skillStylePurchase=null;
            LocalCommerceStatus status;ImmutableArray<(long Mail,long Claim)> claims=[];long mailId=0;bool refreshPets=false;
            uint openedBoxTemplate=0;bool broadcastBoxUse=false;var giftAttachments=ImmutableDictionary<uint,byte>.Empty;
            ImmutableArray<LocalGiftBoxReward> giftRewards=[];
            ImmutableArray<LocalWeiyangCompass> compasses=[];LocalTalismanState? talismans=null;LocalTalismanChange? talismanChange=null;bool compassGift=false;
            ImmutableArray<LocalAssetDebit> giftDebits=[];
            LocalContractGrantProof? contractGrant=null;
            LocalEquipmentDisassemblyPlan? disassembly=null;ImmutableArray<Guid> artifactSale=default;
            LocalItemTemplate Template(uint id)=>templates.Get(id)??throw new InvalidDataException("Ordinary item template is unavailable or needs a special detail owner");
            LocalAssetGrant Grant(uint id,uint count)
            {
                var t=Template(id);uint quality=t.Kind==LocalItemKind.Stackable?0u:(uint)RandomNumberGenerator.GetInt32(1,999999999);
                return new(t,count,new(quality,t.MaximumDurability));
            }
            switch(commerce)
            {
                case LocalAccountCargoGoldCommand goldTransfer:
                    next=LocalAccountCargoGoldRules.Plan(account,before,goldTransfer,catalog.AccountCargo??throw new InvalidDataException("Account cargo resource is unavailable"));
                    status=LocalCommerceStatus.AccountCargoGoldTransferred;break;
                case LocalAccountCargoUpgradeCommand cargo:
                    next=LocalAccountCargoUpgradeRules.Plan(account,before,cargo.Open,catalog.AccountCargo??throw new InvalidDataException("Account cargo resource is unavailable"));
                    status=LocalCommerceStatus.AccountCargoUpgraded;break;
                case LocalInventoryDiscardCommand discard:
                    next=LocalInventoryDiscardRules.Plan(account,before,discard,templates);status=LocalCommerceStatus.InventoryDiscarded;break;
                case LocalEquipmentRepairCommand repair:
                    next=LocalEquipmentRepairRules.Plan(account,before,repair,repairCatalog);status=LocalCommerceStatus.EquipmentRepaired;break;
                case LocalGoldExpansionCommand expansion:
                    if(before.Gold<LocalGoldExpansionRules.Cost)
                        return Failure(LocalCommerceStatus.Rejected,"Insufficient gold for gold expansion",1);
                    var expanded=LocalGoldExpansionRules.Plan(account,before,expansion.Stage);
                    nextCharacter=expanded.Character;next=expanded.Assets;status=LocalCommerceStatus.GoldExpanded;break;
                case LocalAvatarBoxCommand avatarBox:
                    openedBoxTemplate=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0 && row.Slot==avatarBox.Slot)?.Template.TemplateId
                        ??throw new InvalidDataException("Avatar box source slot is empty");
                    var avatarDefinition=avatars?.FindBox(openedBoxTemplate)
                        ??throw new InvalidDataException("Avatar box resources are unavailable");
                    nextCharacter=LocalAvatarBoxRules.Plan(account,before,avatarBox,avatarDefinition,clock?.Invoke()??DateTimeOffset.UtcNow,out next);
                    giftAttachments=avatarDefinition.Categories.Single(c=>c.Index==avatarBox.Category && c.Color==avatarBox.Color).Products
                        .Where(p=>avatarBox.Choices.Any(c=>c.TemplateId==p.Template.TemplateId)).ToImmutableDictionary(p=>p.Template.TemplateId,p=>p.AttachType);
                    status=LocalCommerceStatus.AvatarBoxOpened;break;
                case LocalMagicSealCommand unseal:
                    next=LocalMagicSealRules.Plan(account,before,unseal,templates as ILocalMagicSealCatalog
                        ??throw new InvalidDataException("Magic-seal resources are unavailable"));
                    status=LocalCommerceStatus.MagicSealRemoved;break;
                case LocalMagicSealModifyCommand modify:
                    next=LocalMagicSealRules.Modify(account,before,modify,templates as ILocalMagicSealCatalog
                        ??throw new InvalidDataException("Magic-seal resources are unavailable"));
                    status=LocalCommerceStatus.MagicSealModified;break;
                case LocalCashPackageOpenCommand open:
                    var box=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0 && row.Slot==open.Slot)
                        ??throw new InvalidDataException("Cash package source slot is empty");
                    var openTime=clock?.Invoke()??DateTimeOffset.UtcNow;
                    openedBoxTemplate=box.Template.TemplateId;
                    if(catalog.FindGiftBox(box.Template.TemplateId) is null && avatars?.FindBox(box.Template.TemplateId) is {} avatarGift)
                    {
                        if(open.RequestOpcode!=160 || open.RandomRequest)throw new InvalidDataException("Avatar gift requires its selection request");
                        var category=avatarGift.Categories.SingleOrDefault(c=>c.Index==open.Category && c.Color==open.Subcategory)
                            ??throw new InvalidDataException("Avatar gift category is unavailable");
                        var choices=LocalGiftBoxRules.ResolveChoices(open,avatarGift.SelectionCount==0?category.Products.Length:avatarGift.SelectionCount);
                        if(choices.Attributes.Any(a=>!choices.Items.Any(i=>i.TemplateId==a.TemplateId)))
                            throw new InvalidDataException("Avatar gift attribute is not selected");
                        var selected=choices.Items.Select(item=>new LocalAvatarBoxChoice(item.TemplateId,
                            choices.Attributes.SingleOrDefault(a=>a.TemplateId==item.TemplateId)?.Ability??(byte)0)).ToImmutableArray();
                        nextCharacter=LocalAvatarBoxRules.Plan(account,before,new(open.Sequence,open.Slot,open.Category,open.Subcategory,selected),avatarGift,openTime,out next);
                        giftAttachments=category.Products.Where(p=>selected.Any(c=>c.TemplateId==p.Template.TemplateId))
                            .ToImmutableDictionary(p=>p.Template.TemplateId,p=>p.AttachType);
                    }
                    else if((catalog.FindGiftBox(box.Template.TemplateId)??catalog.EnsureGiftBox(box.Template.TemplateId)) is {} gift)
                    {
                        if(open.RequestOpcode!=gift.RequestOpcode || open.RandomRequest!=gift.RandomUse)
                            throw new InvalidDataException("Gift box request does not match its resource use type");
                        var choices=new LocalGiftBoxRequestChoices(open.Selections,[]);
                        if(!gift.RandomUse && gift.SelectionCount>=0)
                        {
                            _=gift.Categories.FirstOrDefault(c=>c.Index==open.Category && c.SubIndex==open.Subcategory)
                                ??throw new InvalidDataException("Gift category is unavailable");
                            choices=LocalGiftBoxRules.ResolveChoices(open,gift.SelectionCount);
                        }
                        else if(!open.Candidates.IsEmpty)throw new InvalidDataException("Non-selection gift cannot accept choice vectors");
                        if(LocalWeiyangCompass.IsGiftBox(gift) && gift.Usage is null && gift.Materials.IsEmpty)
                        {
                            if(store is not ILocalWeiyangStore compassStore||!open.Selections.IsEmpty||open.Category!=0||open.Subcategory!=0)
                                throw new InvalidDataException("Compass gift requires a native inventory and a random request");
                            var (_,_,slots)=await compassStore.ReadWeiyangAsync(account,true,token);
                            compasses=LocalGiftBoxRules.DrawCompasses(character,before,box,gift,openTime,open.OpenCount,slots,WeiyangData?.Invoke());
                            giftDebits=[new(box.InstanceId,open.OpenCount,box)];compassGift=true;
                            next=LocalAssetsRules.Consume(account,before,giftDebits[0]);
                            giftRewards=compasses.GroupBy(c=>c.Template).Select(g=>new LocalGiftBoxReward(g.Key,(uint)g.Count(),null)
                                {AttachType=(byte)(g.First().Info.Tradable?0:5)}).ToImmutableArray();
                            status=LocalCommerceStatus.PackageOpened;
                            break;
                        }
                        var plan=LocalGiftBoxRules.Plan(account,before,open.Slot,choices.Items,gift,openTime,open.Category,open.Subcategory,choices.Attributes,
                            openCount:open.OpenCount);
                        next=plan.Assets;nextCharacter=plan.Character;giftDebits=plan.Debits;giftRewards=plan.Rewards;
                        broadcastBoxUse=gift.BroadcastOnUse;
                        giftAttachments=plan.Rewards.GroupBy(r=>r.TemplateId).ToImmutableDictionary(g=>g.Key,g=>g.First().AttachType);
                        if(plan.Rewards.Any(r=>r.Dedicated is LocalGiftDedicated.Talisman or LocalGiftDedicated.Rune))
                        {
                            if(store is not ILocalTalismanStore stones)throw LocalGiftBoxRules.Refusal("当前存档不支持护石和符文，礼盒已保留。");
                            var (rows,_)=await stones.ReadTalismanRowsAsync(account,false,token);
                            talismanChange=LocalGiftBoxRules.GrantTalismans(plan.Rewards,rows);
                            talismans=new(account.OwnerGuid,account.Epoch,character.Id,
                                rows.Concat(talismanChange.Put).OrderBy(r=>r.List).ThenBy(r=>r.Slot).ToImmutableArray());
                        }
                        if(plan.Rewards.Any(r=>r.Dedicated==LocalGiftDedicated.Compass))
                        {
                            if(store is not ILocalWeiyangStore compassStore)throw LocalGiftBoxRules.Refusal("当前存档不支持司南，礼盒已保留。");
                            var (_,_,slots)=await compassStore.ReadWeiyangAsync(account,true,token);
                            compasses=LocalGiftBoxRules.GrantCompasses(plan.Rewards,slots,WeiyangData?.Invoke());
                        }
                        (next,contractGrant)=GrantContracts(next,plan.Rewards,openTime);
                        status=LocalCommerceStatus.PackageOpened;
                        break;
                    }
                    else
                    {
                        if(open.RequestOpcode!=510 || !open.Selections.IsEmpty || !open.Candidates.IsEmpty || open.RandomRequest)
                            throw new InvalidDataException("Fixed cash package cannot accept choices");
                        var package=catalog.ResolvePackage(box.Template.TemplateId);
                        next=LocalCashPackageRules.Open(account,before,open.Slot,package,openTime);
                        // The result window lists this grant in package order, independently of the merged inventory slots.
                        if(openedBoxTemplate==LocalCashPackageRules.SaintPackageId)
                            giftRewards=package.Contents.Select(row=>new LocalGiftBoxReward(row.Template.TemplateId,row.Count,row.Template)).ToImmutableArray();
                    }
                    status=LocalCommerceStatus.PackageOpened;
                    (next,contractGrant)=ActivateContracts(before,next,giftRewards,openTime);
                    break;
                case LocalMailReadCommand:
                    LocalMailboxRules.Validate(character.Gameplay.Mailbox);return new("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.MailRead,account,before));
                case LocalNpcBuyCommand {Shop:uint.MaxValue} trading:
                    if(!town || dungeonRoom is not null)throw new InvalidDataException("Trading requires a visible town NPC");
                    return await new LocalNpcPurchaseExecutor(store,catalog,clock).ExecuteAsync(account,before,trading,context,token);
                case LocalNpcBuyCommand {Kind:not 0}:
                    throw new InvalidDataException("Trading requests cannot use an ordinary shop");
                case LocalNpcBuyCommand {Npc:2,Shop:15,Template:LocalSeriaExchangeRules.Product} seria when catalog.SeriaExchange is not null:
                    if(dungeonRoom is not null||!town)throw new InvalidDataException("Seria exchange requires a ready town");
                    seriaPurchase=new(seria,seriaPurchaseTime??throw new InvalidDataException("Seria exchange time is unavailable"));
                    next=LocalSeriaExchangeRules.Plan(account,before,seriaPurchase,catalog);status=LocalCommerceStatus.Bought;break;
                case LocalNpcBuyCommand buy:
                    var offer=emergencyCube?catalog.ResolveEmergencyCube(buy.Template):dungeonRoom is null?catalog.ResolveNpc(character,buy.Npc,buy.Shop,buy.Template)
                        :catalog.ResolveDungeonNpc(character,run!.Definition!,dungeonRoom,buy.Npc,buy.Shop,buy.Template);
                    if(offer.Purchase is not null||buy.Shop==LocalGoldenDustRules.Shop||buy.Npc==LocalGoldenDustRules.Npc)
                        return await new LocalNpcPurchaseExecutor(store,catalog,clock).ExecuteAsync(account,before,buy,context,token,dungeonRoom is null?null:run);
                    uint count=offer.Equipment?buy.Count<=1?1u:throw new InvalidDataException("Equipment purchase requires one instance"):buy.Count;
                    if(count is <1 or >ushort.MaxValue)throw new InvalidDataException("NPC purchase amount outside native range");
                    long debit=checked((long)offer.UnitPrice*count);if(debit>before.Gold)throw new InvalidDataException("Insufficient gold");
                    var npcProduct=Template(offer.TemplateId);
                    // 带期限或删除日的商品按完整模板发放。
                    var npcGrant=npcProduct.PvfGiftItem&&!offer.Equipment
                        ?LocalGiftBoxRules.Grant(npcProduct,count,clock?.Invoke()??DateTimeOffset.UtcNow):Grant(offer.TemplateId,count);
                    next=LocalAssetMutations.PlanChange(account,before,PurchaseMaterials(before,offer,count),[npcGrant],new(Gold:-debit));status=LocalCommerceStatus.Bought;break;
                case LocalCashBuyCommand cash:
                    var purchaseTime=clock?.Invoke()??DateTimeOffset.UtcNow;
                    var cashLines=cash.Lines;
                    var ordinaryLines=cashLines.Where(row=>row.Ordinary).ToImmutableArray();
                    var cashOffers=ordinaryLines.Select(row=>catalog.ResolveCash(character,row.Commodity)).ToImmutableArray();
                    if(deathCoin && cashOffers[0] is not {RevivalCoins:true,TemplateId:1,Count:1})
                        throw new InvalidDataException("Countdown product is not a single revival coin");
                    if(cashOffers.Where((offer,i)=>offer.Commodity!=ordinaryLines[i].Commodity || offer.Count==0
                        ||!offer.NativeFreePointOnly&&(offer.Cera==0&&offer.Gold==0||offer.Cera!=0&&offer.Gold!=0)).Any())
                        throw new InvalidDataException("Cash catalog offer differs from requested cart identity or quantity");
                    foreach(var paymentOffer in cashOffers)LocalCashPaymentRules.RequireOffer(paymentOffer);
                    if(cashLines.Any(row=>!row.Ordinary&&(row.CouponTemplate!=0||row.CouponSlot!=0)))
                        throw new InvalidDataException("Avatar coupon purchase requires its own verified product qualification");
                    var couponDebits=LocalCashCouponRules.Debits(account,before,ordinaryLines,cashOffers,purchaseTime);
                    foreach(var cashOffer in cashOffers)LocalCashOwnedItems.RequirePurchase(before,cashOffer);
                    if(cashOffers.Any(offer=>offer.Premium is not null||offer.BattlePass is not null||offer.CharacterSlot is not null||offer==LocalPremiumRules.KingOffer))
                        premiumPurchase=new(cashLines,purchaseTime);
                    if(cashOffers.Any(offer=>offer.TargetAvatarExpansion!=0))
                    {
                        if(cashLines.Length!=1)throw new InvalidDataException("Avatar capacity requires its single next-stage purchase");
                        var avatarCapacity=LocalCashAvatarCapacityRules.PlanPurchase(account,before,cashOffers[0]);
                        nextCharacter=avatarCapacity.Character;next=avatarCapacity.Assets;status=LocalCommerceStatus.CashBought;break;
                    }
                    for(int i=0;i<cashOffers.Length;i++)if(cashOffers[i].NameTag is {} nameTag)
                    {
                        // Native 02C00930 / 02C00AA1 excludes visual kind17 from the shopping basket.
                        if(cashLines.Length!=1)throw new InvalidDataException("Name tags require a single immediate purchase");
                        // ordinaryLines 已校验 00/FF/00 或 00/FF/FF。天数由商品号决定，不用装扮型号筛选。
                        var nameTagOffer=cashOffers[i];
                        if(nameTagOffer.TemplateId!=nameTag.Template.TemplateId || nameTagOffer.Commodity!=nameTag.Commodity
                            || nameTagOffer.Cera!=nameTag.Cera || nameTagOffer.Count!=1 || nameTagOffer.BonusItems.Length!=0 || nameTagOffer.RevivalCoins
                            || nameTagOffer.PetTemplate is not null || nameTagOffer.AccountRestriction!=0 || nameTagOffer.CharacterRestriction!=0)
                            throw new InvalidDataException("Name tag purchase differs from its native visual row");
                        LocalCashNameTagRules.RequireBuyer(character,nameTag);
                    }
                    if(cashOffers.Any(offer=>offer.TargetAccountCargoCapacity!=0))
                    {
                        if(cashLines.Length!=1)throw new InvalidDataException("Account cargo expansion requires its single next-stage purchase");
                        next=LocalCashAccountCargoRules.PlanPurchase(account,before,cashOffers[0]);status=LocalCommerceStatus.CashBought;break;
                    }
                    if(cashOffers.Any(offer=>offer.TargetPersonalCargoCapacity!=0))
                    {
                        if(cashLines.Length!=1)throw new InvalidDataException("Personal cargo expansion requires its single next-stage purchase");
                        next=LocalCashCargoRules.PlanPurchase(account,before,cashOffers[0]);status=LocalCommerceStatus.CashBought;break;
                    }
                    if(cashOffers.Any(offer=>offer.TargetBagExpansion!=0))
                    {
                        if(cashLines.Length!=1)throw new InvalidDataException("Inventory expansion requires its single-stage purchase");
                        var cashOffer=cashOffers[0];
                        if(before.Cera<cashOffer.Cera)return Failure(LocalCommerceStatus.Rejected,"Insufficient CERA",11);
                        next=LocalInventoryExpansionRules.PlanPurchase(account,before,cashOffer);status=LocalCommerceStatus.CashBought;break;
                    }
                    var cartPlan=LocalCashCartRules.Plan(account,before,cashLines,purchaseTime,catalog,templates,avatars,skills:skills);
                    next=cartPlan.Assets;nextCharacter=cartPlan.Character;refreshPets=cartPlan.RefreshPets;
                    if(cashOffers.Any(offer=>offer.SkillStyle is not null))
                        skillStylePurchase=new(cashLines,purchaseTime,cartPlan.QualitySeeds);
                    if(premiumPurchase is not null)premiumPurchase=premiumPurchase with {QualitySeeds=cartPlan.QualitySeeds};
                    if(next.Cera==before.Cera&&!LocalItemRules.SameCashPurchases(before,next))
                        freePurchase=new(cashLines,purchaseTime);
                    // 点券消费按实际扣除额 1% 返还积分，与扣点券同一事务提交（成品服 15900→+159）。
                    // 公会红包在 (r)cerashop.etc 的 [specific product mileage] 里写明返还 0。
                    long hongbao=cashOffers.Where(offer=>LocalGuildHongbaoRules.IsItem(offer.TemplateId)).Sum(offer=>(long)offer.Cera);
                    if(premiumPurchase is null&&skillStylePurchase is null&&freePurchase is null&&next.Cera<before.Cera)
                        next=next with {Mileage=checked(before.Mileage+LocalMileageRules.Earn(before.Cera-next.Cera-hongbao))};
                    status=LocalCommerceStatus.CashBought;break;
                case LocalSellCommand sale:
                    if(sale.Rows.IsDefault || sale.Rows.Length is <1 or >255 || sale.Rows.Select(r=>(r.List,r.Slot)).Distinct().Count()!=sale.Rows.Length)throw new InvalidDataException("Sale sources invalid or repeated");
                    var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();long credit=0;
                    var soldArtifacts=ImmutableArray.CreateBuilder<Guid>();
                    if(sale.Rows.Any(r=>r.List==46))
                    {
                        if(store is not ILocalTalismanStore storage||TalismanCatalog is null||sale.Shortcut!=Guid.Empty)
                            throw new InvalidDataException("Sale product is unavailable or requires unsupported rules");
                        var (stored,_)=await storage.ReadTalismanRowsAsync(account,false,token);
                        var sold=ImmutableArray.CreateBuilder<LocalTalismanRow>();
                        foreach(var line in sale.Rows.Where(r=>r.List==46))
                        {
                            var stone=stored.SingleOrDefault(r=>r.List==46&&r.Slot==line.Slot)
                                ??throw new InvalidDataException("Sale source is absent");
                            if(line.Count!=1||!stone.Valid||stone.Locked||stone.Socketed
                                ||TalismanCatalog.Rules.Find(stone.Template) is not {} entry
                                ||entry.Rune!=(stone.Slot>=LocalTalismanRow.FirstRune))
                                throw new InvalidDataException("Talisman sale source is locked or invalid");
                            credit=checked(credit+catalog.SalePrice(stone.Template,character.Id));
                            sold.Add(stone);
                        }
                        talismanChange=new(sold.ToImmutable(),[]);
                        talismans=new(account.OwnerGuid,account.Epoch,character.Id,stored.RemoveRange(sold));
                    }
                    foreach(var line in sale.Rows)
                    {
                        if(line.List==46)continue;
                        if(line.List==LocalPetArtifactTrade.List&&sale.Shortcut!=Guid.Empty&&line.Count==1)
                        {
                            var artifact=LocalPetArtifactTrade.Require(character,line.Slot);
                            credit=checked(credit+catalog.SalePrice(artifact.Template.TemplateId,character.Id));soldArtifacts.Add(artifact.InstanceId);
                            continue;
                        }
                        if(line.List!=0 || line.Count==0)throw new InvalidDataException("Sale requires ordinary inventory");
                        var row=LocalItemRules.All(before).SingleOrDefault(a=>a.Location==0 && a.Slot==line.Slot)??throw new InvalidDataException("Sale source is absent");
                        if(line.Count>row.Count || row.Template.Kind!=LocalItemKind.Stackable && line.Count!=1)throw new InvalidDataException("Sale amount exceeds source quantity");
                        credit=checked(credit+(long)catalog.SalePrice(row,character.Id)*line.Count);debits.Add(new(row.InstanceId,line.Count,row));
                    }
                    next=debits.Count==0&&credit==0?before:LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new(Gold:credit));artifactSale=soldArtifacts.ToImmutable();
                    nextCharacter=LocalPetArtifactTrade.Remove(nextCharacter,artifactSale);status=LocalCommerceStatus.Sold;break;
                case LocalDisassembleCommand dis:
                    disassembly=LocalEquipmentDisassemblyRules.Plan(account,before,dis,catalog,templates,RandomNumberGenerator.GetInt32(int.MaxValue));
                    nextCharacter=LocalTitleItemEvents.Disassembled(character,before,disassembly);
                    next=disassembly.Assets;status=LocalCommerceStatus.Disassembled;break;
                case LocalMailClaimCommand claim:
                    var transferPlan=LocalMailboxRules.ClaimIntoInventory(account,before,claim.Ids);var claimPlan=transferPlan.Claim;
                    next=transferPlan.Assets;
                    nextCharacter=character with {Gameplay=character.Gameplay with {Mailbox=claimPlan.Mailbox}};claims=claimPlan.Claims;status=LocalCommerceStatus.MailClaimed;break;
                case LocalMailChangeCommand change:
                    var mailbox=LocalMailboxRules.Change(character.Gameplay.Mailbox,change.Ids,change.State);
                    nextCharacter=character with {Gameplay=character.Gameplay with {Mailbox=mailbox}};status=LocalCommerceStatus.MailChanged;break;
                case LocalSystemMailCommand delivery:
                    var delivered=LocalMailboxRules.Deliver(character.Id,character.Gameplay.Mailbox,delivery.DeliveryKey,delivery.Draft,delivery.Created);mailId=delivered.MailId;
                    if(!delivered.Created)return new("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.MailDelivered,account,before,MailId:mailId));
                    nextCharacter=character with {Gameplay=character.Gameplay with {Mailbox=delivered.Next}};status=LocalCommerceStatus.MailDelivered;break;
                default:throw new InvalidDataException("Commerce operation is unsupported");
            }
            if(talismanChange is null&&LocalItemRules.SameAssets(before,next) && LocalItemRules.SameProfile(character.Gameplay,nextCharacter.Gameplay))
                return new("LocalCommerce",new LocalCommerceOutcome(status,account,before,Claims:claims,MailId:mailId));
            // 单卖零价符文时，只有专栏实例变更，普通背包和金币的版本都不变。
            var write=commerce is LocalSellCommand&&talismanChange is not null
                ?await ((ILocalTalismanStore)store).PrepareTalismanChangeAsync(account,before,next,talismanChange,token)
                :talismanChange is not null||!compasses.IsEmpty&&!compassGift
                ?await store.PrepareGiftChangeAsync(account,before,nextCharacter,next,contractGrant,talismanChange,compasses,token)
                :compassGift
                ?await ((ILocalWeiyangStore)store).PrepareCompassGiftAsync(account,before,giftDebits[0],compasses,token)
                :commerce is LocalAccountCargoGoldCommand goldTransferCommand
                ?await store.PrepareAccountCargoGoldAsync(account,before,next,goldTransferCommand,catalog,token)
                :commerce is LocalAccountCargoUpgradeCommand cargoUpgrade
                ?await store.PrepareAccountCargoUpgradeAsync(account,before,next,cargoUpgrade.Open,catalog,token)
                :skillStylePurchase is not null
                ?await store.PrepareSkillStyleCartAsync(account,before,nextCharacter,next,skillStylePurchase,catalog,templates,avatars,skills!,token)
                :premiumPurchase is not null
                ?await store.PreparePremiumCartAsync(account,before,nextCharacter,next,premiumPurchase,catalog,templates,avatars,token)
                :seriaPurchase is not null
                ?await store.PrepareSeriaExchangeAsync(account,before,next,seriaPurchase,catalog,token)
                :freePurchase is not null
                ?await store.PrepareFreeCashPurchaseAsync(account,before,nextCharacter,next,freePurchase,catalog,templates,token)
                :commerce is LocalEquipmentRepairCommand
                ?await store.PrepareEquipmentRepairAsync(account,before,next,repairCatalog,token)
                :!artifactSale.IsDefaultOrEmpty
                ?await store.PreparePetArtifactSaleAsync(account,before,nextCharacter,next,artifactSale,token)
                :disassembly is not null
                ?await store.PrepareEquipmentDisassemblyAsync(account,before,disassembly,token)
                :contractGrant is not null
                ?await store.PrepareContractGrantAsync(account,before,nextCharacter,next,contractGrant,token)
                :await store.PrepareGameplayChangeAsync(account,before,nextCharacter,next,token);
            try{return new("LocalCommerce",Prepared:new Prepared(write,account,before,nextCharacter,next,status,claims,mailId,
                commerce is LocalSystemMailCommand?null:request,scene,refreshPets,openedBoxTemplate,broadcastBoxUse,giftAttachments,giftRewards,giftDebits,
                seriaPurchase,clock,catalog,compasses,talismans));}catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failure(LocalCommerceStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Failure(LocalCommerceStatus.PersistenceFailure,ex.Phase,commerce is LocalNpcBuyCommand?(ushort)0:(ushort)4);}
        catch(LocalSkillRuleException ex){return Failure(LocalCommerceStatus.Rejected,ex.Message,
            commerce is LocalCashBuyCommand?(ushort)20:ex.Code);}
        catch(InvalidDataException ex)
        {
            if(commerce is LocalInventoryDiscardCommand && ex.Data[nameof(LocalInventoryDiscardLine)] is LocalInventoryDiscardLine failed)
                return new("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.Rejected,account,published,Reason:ex.Message){FailedDiscard=failed});
            bool capacity=ex.Message.Contains("full",StringComparison.OrdinalIgnoreCase) || ex.Data.Contains(nameof(LocalAssetLimitKind));
            ushort error=ex.Data["CashError"] is ushort cashError?cashError:(ushort)(commerce switch {LocalEquipmentRepairCommand=>0,LocalDisassembleCommand when !capacity=>0,LocalCashPackageOpenCommand when capacity=>22,LocalCashBuyCommand when capacity=>4,LocalCashBuyCommand=>20,_=>4});
            // Native BUY21 error 4 specifically means the destination is full.
            if(commerce is LocalNpcBuyCommand&&!capacity)error=0;
            // 领取邮件同理：只有栏位真满了才用 4，其余由 Host 发中文原因。
            if(commerce is LocalMailClaimCommand&&ex.Message!=LocalAssetMutations.DestinationFullReason)error=0;
            if(commerce is LocalAccountCargoGoldCommand)
                error=ex.Message switch {"Account cargo gold limit exceeded"=>95,"Carried gold would exceed the prepared level limit"=>94,_=>10};
            return new("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.Rejected,account,published,Reason:ex.Message,Error:error)
                {PlayerMessage=LocalGiftBoxRules.PlayerMessage(ex)});
        }
        catch(OverflowException){return Failure(LocalCommerceStatus.Rejected,"Commerce quantity or wallet overflow",commerce is LocalCashBuyCommand?(ushort)20:(ushort)4);}
    }
    private static ImmutableArray<LocalFateExchangeCount> SeriaCounts(LocalAssetsSnapshot assets,DateTimeOffset now)
        =>[new(LocalSeriaExchangeRules.Product,(int)Math.Min(1u,LocalSeriaExchangeRules.Purchased(assets,now)))];
    private static ImmutableArray<LocalAssetDebit> PurchaseMaterials(LocalAssetsSnapshot assets,LocalNpcOffer offer,uint count)
    {
        if(offer.Materials.IsDefault || offer.Materials.Any(m=>m.TemplateId==0 || m.Count==0)
            || offer.Materials.Select(m=>m.TemplateId).Distinct().Count()!=offer.Materials.Length)
            throw new InvalidDataException("NPC material purchase cost is invalid");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var material in offer.Materials)
        {
            ulong left=checked((ulong)material.Count*count);
            foreach(var row in LocalItemRules.All(assets).Where(r=>r.Location==0 && r.Template.Kind==LocalItemKind.Stackable
                && r.Template.TemplateId==material.TemplateId && !r.Attributes.Locked
                && (r.Attributes.ExpiresAt is null || r.Attributes.ExpiresAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds())).OrderBy(r=>r.Slot))
            {
                uint take=(uint)Math.Min(left,row.Count);if(take>0)debits.Add(new(row.InstanceId,take,row));left-=take;if(left==0)break;
            }
            if(left!=0)throw new InvalidDataException("Insufficient NPC purchase materials");
        }
        return debits.ToImmutable();
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        private readonly LocalSeriaExchangeProof? _seria;private readonly Func<DateTimeOffset>? _clock;
        public CommandEffect Success {get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot beforeAccount,LocalAssetsSnapshot before,LocalCharacter plannedCharacter,
            LocalAssetsSnapshot planned,LocalCommerceStatus status,ImmutableArray<(long Mail,long Claim)> claims,long mailId,string? request,string scene,bool refreshPets,
            uint openedBoxTemplate,bool broadcastBoxUse,ImmutableDictionary<uint,byte> giftAttachments,ImmutableArray<LocalGiftBoxReward> giftRewards,ImmutableArray<LocalAssetDebit> giftDebits,
            LocalSeriaExchangeProof? seria,Func<DateTimeOffset>? clock,ILocalCommerceCatalog catalog,ImmutableArray<LocalWeiyangCompass> compassGrants,
            LocalTalismanState? talismans)
        {
            _seria=seria;_clock=clock;
            _write=write;var account=write.ProposedAccount;var assets=write.ProposedAssets;
            if(status==LocalCommerceStatus.Sold&&talismans is not null)
                LocalPreparedGameplayProof.Validate(write,beforeAccount,before,plannedCharacter,planned);
            else
            {
                planned=LocalBattlePassGameplayProgress.Normalize(write,beforeAccount,before,plannedCharacter,planned);
                ValidatePrepared(beforeAccount,before,plannedCharacter,planned,account,assets);
            }
            var prior=LocalItemRules.All(before).ToDictionary(r=>r.InstanceId,r=>r.Count);
            foreach(var debit in giftDebits)prior[debit.InstanceId]=checked(prior[debit.InstanceId]-debit.Count);
            var grants=LocalItemRules.All(assets).Where(r=>(r.Location==LocalItemRules.BagLocation(r.Template)
                    || !claims.IsDefaultOrEmpty && r.Location==LocalItemRules.GrantLocation(r.Template)) && r.Count>prior.GetValueOrDefault(r.InstanceId))
                .Select(r=>new LocalAssetGrantResult(r.InstanceId,r.Template.TemplateId,r.Location,r.Slot,r.Count-prior.GetValueOrDefault(r.InstanceId))).OrderBy(r=>r.Slot).ToImmutableArray();
            var result=new LocalCommerceOutcome(status,account,assets,grants,claims,mailId,true)
                {RefreshSkillStyles=beforeAccount.Selected!.Gameplay.SkillStyles is null&&account.Selected!.Gameplay.SkillStyles is not null,
                    RefreshCharacterSlots=before.Premium.CharacterSlotExpansion!=assets.Premium.CharacterSlotExpansion,
                    ExchangeCounts=seria is null?[]:LocalNpcPurchaseExecutor.Counts(catalog,account.Selected!,assets,2,seria.PurchasedAt),
                    RefreshPets=refreshPets,RefreshPersonalCargo=assets.PersonalCargoCapacity!=before.PersonalCargoCapacity,
                    RefreshAccountCargo=assets.AccountCargoCapacity!=before.AccountCargoCapacity,
                    RefreshAvatarCapacity=account.Selected!.Gameplay.SpecialAssets.AvatarExpansion!=beforeAccount.Selected!.Gameplay.SpecialAssets.AvatarExpansion,
                    RefreshNameTag=account.Selected!.Gameplay.NameTag!=beforeAccount.Selected!.Gameplay.NameTag,
                    PremiumChanged=account.Premium!=beforeAccount.Premium,
                    OpenedBoxTemplate=openedBoxTemplate,BroadcastBoxUse=broadcastBoxUse,GiftRewardAttachTypes=giftAttachments,GiftRewards=giftRewards,CompassGrants=compassGrants,Talismans=talismans,
                    SingleGiftSourceSlot=giftDebits is [{Expected:{Location:0} source}] && source.Template.TemplateId==openedBoxTemplate
                        ?source.Slot:null,
                    GiftCoins=openedBoxTemplate!=0?checked((uint)Math.Max(0,assets.Coin-before.Coin)):0,
                    GiftGold=openedBoxTemplate!=0?checked((uint)Math.Max(0,assets.Gold-before.Gold)):0,
                    GiftSpecialGrants=openedBoxTemplate==0?[]:account.Selected!.Gameplay.SpecialAssets.Items
                        .Where(row=>!beforeAccount.Selected!.Gameplay.SpecialAssets.Items.Any(old=>old.InstanceId==row.InstanceId))
                        .OrderBy(row=>row.Location).ThenBy(row=>row.Slot).ToImmutableArray()};
            var replay=request is null?null:new LocalCommerceReplay(request,assets.Revision,assets.AccountRevision,result){Scene=scene};
            Success=new("LocalCommerce",result with {Replay=replay});_failure=new("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.PersistenceFailure,beforeAccount,before,Reason:"Commit"));
        }
        public CommandEffect? Commit(){if(_seria is not null&&LocalCashPurchaseLimits.DayStart(_clock?.Invoke()??DateTimeOffset.UtcNow)!=LocalCashPurchaseLimits.DayStart(_seria.PurchasedAt)){Dispose();return _failure;}try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
    public static void ValidatePrepared(LocalAccountSnapshot beforeAccount,LocalAssetsSnapshot before,LocalCharacter plannedCharacter,
        LocalAssetsSnapshot planned,LocalAccountSnapshot actualAccount,LocalAssetsSnapshot actual)
    {
        if(!LocalAssetsRules.MatchesMaterialization(before,planned,actual))
            throw new InvalidDataException("Prepared commerce wallets, capacity, receipts or revision differ from plan");
        var actualRows=LocalItemRules.All(actual);var plannedRows=LocalItemRules.All(planned);var priorIds=LocalItemRules.All(before).Concat(beforeAccount.Selected!.Gameplay.ReservedAssets()).Select(r=>r.InstanceId).ToHashSet();
        if(actualRows.Length!=plannedRows.Length)
            throw new InvalidDataException("Prepared commerce identities differ from complete plan");
        var positions=new Dictionary<(byte,ushort),LocalItemAsset>(actualRows.Length);
        var identities=new HashSet<Guid>(actualRows.Length);
        foreach(var row in actualRows)
            if(row.InstanceId==Guid.Empty||!identities.Add(row.InstanceId)||!positions.TryAdd((row.Location,row.Slot),row))
                throw new InvalidDataException("Prepared commerce identities or positions are duplicated");
        foreach(var row in plannedRows)
        {
            if(!positions.TryGetValue((row.Location,row.Slot),out var match)
                || row.InstanceId==Guid.Empty && priorIds.Contains(match.InstanceId)
                || !LocalItemRules.Same(row.InstanceId==Guid.Empty?row with {InstanceId=match.InstanceId}:row,match))
                throw new InvalidDataException("Prepared commerce asset core/detail differs from plan");
        }
        if(!LocalSpecialAssetsRules.MatchesSpecialMaterialization(plannedCharacter.Gameplay,actualAccount.Selected!.Gameplay))
            throw new InvalidDataException("Prepared commerce special instance, core or detail differs from plan");
        var normalized=actualAccount.Selected.Gameplay with {SpecialAssets=plannedCharacter.Gameplay.SpecialAssets,Mailbox=actualAccount.Selected.Gameplay.Mailbox with {Mails=actualAccount.Selected.Gameplay.Mailbox.Mails.Select(mail=>
        {
            var plan=plannedCharacter.Gameplay.Mailbox.Mails.SingleOrDefault(m=>m.MailId==mail.MailId);if(plan is null)return mail;
            return mail with {Attachments=mail.Attachments.Select(a=>plan.Attachments.SingleOrDefault(p=>p.ClaimId==a.ClaimId) is {Asset.InstanceId:var id} && id==Guid.Empty
                ?a with {Asset=a.Asset with {InstanceId=Guid.Empty}}:a).ToImmutableArray()};
        }).ToImmutableArray()}};
        if(!LocalItemRules.SameProfile(normalized,plannedCharacter.Gameplay))throw new InvalidDataException("Prepared commerce profile differs from plan");
        var reserved=actualAccount.Selected.Gameplay.ReservedAssets();
        if(reserved.Any(r=>r.InstanceId==Guid.Empty) || reserved.Select(r=>r.InstanceId).Concat(actualRows.Select(r=>r.InstanceId)).Distinct().Count()!=reserved.Length+actualRows.Length)
            throw new InvalidDataException("Prepared mailbox attachment identity is empty or has another owner");
        foreach(var mail in plannedCharacter.Gameplay.Mailbox.Mails)
            foreach(var attachment in mail.Attachments.Where(a=>a.Asset.InstanceId==Guid.Empty))
            {
                var committed=actualAccount.Selected.Gameplay.Mailbox.Mails.Single(m=>m.MailId==mail.MailId).Attachments.Single(a=>a.ClaimId==attachment.ClaimId).Asset;
                if(committed.InstanceId==Guid.Empty || priorIds.Contains(committed.InstanceId))throw new InvalidDataException("New mail attachment reused an existing asset identity");
            }
        var expected=LocalAssetsRules.ProposedGameplayAccount(beforeAccount,before,plannedCharacter,actual);
        var normalizedActual=actualAccount with {Selected=actualAccount.Selected with {Gameplay=plannedCharacter.Gameplay},Characters=actualAccount.Characters.Select(c=>c.Id==plannedCharacter.Id?c with {Gameplay=plannedCharacter.Gameplay}:c).ToImmutableArray()};
        if(!LocalAssetsRules.SameAccountFacts(expected,normalizedActual))throw new InvalidDataException("Prepared commerce changed unrelated account or character facts");
        LocalAssetsRules.Validate(actual,actualAccount);LocalMailboxRules.Validate(actualAccount.Selected.Gameplay.Mailbox);
    }

    // 礼盒里的契约不进背包，按数量直接延长账号特权。
    private static (LocalAssetsSnapshot Assets,LocalContractGrantProof? Proof) GrantContracts(LocalAssetsSnapshot next,
        ImmutableArray<LocalGiftBoxReward> rewards,DateTimeOffset now)
    {
        var premium=next.Premium;int granted=0;
        foreach(var reward in rewards)
        {
            if(!reward.Contract||!LocalContractRegistry.TryGet(reward.TemplateId,out var grant))continue;
            long seconds=checked((long)grant.Days*86400L*reward.Count);
            if(seconds is <=0 or >int.MaxValue)throw LocalGiftBoxRules.Refusal("契约时长超过上限，礼盒已保留。");
            premium=LocalPremiumRules.Grant(premium,grant.PremiumType,(int)seconds,now);granted=checked(granted+(int)reward.Count);
        }
        return granted==0?(next,null):(next with {Premium=premium},new(premium,granted));
    }

    /// <summary>
    /// 契约道具直接生效：开礼包后把主背包里的契约道具折算成账号到期时间并移出背包。
    /// 参照90版premium.ActivateInventoryContracts的累加到到期时间+移除道具做法，
    /// 这样不会因为重复开包而重复叠加，也不需要客户端再点一次"使用"。
    /// </summary>
    private static (LocalAssetsSnapshot Assets,LocalContractGrantProof? Proof) ActivateContracts(
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ImmutableArray<LocalGiftBoxReward> rewards,DateTimeOffset now)
    {
        if(rewards.IsDefaultOrEmpty)return (next,null);
        var pending=new Dictionary<uint,int>();
        foreach(var reward in rewards)
        {
            if(reward.Wallet is not null||reward.Count==0||!LocalContractRegistry.TryGet(reward.TemplateId,out _))continue;
            int count=(int)Math.Min((long)reward.Count,int.MaxValue);
            pending[reward.TemplateId]=pending.TryGetValue(reward.TemplateId,out int seen)?checked(seen+count):count;
        }
        if(pending.Count==0)return (next,null);
        // Newly planned rows all have Guid.Empty until SQLite materializes them. Identify only
        // the actual contract slots, and activate just the quantity added to an existing stack.
        var prior=before.Items.ToDictionary(r=>r.InstanceId,r=>r.Count);
        var order=next.Items.Where(r=>r.Location==0&&pending.ContainsKey(r.Template.TemplateId))
            .OrderBy(r=>r.Slot).ToArray();
        var premium=next.Premium;int granted=0;
        var remaining=new Dictionary<(byte Location,ushort Slot),uint>();
        foreach(var row in order)
        {
            if(!pending.TryGetValue(row.Template.TemplateId,out int need)||need<=0)continue;
            if(!LocalContractRegistry.TryGet(row.Template.TemplateId,out var grant))continue;
            var oldCount=prior.GetValueOrDefault(row.InstanceId);
            if(row.Count<=oldCount)continue;
            int take=(int)Math.Min(need,(long)row.Count-oldCount);
            long seconds=checked((long)grant.Days*86400L*take);
            if(seconds<=0||seconds>int.MaxValue)throw new InvalidDataException("Contract grant quantity exceeds the supported range");
            premium=LocalPremiumRules.Grant(premium,grant.PremiumType,(int)seconds,now);
            granted+=take;
            if(need==take)pending.Remove(row.Template.TemplateId);else pending[row.Template.TemplateId]=need-take;
            remaining.Add((row.Location,row.Slot),row.Count-(uint)take);
        }
        if(pending.Count!=0)throw new InvalidDataException("Missing inventory for the contract grant");
        var items=next.Items.Select(r=>remaining.TryGetValue((r.Location,r.Slot),out uint left)?r with {Count=left}:r)
            .Where(r=>r.Count!=0).ToImmutableArray();
        return (next with {Items=items,Premium=premium},new LocalContractGrantProof(premium,granted));
    }

}
