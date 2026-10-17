using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public abstract record LocalCommerceCommand(ushort Sequence) : SessionCommand;
public sealed record LocalCashPackageOpenCommand(ushort Seq,ushort Slot) : LocalCommerceCommand(Seq)
{
    public ImmutableArray<LocalGiftBoxSelection> Selections { get; init; }=[];
    public ushort RequestOpcode { get; init; }=510;
    public byte Category { get; init; }
    public byte Subcategory { get; init; }
    public bool RandomRequest { get; init; }
    public ImmutableArray<LocalGiftBoxRequestChoices> Candidates { get; init; }=[];
}
public sealed record LocalNpcBuyCommand(ushort Seq,uint Template,uint Count,uint Npc,uint Shop) : LocalCommerceCommand(Seq);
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
public enum LocalCommerceStatus { Bought,CashBought,PackageOpened,Sold,Disassembled,MailRead,MailClaimed,MailChanged,MailDelivered,Replayed,Rejected,LeaseLost,PersistenceFailure,MagicSealRemoved,AvatarBoxOpened,GoldExpanded,EquipmentRepaired,InventoryDiscarded }
public sealed record LocalCommerceReplay(string Request,long Revision,long AccountRevision,LocalCommerceOutcome Result) : IModuleState
{
    public string Scene { get; init; }="";
}
public sealed record LocalCommerceOutcome(LocalCommerceStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    ImmutableArray<LocalAssetGrantResult> Grants=default,ImmutableArray<(long Mail,long Claim)> Claims=default,long MailId=0,
    bool Apply=false,string? Reason=null,ushort Error=4,LocalCommerceReplay? Replay=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public bool RefreshPets { get; init; }
    public bool RefreshPersonalCargo { get; init; }
    public bool RefreshAccountCargo { get; init; }
    public bool RefreshAvatarCapacity { get; init; }
    public bool RefreshNameTag { get; init; }
    public uint OpenedBoxTemplate { get; init; }
    public ImmutableDictionary<uint,byte> GiftRewardAttachTypes { get; init; }=ImmutableDictionary<uint,byte>.Empty;
    public ImmutableArray<LocalFateExchangeCount> ExchangeCounts { get; init; }=[];
    public ImmutableArray<LocalSpecialAsset> GiftSpecialGrants { get; init; }=[];
    public uint GiftCoins { get; init; }
    public uint GiftGold { get; init; }
    public ImmutableArray<IModuleState> StateChanges=>!Apply || Assets is null?[]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}

/// <summary>All commerce goes through the existing session and the shared actual asset prepared transaction.</summary>
public sealed class LocalCommerceExecutor(ILocalAssetsStore store,ILocalCommerceCatalog catalog,ILocalItemTemplates templates,ICommandExecutor inner,
    ILocalCashAvatarCatalog? avatars=null,Func<DateTimeOffset>? clock=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalCommerceCommand commerce)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Failure(LocalCommerceStatus result,string? reason=null,ushort error=4)=>new("LocalCommerce",new LocalCommerceOutcome(result,account,published,Reason:reason,Error:error));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalCommerceStatus.LeaseLost);
        var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
        bool town=LocalAssetsRules.CanMove(account,run,recovery);
        try
        {
            var dungeonRoom=town?null:LocalDungeonCommerceRules.CurrentRoom(account,run,recovery);
            if(!town && (dungeonRoom is null || commerce is not (LocalNpcBuyCommand or LocalSellCommand)))
                return Failure(LocalCommerceStatus.Rejected,"Commerce requires a ready town or cleared dungeon shop",commerce is LocalCashBuyCommand?(ushort)20:(ushort)4);
            if(commerce is LocalEquipmentRepairCommand && (run is not null && run.Current(account) && run.Phase!=LocalDungeonPhase.Idle
                || recovery is not null && recovery.Current(account)))
                return Failure(LocalCommerceStatus.Rejected,"Equipment repair is unavailable during dungeon selection or town recovery",0);
            if(commerce is LocalEquipmentRepairCommand repairInput)
            {LocalEquipmentRepairRules.RequireRequest(repairInput);catalog.RequireRepair(account.Selected!,repairInput.Npc);}
            // Validate the current merchant before replay too: a cached transaction
            // cannot authorize another room, run or NPC with the same frame sequence.
            if(dungeonRoom is not null)
            {
                var (npc,shop)=commerce switch
                {LocalNpcBuyCommand buy=>(buy.Npc,buy.Shop),LocalSellCommand sale=>(sale.Npc,sale.Shop),_=>throw new InvalidDataException("Dungeon commerce command is unsupported")};
                catalog.RequireDungeonShop(account.Selected!,run!.Definition!,dungeonRoom,npc,shop);
            }
            string scene=dungeonRoom is null?$"town:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}"
                :$"dungeon:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{run!.RunId:N}:{run.Definition!.Id}:{run.Definition.MazeIndex}:{dungeonRoom.X}:{dungeonRoom.Y}:{dungeonRoom.MapId}:{run.Definition.ResourceHash}";
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            // Default ImmutableArray cannot be serialized. Reject malformed public commands before freezing their request.
            if(commerce is LocalCashPackageOpenCommand boxInput && (boxInput.Selections.IsDefault || boxInput.Selections.Length>255 || boxInput.Selections.Any(s=>s is null)
                    || boxInput.Candidates.IsDefault || boxInput.Candidates.Length>255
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
            string request=commerce is LocalSystemMailCommand or LocalMailReadCommand?string.Empty:JsonSerializer.Serialize(commerce,commerce.GetType());
            if(commerce is not (LocalSystemMailCommand or LocalMailReadCommand) && context.Snapshot.Get<LocalCommerceReplay>() is {} replay
                && replay.Scene==scene && replay.Request==request && replay.Revision==before.Revision && replay.AccountRevision==before.AccountRevision)
                return new("LocalCommerce",replay.Result with {Result=LocalCommerceStatus.Replayed,Account=account,Assets=before,Apply=true,Replay=replay});
            var character=account.Selected!;var nextCharacter=character;LocalAssetsSnapshot next=before;
            LocalCashFreePurchaseProof? freePurchase=null;
            LocalCommerceStatus status;ImmutableArray<(long Mail,long Claim)> claims=[];long mailId=0;bool refreshPets=false;
            uint openedBoxTemplate=0;var giftAttachments=ImmutableDictionary<uint,byte>.Empty;
            ImmutableArray<LocalAssetDebit> giftDebits=[];
            LocalItemTemplate Template(uint id)=>templates.Get(id)??throw new InvalidDataException("Ordinary item template is unavailable or needs a special detail owner");
            LocalAssetGrant Grant(uint id,uint count)
            {
                var t=Template(id);uint quality=t.Kind==LocalItemKind.Stackable?0u:(uint)RandomNumberGenerator.GetInt32(1,999999999);
                return new(t,count,new(quality,t.MaximumDurability));
            }
            switch(commerce)
            {
                case LocalInventoryDiscardCommand discard:
                    next=LocalInventoryDiscardRules.Plan(account,before,discard,templates);status=LocalCommerceStatus.InventoryDiscarded;break;
                case LocalEquipmentRepairCommand repair:
                    next=LocalEquipmentRepairRules.Plan(account,before,repair,catalog);status=LocalCommerceStatus.EquipmentRepaired;break;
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
                    else if(catalog.FindGiftBox(box.Template.TemplateId) is {} gift)
                    {
                        if(open.RequestOpcode!=gift.RequestOpcode || open.RandomRequest!=gift.RandomUse)
                            throw new InvalidDataException("Gift box request does not match its resource use type");
                        var choices=new LocalGiftBoxRequestChoices(open.Selections,[]);
                        if(!gift.RandomUse && gift.SelectionCount>=0)
                        {
                            var category=gift.Categories.SingleOrDefault(c=>c.Index==open.Category && c.SubIndex==open.Subcategory)
                                ??throw new InvalidDataException("Gift category is unavailable");
                            choices=LocalGiftBoxRules.ResolveChoices(open,gift.SelectionCount==0?category.Rewards.Length:gift.SelectionCount);
                        }
                        else if(!open.Candidates.IsEmpty)throw new InvalidDataException("Non-selection gift cannot accept choice vectors");
                        var plan=LocalGiftBoxRules.Plan(account,before,open.Slot,choices.Items,gift,openTime,open.Category,open.Subcategory,choices.Attributes);
                        next=plan.Assets;nextCharacter=plan.Character;giftDebits=plan.Debits;
                        if(plan.Rewards.GroupBy(r=>r.TemplateId).Any(g=>g.Select(r=>r.AttachType).Distinct().Count()!=1))
                            throw new InvalidDataException("Gift reward identity has incompatible attachment variants");
                        giftAttachments=plan.Rewards.GroupBy(r=>r.TemplateId).ToImmutableDictionary(g=>g.Key,g=>g.First().AttachType);
                    }
                    else
                    {
                        if(open.RequestOpcode!=510 || !open.Selections.IsEmpty || !open.Candidates.IsEmpty || open.RandomRequest)
                            throw new InvalidDataException("Fixed cash package cannot accept choices");
                        next=LocalCashPackageRules.Open(account,before,open.Slot,catalog.ResolvePackage(box.Template.TemplateId),openTime);
                    }
                    status=LocalCommerceStatus.PackageOpened;break;
                case LocalMailReadCommand:
                    LocalMailboxRules.Validate(character.Gameplay.Mailbox);return new("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.MailRead,account,before));
                case LocalNpcBuyCommand buy:
                    var offer=dungeonRoom is null?catalog.ResolveNpc(character,buy.Npc,buy.Shop,buy.Template)
                        :catalog.ResolveDungeonNpc(character,run!.Definition!,dungeonRoom,buy.Npc,buy.Shop,buy.Template);
                    uint count=offer.Equipment?buy.Count<=1?1u:throw new InvalidDataException("Equipment purchase requires one instance"):buy.Count;
                    if(count is <1 or >ushort.MaxValue)throw new InvalidDataException("NPC purchase amount outside native range");
                    long debit=checked((long)offer.UnitPrice*count);if(debit>before.Gold)throw new InvalidDataException("Insufficient gold");
                    if(dungeonRoom is not null && (character.Level<Template(offer.TemplateId).MinimumLevel
                        || (Template(offer.TemplateId).UsableJobs&(1<<character.Job))==0))
                        throw new InvalidDataException("Dungeon product does not permit selected character");
                    LocalAssetGrant npcGrant;
                    if(offer.TemplateId is 490016725 or 490016727)
                    {
                        var product=Template(offer.TemplateId);
                        long expiry=new DateTimeOffset(2030,11,30,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
                        if(dungeonRoom is not null||buy.Npc!=2||buy.Shop!=15||offer.UnitPrice!=1||offer.Equipment||offer.Materials.IsDefault||!offer.Materials.IsEmpty
                            ||product.Kind!=LocalItemKind.Stackable||!product.PvfGiftItem||product.ResourceExpiration!=expiry
                            ||product.RelativeLifetimeSeconds!=0||product.DailyDeletion||product.WeeklyDeletionDay is not null)
                            throw new InvalidDataException("DPL lifetime purchase requires its exact Seria product and acquisition policy");
                        npcGrant=LocalGiftBoxRules.Grant(product,count,clock?.Invoke()??DateTimeOffset.UtcNow);
                    }
                    else npcGrant=Grant(offer.TemplateId,count);
                    next=LocalAssetMutations.PlanChange(account,before,PurchaseMaterials(before,offer,count),[npcGrant],new(Gold:-debit));status=LocalCommerceStatus.Bought;break;
                case LocalCashBuyCommand cash:
                    var purchaseTime=clock?.Invoke()??DateTimeOffset.UtcNow;
                    var cashLines=cash.Lines;
                    var ordinaryLines=cashLines.Where(row=>row.Ordinary).ToImmutableArray();
                    var cashOffers=ordinaryLines.Select(row=>catalog.ResolveCash(character,row.Commodity)).ToImmutableArray();
                    if(cashOffers.Where((offer,i)=>offer.Commodity!=ordinaryLines[i].Commodity || offer.Count==0
                        ||!offer.NativeFreePointOnly&&(offer.Cera==0&&offer.Gold==0||offer.Cera!=0&&offer.Gold!=0)).Any())
                        throw new InvalidDataException("Cash catalog offer differs from requested cart identity or quantity");
                    foreach(var paymentOffer in cashOffers)LocalCashPaymentRules.RequireOffer(paymentOffer);
                    if(cashLines.Any(row=>!row.Ordinary&&(row.CouponTemplate!=0||row.CouponSlot!=0)))
                        throw new InvalidDataException("Avatar coupon purchase requires its own verified product qualification");
                    var couponDebits=LocalCashCouponRules.Debits(account,before,ordinaryLines,cashOffers,purchaseTime);
                    foreach(var cashOffer in cashOffers)LocalCashOwnedItems.RequirePurchase(before,cashOffer);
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
                        var line=ordinaryLines[i];var nameTagOffer=cashOffers[i];
                        if(line.PurchaseModel!=255 || nameTagOffer.TemplateId!=nameTag.Template.TemplateId || nameTagOffer.Commodity!=nameTag.Commodity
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
                    long cashDebit=0,goldDebit=0,coinCredit=0;var cashGrants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
                    var petGrants=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();
                    var purchases=before.CashPurchases;
                    var characterPurchases=character.Gameplay.CharacterCashPurchases;
                    foreach(var cashOffer in cashOffers)
                    {
                        cashDebit=checked(cashDebit+cashOffer.Cera);
                        goldDebit=checked(goldDebit+cashOffer.Gold);
                        if(cashOffer.CharacterRestriction!=0)
                        {
                            if(cashOffer.AccountRestriction!=0 || cashOffer.AccountLimit!=0
                                || cashOffer.CharacterRestriction>int.MaxValue || cashOffer.CharacterDailyLimit is 0 or >byte.MaxValue
                                || characterPurchases is null || characterPurchases.Count>4096
                                || characterPurchases.Any(row=>row.Key is 0 or >int.MaxValue || row.Value is null
                                    || row.Value.PeriodStart<=0 || row.Value.Count>byte.MaxValue))
                                throw new InvalidDataException("Cash character restriction or saved counter is invalid");
                            if(cashOffer.CharacterPeriod is not (LocalCashPurchasePeriod.Daily or LocalCashPurchasePeriod.Lifetime))
                                throw new InvalidDataException("Character cash purchase period is unsupported");
                            var previous=characterPurchases.GetValueOrDefault(cashOffer.CharacterRestriction);
                            var characterWindow=LocalCashPurchaseLimits.Resolve(cashOffer.CharacterPeriod,purchaseTime,previous);
                            if(characterWindow.Future)
                                throw new InvalidDataException("Character cash purchase period cannot move backwards");
                            uint bought=checked(characterWindow.Used+1);
                            if(bought>cashOffer.CharacterDailyLimit)
                                throw new InvalidDataException("Character daily cash purchase limit is reached");
                            if(!characterPurchases.ContainsKey(cashOffer.CharacterRestriction) && characterPurchases.Count>=4096)
                                throw new InvalidDataException("Character cash restriction state capacity is full");
                            characterPurchases=characterPurchases.SetItem(cashOffer.CharacterRestriction,new(characterWindow.Start,bought));
                        }
                        else if(cashOffer.CharacterDailyLimit!=0)
                            throw new InvalidDataException("Character cash limit has no restriction identity");
                        if(cashOffer.AccountRestriction!=0)
                        {
                            if(cashOffer.AccountRestriction>int.MaxValue || cashOffer.AccountLimit is 0 or >byte.MaxValue
                                ||cashOffer.AccountPeriod is not (LocalCashPurchasePeriod.Weekly or LocalCashPurchasePeriod.Monthly))
                                throw new InvalidDataException("Cash account restriction definition is invalid");
                            var previousPurchase=purchases.GetValueOrDefault(cashOffer.AccountRestriction);
                            var window=LocalCashPurchaseLimits.Resolve(cashOffer.AccountPeriod,purchaseTime,previousPurchase);
                            if(window.Future)throw new InvalidDataException("Cash purchase period cannot move backwards");
                            uint bought=checked(window.Used+1);
                            if(cashOffer.AccountLimit==0 || bought>cashOffer.AccountLimit)
                                throw new InvalidDataException("Account cash purchase limit is reached");
                            purchases=purchases.SetItem(cashOffer.AccountRestriction,new(window.Start,bought));
                        }
                        if(cashOffer.NameTag is not null)continue;
                        if(cashOffer.RevivalCoins)
                        {
                            if(cashOffer.TemplateId!=1 || cashOffer.TargetBagExpansion!=0)
                                throw new InvalidDataException("Revival coin offer has an invalid delivery target");
                            coinCredit=checked(coinCredit+cashOffer.Count);continue;
                        }
                        if(cashOffer.PetTemplate is {} pet)
                        {
                            if(cashOffer.Count!=1 || pet.TemplateId!=cashOffer.TemplateId || pet.Kind!=LocalSpecialItemKind.Pet
                                || !LocalSpecialAssetsRules.ValidTemplate(pet) || character.Level<pet.MinimumLevel || (pet.UsableJobs&(1<<character.Job))==0)
                                throw new InvalidDataException("Cash pet egg product does not permit selected character");
                            var core=new byte[153];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),pet.TemplateId);
                            petGrants.Add(new(pet,new(0,0),core.ToImmutableArray(),Pet:new(Guid.Empty,0,"",1,0,100,0,0,0,0,0)));
                            continue;
                        }
                        var cashTemplate=Template(cashOffer.TemplateId);
                        if(cashOffer.NativeFreePointOnly&&(!cashTemplate.PvfGiftItem||cashTemplate.CashPackage))
                            throw new InvalidDataException("Free point-only cash product requires a complete ordinary source");
                        if(cashTemplate.Kind!=LocalItemKind.Stackable || character.Level<cashTemplate.MinimumLevel || (cashTemplate.UsableJobs&(1<<character.Job))==0)
                            throw new InvalidDataException("Cash recovery product does not permit selected character");
                        if(cashTemplate.CashPackage)
                        {
                            long expiry=cashTemplate.ResourceExpiration??throw new InvalidDataException("Cash package expiry is absent");
                            if(expiry<=purchaseTime.ToUnixTimeSeconds())throw new InvalidDataException("Cash package has expired");
                            var raw=new byte[119];System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)expiry));
                            cashGrants.Add(new(cashTemplate,cashOffer.Count,new(0,0,ExpiresAt:expiry),raw.ToImmutableArray()));
                        }
                        else if(cashTemplate.PvfGiftItem)cashGrants.Add(LocalGiftBoxRules.Grant(cashTemplate,cashOffer.Count,purchaseTime));
                        else cashGrants.Add(Grant(cashOffer.TemplateId,cashOffer.Count));
                        if(cashOffer.BonusItems.IsDefault || cashOffer.BonusItems.Length>255 || cashOffer.BonusItems.Any(bonus=>bonus.Count==0))
                            throw new InvalidDataException("Cash product bonus list is unavailable");
                        foreach(var bonus in cashOffer.BonusItems)cashGrants.Add(Grant(bonus.TemplateId,bonus.Count));
                    }
                    var avatarOffers=cashLines.Where(row=>!row.Ordinary).Select(row=>
                        (avatars??throw new InvalidDataException("Cash avatar delivery is unavailable"))
                        .Resolve(character,row.Commodity,row.AvatarFlag,row.AbilityId,row.PurchaseModel)).ToImmutableArray();
                    foreach(var avatarOffer in avatarOffers){LocalCashAvatarRules.RequireOffer(avatarOffer);cashDebit=checked(cashDebit+avatarOffer.Cera);}
                    if(before.Cera<cashDebit)return Failure(LocalCommerceStatus.Rejected,"Insufficient CERA for complete cart",11);
                    if(before.Gold<goldDebit)return Failure(LocalCommerceStatus.Rejected,"Insufficient gold for complete cart",20);
                    if(!avatarOffers.IsEmpty)nextCharacter=character with {Gameplay=LocalCashAvatarRules.Append(character.Gameplay,avatarOffers,purchaseTime)};
                    var nameTags=cashOffers.Where(offer=>offer.NameTag is not null).Select(offer=>offer.NameTag!).ToImmutableArray();
                    if(!nameTags.IsEmpty)nextCharacter=nextCharacter with {Gameplay=LocalCashNameTagRules.Append(nextCharacter.Gameplay,nameTags,purchaseTime)};
                    if(petGrants.Count!=0)
                    {
                        nextCharacter=nextCharacter with {Gameplay=LocalSpecialAssetsRules.PlanGrant(nextCharacter.Gameplay,petGrants.ToImmutable())};
                        refreshPets=true;
                    }
                    nextCharacter=nextCharacter with {Gameplay=nextCharacter.Gameplay with {CharacterCashPurchases=characterPurchases}};
                    next=LocalAssetMutations.PlanChange(account,before,couponDebits,cashGrants.ToImmutable(),new(Gold:-goldDebit,Coin:coinCredit,Cera:-cashDebit),nextCharacter:nextCharacter)
                        with {CashPurchases=purchases};
                    if(next.Cera==before.Cera&&!LocalItemRules.SameCashPurchases(before,next))
                        freePurchase=new(cashLines,purchaseTime);
                    status=LocalCommerceStatus.CashBought;break;
                case LocalSellCommand sale:
                    if(dungeonRoom is null)catalog.RequireSale(character,sale.Npc,sale.Shop);
                    if(sale.Rows.IsDefault || sale.Rows.Length is <1 or >255 || sale.Rows.Select(r=>(r.List,r.Slot)).Distinct().Count()!=sale.Rows.Length)throw new InvalidDataException("Sale sources invalid or repeated");
                    var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();long credit=0;
                    foreach(var line in sale.Rows)
                    {
                        if(line.List!=0 || line.Count==0)throw new InvalidDataException("Sale requires ordinary inventory");
                        var row=LocalItemRules.All(before).SingleOrDefault(a=>a.Location==0 && a.Slot==line.Slot)??throw new InvalidDataException("Sale source is absent");
                        if(line.Count>row.Count || row.Template.Kind!=LocalItemKind.Stackable && line.Count!=1)throw new InvalidDataException("Sale amount exceeds source quantity");
                        credit=checked(credit+(long)catalog.SalePrice(row.Template.TemplateId)*line.Count);debits.Add(new(row.InstanceId,line.Count,row));
                    }
                    next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new(Gold:credit));status=LocalCommerceStatus.Sold;break;
                case LocalDisassembleCommand dis:
                    catalog.RequireDisassembly(character,dis.Npc);
                    if(dis.List!=0 || dis.Tool!=ushort.MaxValue || dis.Slots.IsDefault || dis.Slots.Length is <1 or >56 || dis.Slots.Distinct().Count()!=dis.Slots.Length)
                        throw new InvalidDataException("Unsupported NPC disassembly list/tool/source");
                    var consumes=ImmutableArray.CreateBuilder<LocalAssetDebit>();var rewards=new Dictionary<uint,uint>();
                    foreach(ushort slot in dis.Slots)
                    {
                        var row=LocalItemRules.All(before).SingleOrDefault(a=>a.Location==0 && a.Slot==slot)??throw new InvalidDataException("Disassembly source is absent");
                        if(slot is <9 or >64 || row.Count!=1 || row.Template.Kind==LocalItemKind.Stackable || row.Attributes.Reinforcement!=0 || row.Attributes.Forge!=0
                            || row.Attributes.AmplificationType!=0 || row.Attributes.AmplificationValue!=0 || row.Raw119[10]!=0 || row.Raw119[19]!=0 || row.Raw119[20]!=0 || row.Raw119[21]!=0 || row.Raw119[0x57]!=0)
                            throw new InvalidDataException("Disassembly requires ordinary unmodified equipment");
                        consumes.Add(new(row.InstanceId,1,row));foreach(var reward in catalog.DisassemblyRewards(row.Template.TemplateId))rewards[reward.Key]=checked(rewards.GetValueOrDefault(reward.Key)+reward.Value);
                    }
                    if(rewards.Count==0 || rewards.Keys.Any(id=>Template(id).Kind!=LocalItemKind.Stackable))throw new InvalidDataException("Disassembly reward pool is invalid");
                    next=LocalAssetMutations.PlanChange(account,before,consumes.ToImmutable(),rewards.Select(r=>Grant(r.Key,r.Value)).ToImmutableArray(),new());status=LocalCommerceStatus.Disassembled;break;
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
            if(LocalItemRules.SameAssets(before,next) && LocalItemRules.SameProfile(character.Gameplay,nextCharacter.Gameplay))
                return new("LocalCommerce",new LocalCommerceOutcome(status,account,before,Claims:claims,MailId:mailId));
            var write=freePurchase is not null
                ?await store.PrepareFreeCashPurchaseAsync(account,before,nextCharacter,next,freePurchase,catalog,templates,token)
                :commerce is LocalEquipmentRepairCommand
                ?await store.PrepareEquipmentRepairAsync(account,before,next,catalog,token)
                :await store.PrepareGameplayChangeAsync(account,before,nextCharacter,next,token);
            try{return new("LocalCommerce",Prepared:new Prepared(write,account,before,nextCharacter,next,status,claims,mailId,
                commerce is LocalSystemMailCommand?null:request,scene,refreshPets,openedBoxTemplate,giftAttachments,giftDebits));}catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failure(LocalCommerceStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Failure(LocalCommerceStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex)
        {
            bool capacity=ex.Message.Contains("full",StringComparison.OrdinalIgnoreCase) || ex.Data.Contains(nameof(LocalAssetLimitKind));
            ushort error=commerce switch {LocalEquipmentRepairCommand=>0,LocalCashPackageOpenCommand when capacity=>22,LocalCashBuyCommand when capacity=>4,LocalCashBuyCommand=>20,_=>4};
            return Failure(LocalCommerceStatus.Rejected,ex.Message,error);
        }
        catch(OverflowException){return Failure(LocalCommerceStatus.Rejected,"Commerce quantity or wallet overflow",commerce is LocalCashBuyCommand?(ushort)20:(ushort)4);}
    }
    private static ImmutableArray<LocalAssetDebit> PurchaseMaterials(LocalAssetsSnapshot assets,LocalNpcOffer offer,uint count)
    {
        if(offer.Materials.IsDefault || offer.Materials.Length>2 || offer.Materials.Any(m=>m.TemplateId==0 || m.Count==0)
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
        public CommandEffect Success {get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot beforeAccount,LocalAssetsSnapshot before,LocalCharacter plannedCharacter,
            LocalAssetsSnapshot planned,LocalCommerceStatus status,ImmutableArray<(long Mail,long Claim)> claims,long mailId,string? request,string scene,bool refreshPets,
            uint openedBoxTemplate,ImmutableDictionary<uint,byte> giftAttachments,ImmutableArray<LocalAssetDebit> giftDebits)
        {
            _write=write;var account=write.ProposedAccount;var assets=write.ProposedAssets;
            ValidatePrepared(beforeAccount,before,plannedCharacter,planned,account,assets);
            var prior=LocalItemRules.All(before).ToDictionary(r=>r.InstanceId,r=>r.Count);
            foreach(var debit in giftDebits)prior[debit.InstanceId]=checked(prior[debit.InstanceId]-debit.Count);
            var grants=LocalItemRules.All(assets).Where(r=>r.Location==0 && r.Count>prior.GetValueOrDefault(r.InstanceId))
                .Select(r=>new LocalAssetGrantResult(r.InstanceId,r.Template.TemplateId,r.Location,r.Slot,r.Count-prior.GetValueOrDefault(r.InstanceId))).OrderBy(r=>r.Slot).ToImmutableArray();
            var result=new LocalCommerceOutcome(status,account,assets,grants,claims,mailId,true)
                {RefreshPets=refreshPets,RefreshPersonalCargo=assets.PersonalCargoCapacity!=before.PersonalCargoCapacity,
                    RefreshAccountCargo=assets.AccountCargoCapacity!=before.AccountCargoCapacity,
                    RefreshAvatarCapacity=account.Selected!.Gameplay.SpecialAssets.AvatarExpansion!=beforeAccount.Selected!.Gameplay.SpecialAssets.AvatarExpansion,
                    RefreshNameTag=account.Selected!.Gameplay.NameTag!=beforeAccount.Selected!.Gameplay.NameTag,
                    OpenedBoxTemplate=openedBoxTemplate,GiftRewardAttachTypes=giftAttachments,
                    GiftCoins=openedBoxTemplate!=0?checked((uint)Math.Max(0,assets.Coin-before.Coin)):0,
                    GiftGold=openedBoxTemplate!=0?checked((uint)Math.Max(0,assets.Gold-before.Gold)):0,
                    GiftSpecialGrants=openedBoxTemplate==0?[]:account.Selected!.Gameplay.SpecialAssets.Items
                        .Where(row=>!beforeAccount.Selected!.Gameplay.SpecialAssets.Items.Any(old=>old.InstanceId==row.InstanceId))
                        .OrderBy(row=>row.Location).ThenBy(row=>row.Slot).ToImmutableArray()};
            var replay=request is null?null:new LocalCommerceReplay(request,assets.Revision,assets.AccountRevision,result){Scene=scene};
            Success=new("LocalCommerce",result with {Replay=replay});_failure=new("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.PersistenceFailure,beforeAccount,before,Reason:"Commit"));
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
    public static void ValidatePrepared(LocalAccountSnapshot beforeAccount,LocalAssetsSnapshot before,LocalCharacter plannedCharacter,
        LocalAssetsSnapshot planned,LocalAccountSnapshot actualAccount,LocalAssetsSnapshot actual)
    {
        if(!LocalAssetsRules.MatchesMaterialization(before,planned,actual))
            throw new InvalidDataException("Prepared commerce wallets, capacity, receipts or revision differ from plan");
        var actualRows=LocalItemRules.All(actual);var plannedRows=LocalItemRules.All(planned);var priorIds=LocalItemRules.All(before).Concat(beforeAccount.Selected!.Gameplay.ReservedAssets()).Select(r=>r.InstanceId).ToHashSet();
        if(actualRows.Length!=plannedRows.Length || actualRows.Any(r=>r.InstanceId==Guid.Empty) || actualRows.Select(r=>r.InstanceId).Distinct().Count()!=actualRows.Length)
            throw new InvalidDataException("Prepared commerce identities differ from complete plan");
        foreach(var row in plannedRows)
        {
            var match=actualRows.SingleOrDefault(r=>r.Location==row.Location && r.Slot==row.Slot);
            if(match is null || row.InstanceId==Guid.Empty && priorIds.Contains(match.InstanceId) || !LocalItemRules.Same(row with {InstanceId=match.InstanceId},match)
                || row.InstanceId!=Guid.Empty && row.InstanceId!=match.InstanceId)throw new InvalidDataException("Prepared commerce asset core/detail differs from plan");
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
}
