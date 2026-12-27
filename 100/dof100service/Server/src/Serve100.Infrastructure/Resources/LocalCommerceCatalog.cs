using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Preheated PVF shop/NPC edges and ordinary recovery products. No handler interprets resource tokens.</summary>
public sealed partial class LocalCommerceCatalog : ILocalCommerceCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly Dictionary<(uint Npc,uint Shop,byte Job,uint Item),LocalNpcOffer> _npc=[];
    private readonly HashSet<(uint Npc,uint Shop)> _dungeonShops=[];
    private readonly Dictionary<(uint Npc,uint Shop,byte Job,uint Item),LocalNpcOffer> _dungeonNpc=[];
    private readonly Dictionary<uint,LocalNpcOffer> _emergencyCubes=[];
    private readonly Dictionary<uint,LocalCashOffer> _cash=[];
    private readonly Dictionary<uint,uint> _sale=[];
    private readonly Dictionary<uint,LocalDisassemblyRecipe> _disassembly=[];
    // Includes templates with no usable result. IDs come from this catalog's fixed PVF indices.
    private readonly HashSet<uint> _preheatedItems=[];
    private sealed record CommerceItemPreheat(uint? SalePrice,LocalDisassemblyRecipe? Disassembly,LocalEquipmentRepairDefinition? Repair);
    // Late GM mail and drops share one bounded lookup per PVF identity. Never
    // add these items to merchant stock or change the startup dictionaries.
    private readonly ResourceReadCache<uint,CommerceItemPreheat> _lateItems=new(2048,2048,1,static _=>1);
    private bool _prepared;
    public LocalAccountCargoDefinition? AccountCargo {get;private set;}
    public LocalBattlePassDefinition? BattlePass {get;private set;}
    public LocalBattlePassSchedule BattlePassSchedule {get;init;}=LocalBattlePassSchedule.Disabled;
    public ImmutableArray<LocalItemTemplate> BattlePassRewardTemplates {get;private set;}=[];
    private LocalPetCareCatalog? _petCare;
    public LocalPetCareCatalog PetCare=>_petCare??=new(_resources);
    private LocalPetRenameCatalog? _petRenames;
    public LocalPetRenameCatalog PetRenames=>_petRenames??=new(_resources);
    public int PreparePetRenames(IEnumerable<uint> existing)=>PetRenames.Prepare(_cash.Values.Where(o=>o.PetTemplate is not null).Select(o=>o.TemplateId).Concat(GiftTemplateIds).Concat(existing));
    private LocalPetHatchCatalog? _petHatches;
    public LocalPetHatchCatalog PetHatches=>_petHatches??=new(_resources);
    public int PreparePetHatches(IEnumerable<uint> existing)=>PetHatches.Prepare(_cash.Values.Where(o=>o.PetTemplate is not null).Select(o=>o.TemplateId)
        .Concat(GiftTemplateIds)
        .Concat(BattlePassRewardTemplates.Select(t=>t.TemplateId)).Concat(GiftSpecialTemplateIds).Concat(existing));
    private LocalPvfAvatarAbilityChangeCatalog? _avatarAbilityChanges;
    public LocalPvfAvatarAbilityChangeCatalog AvatarAbilityChanges=>_avatarAbilityChanges??=new(_resources);
    public void PrepareAvatarAbilityChanges(IEnumerable<uint> roots,LocalPvfItemTemplates? items=null)
    {AvatarAbilityChanges.Prepare(roots);items?.RegisterGiftTemplates(AvatarAbilityChanges.SourceTemplates);}
    private LocalAvatarDyeCatalog? _avatarDyes;
    public LocalAvatarDyeCatalog AvatarDyes=>_avatarDyes??=new(_resources);
    public void PrepareDyes(IEnumerable<uint> roots,LocalPvfItemTemplates? items=null)
    {AvatarDyes.Prepare(roots.Concat(GiftSpecialTemplateIds));items?.RegisterGiftTemplates(AvatarDyes.SourceTemplates);}
    private ImmutableDictionary<uint,LocalCashPackageOffer> _packages=ImmutableDictionary<uint,LocalCashPackageOffer>.Empty;
    public IReadOnlyDictionary<uint,uint> CashPurchaseLimits {get;private set;}=ImmutableDictionary<uint,uint>.Empty;
    public IReadOnlySet<uint> AccountPurchaseCodes {get;private set;}=ImmutableHashSet<uint>.Empty;
    public IReadOnlyDictionary<uint,LocalCashPurchasePolicy> CashPurchasePolicies {get;private set;}=ImmutableDictionary<uint,LocalCashPurchasePolicy>.Empty;
    public IReadOnlyDictionary<uint,uint> CharacterCashPurchaseLimits {get;private set;}=ImmutableDictionary<uint,uint>.Empty;
    public IReadOnlyDictionary<uint,LocalCashPurchasePolicy> CharacterCashPurchasePolicies {get;private set;}=ImmutableDictionary<uint,LocalCashPurchasePolicy>.Empty;
    public ImmutableArray<uint> TemplateIds=>_npc.Values.Concat(_dungeonNpc.Values).Concat(_emergencyCubes.Values).SelectMany(o=>o.Materials.Select(m=>m.TemplateId).Append(o.TemplateId)).Concat(_cash.Values.Where(o=>o.TargetBagExpansion==0 && o.TargetPersonalCargoCapacity==0 && o.TargetAccountCargoCapacity==0 && o.TargetAvatarExpansion==0 && o.NameTag is null && !o.RevivalCoins && o.PetTemplate is null && o.Premium is null && o.BattlePass is null && o.SkillStyle is null).Select(o=>o.TemplateId))
        .Concat(_packages.Values.SelectMany(package=>package.Contents.Select(r=>r.Template.TemplateId)))
        .Concat(SeriaExchange is {} seria?new[]{seria.Product.TemplateId,seria.Material.TemplateId}:Array.Empty<uint>())
        .Concat(GiftTemplateIds)
        .Concat(_cash.Values.SelectMany(offer=>offer.BonusItems.Select(bonus=>bonus.TemplateId)))
        .Concat(_disassembly.Values.SelectMany(r=>r.Additional.Append(r.Cube).Append(r.Expanded).Where(id=>id!=0))).Distinct().ToImmutableArray();
    private readonly Lazy<LocalEpicPieceCatalog>? _epicPieces;
    public LocalCommerceCatalog(PvfResourceProvider resources)
    {
        _resources=new(resources);
        _epicPieces=new(()=>new(resources));
    }
    public (uint Piece,uint Count)? DisassemblyPieces(uint template,Random random)=>_epicPieces?.Value.Roll(template,random);
    public static LocalCommerceCatalog Parse(IReadOnlyDictionary<string,string> texts,IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices)
        =>new(new CommerceResourceTexts(texts,indices));
    private LocalCommerceCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public int Prepare()
    {
        if(_prepared)return _npc.Count+_dungeonNpc.Count+_cash.Count;
        var supported=new HashSet<uint>();
        PrepareTownMerchants(supported);
        PrepareOculusMerchants(supported);
        PrepareEmergencyCubes(supported);
        PrepareQuickRepair();
        // Only the matched native clear-visible Delilah role is admitted.
        // Placement remains a fact of the current parsed dungeon room.
        if(_resources.TryResolve("npc",1000) is {} delilahPath)
        {
            string npcScript=_resources.Text(delilahPath);
            var roles=Regex.Matches(CommerceResourceTexts.Block(npcScript,"role"),@"`\[simple shop\]`\s+(\d+)",RegexOptions.IgnoreCase);
            if(CommerceResourceTexts.Section(npcScript,"visible on dungeon clear").Trim()=="1")
                foreach(Match role in roles)
                {
                    uint shop=uint.Parse(role.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
                    if(shop!=1000)continue;
                    string script=_resources.Text(_resources.Resolve("itemshop",shop));
                    if(CommerceResourceTexts.Section(script,"NPC").Trim()!="1000")continue;
                    // Validate the closed shop grammar even when no product is supported.
                    try{LocalPvfNpcShopCatalog.ParseProducts(script,0);}catch(InvalidDataException){continue;}
                    _dungeonShops.Add((1000,shop));
                    var purchases=new Dictionary<uint,LocalNpcOffer?>();
                    var purchaseTemplates=new Dictionary<(uint Item,bool Product),LocalItemTemplate>();
                    for(byte job=0;job<16;job++)
                        foreach(long id in LocalPvfNpcShopCatalog.ParseProducts(script,job))
                        {
                            try
                            {
                                uint item=(uint)id;
                                if(!purchases.TryGetValue(item,out var offer))
                                {
                                    try
                                    {
                                        bool equipment=_resources.TryResolve("equipment",id) is {};
                                        string definition=_resources.Text(_resources.Resolve(equipment?"equipment":"stackable",id));
                                        offer=LocalPvfNpcShopCatalog.DungeonOffer(item,definition,equipment);
                                        if(offer.Materials.Length==0)offer=UpgradeNpcPurchase(offer,purchaseTemplates);
                                    }
                                    catch(InvalidDataException){offer=ReadNpcPurchase(item,purchaseTemplates);}
                                    purchases.Add(item,offer);
                                }
                                if(offer is null)continue;
                                foreach(var material in offer.Materials)
                                    if(_resources.TryResolve("equipment",material.TemplateId) is not null || _resources.TryResolve("stackable",material.TemplateId) is null)
                                        throw new InvalidDataException("Dungeon shop purchase material is not stackable");
                                _dungeonNpc[(1000,shop,job,(uint)id)]=offer;supported.Add((uint)id);
                                foreach(var material in offer.Materials)supported.Add(material.TemplateId);
                            }
                            catch(InvalidDataException ex)
                            {
                                if(!purchases.ContainsKey((uint)id))
                                {
                                    purchases.Add((uint)id,null);
                                    _npcProductGaps.Add(new(1000,shop,(uint)id,_resources.Resolve("itemshop",shop),ex.Message));
                                }
                            }
                        }
                }
        }
        var cashCatalog=new LocalPvfCashShopCatalog(_resources);
        foreach(uint commodity in cashCatalog.Commodities)
        {
            var character=new LocalCharacter(1,0,"catalog",0,255,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
            try{var offer=cashCatalog.Resolve(character,commodity);_cash.Add(commodity,new(commodity,(uint)offer.Item,(uint)offer.Count,(uint)offer.Cera));supported.Add((uint)offer.Item);}
            catch(InvalidDataException){ }
        }
        foreach(var offer in cashCatalog.Coins())_cash.Add(offer.Commodity,offer);
        foreach(var offer in cashCatalog.PetEggs())_cash.Add(offer.Commodity,offer);
        foreach(var offer in LocalPremiumCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        foreach(var offer in LocalCharacterSlotCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        foreach(var offer in LocalSkillStyleCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        var pass=LocalBattlePassCatalog.Prepare(_resources,BattlePassSchedule);BattlePass=pass.Definition;
        foreach(var offer in pass.Offers)_cash.Add(offer.Commodity,offer);
        var passTemplates=ImmutableArray.CreateBuilder<LocalItemTemplate>();
        foreach(uint id in (BattlePass?.Rewards.Values.SelectMany(r=>r).Select(r=>r.Template)??[])
            .Concat(BattlePass?.MaximumBonus is {} bonus?[bonus.Template]:Array.Empty<uint>()).Distinct())
        {
            string? rewardPath=_resources.TryResolve("equipment",id);bool equipment=rewardPath is not null;
            rewardPath??=_resources.TryResolve("stackable",id);
            if(rewardPath is null)continue;
            try{passTemplates.Add(LocalPvfGiftItemTemplates.Parse(id,equipment,_resources.Text(rewardPath),_resources.Hash(rewardPath),battlePassSource:true));}
            catch(InvalidDataException){/* An unsupported reward retains its explicit rejection at claim time. */}
        }
        BattlePassRewardTemplates=passTemplates.ToImmutable();
        foreach(var offer in LocalPvfCashPackageCatalog.Prepare(_resources)){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        _packages=LocalPvfCashPackageUse.Prepare(_resources).ToImmutableDictionary(package=>package.Template.TemplateId);
        foreach(var offer in LocalPvfCashDisguiseCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        foreach(var offer in LocalPvfCashMaterialCatalog.Prepare(_resources)){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfInventoryExpansionCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        foreach(var offer in LocalCashCargoCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        foreach(var offer in LocalCashAccountCargoCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        if(_cash.Values.Any(o=>o.TargetAccountCargoCapacity!=0))AccountCargo=LocalAccountCargoUpgradeCatalog.Parse(_resources.Text("etc/accountcargo.etc"));
        foreach(var offer in LocalCashAvatarCapacityCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        var nameTags=new LocalCashNameTagCatalog(_resources);nameTags.Prepare();
        foreach(var offer in nameTags.Offers)_cash.Add(offer.Commodity,new(offer.Commodity,offer.Template.TemplateId,1,offer.Cera){NameTag=offer});
        _giftBoxes??=new(_resources);
        if(LocalPremiumCatalog.PrepareKing(_resources,_giftBoxes) is {} king){_cash.Add(king.Commodity,king);supported.Add(king.TemplateId);}
        foreach(var offer in LocalPvfCashGiftCatalog.Prepare(_resources,_giftBoxes)){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashFatigueCatalog.Prepare(_resources,_giftBoxes)){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalAvatarDyeCatalog.PrepareCash(_resources,_giftBoxes)){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashOrdinaryCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet())){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashCommunityMaterialCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet())){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashMonthlyCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet())){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashGoldCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet())){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashFreeWeeklyCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet())){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashCouponCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet()))
        {
            _cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);
            foreach(var coupon in offer.RequiredCouponTemplates)supported.Add(coupon.TemplateId);
        }
        LocalPvfCashPackageCatalog.BindAutumnGifts(_resources,_giftBoxes,_cash);
        var limits=ImmutableDictionary.CreateBuilder<uint,uint>();
        foreach(var offer in LocalPvfCashOwlCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet()))
        {_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        var policies=ImmutableDictionary.CreateBuilder<uint,LocalCashPurchasePolicy>();
        var purchaseCodes=_cash.Values.Where(o=>o.AccountRestriction!=0&&o.AccountPeriod==LocalCashPurchasePeriod.Lifetime).ToArray();
        if(purchaseCodes.Any(o=>o.AccountRestriction>int.MaxValue||o.AccountLimit!=1||o.CharacterRestriction!=0))
            throw new InvalidDataException("Account-once cash buy code is invalid");
        AccountPurchaseCodes=purchaseCodes.Select(o=>o.AccountRestriction).ToImmutableHashSet();
        // Existing schema9 records retain their already proven account-week interpretation.
        limits.Add(310,1);
        policies.Add(310,new(1,LocalCashPurchasePeriod.Weekly));
        foreach(var offer in _cash.Values.Where(offer=>offer.AccountRestriction!=0&&offer.AccountPeriod!=LocalCashPurchasePeriod.Lifetime))
        {
            if(offer.AccountRestriction>int.MaxValue || offer.AccountLimit is 0 or >byte.MaxValue
                || offer.AccountPeriod is not (LocalCashPurchasePeriod.Weekly or LocalCashPurchasePeriod.Monthly)||AccountPurchaseCodes.Contains(offer.AccountRestriction)
                || limits.TryGetValue(offer.AccountRestriction,out uint known) && known!=offer.AccountLimit
                || policies.TryGetValue(offer.AccountRestriction,out var policy) && policy.Period!=offer.AccountPeriod)
                throw new InvalidDataException("Cash restriction identity has incompatible account limits");
            limits[offer.AccountRestriction]=offer.AccountLimit;
            policies[offer.AccountRestriction]=new(offer.AccountLimit,offer.AccountPeriod);
        }
        // 积分商城与点券商城共用限制编号，客户端按同一张 N851 显示剩余次数。
        if(_resources.OptionalText("etc/mileageshop_chn.etc") is {} mileage)
            foreach(var row in CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(mileage,"buy restrict item")).Chunk(5))
                if(row is [>0,>0,1 or 101 or 102,>0 and <=byte.MaxValue,1]&&!AccountPurchaseCodes.Contains((uint)row[0])&&limits.TryAdd((uint)row[0],(uint)row[3]))
                    policies.Add((uint)row[0],new((uint)row[3],(LocalCashPurchasePeriod)row[2]));
        if(AccountPurchaseCodes.Overlaps(limits.Keys))throw new InvalidDataException("Cash buy code collides with a periodic restriction");
        CashPurchaseLimits=limits.ToImmutable();
        CashPurchasePolicies=policies.ToImmutable();
        var characterLimits=ImmutableDictionary.CreateBuilder<uint,uint>();
        var characterPolicies=ImmutableDictionary.CreateBuilder<uint,LocalCashPurchasePolicy>();
        foreach(var offer in _cash.Values.Where(offer=>offer.CharacterRestriction!=0))
        {
            if(offer.CharacterRestriction>int.MaxValue || offer.CharacterDailyLimit is 0 or >byte.MaxValue
                || offer.AccountRestriction!=0 || limits.ContainsKey(offer.CharacterRestriction)||AccountPurchaseCodes.Contains(offer.CharacterRestriction)
                || offer.CharacterPeriod is not (LocalCashPurchasePeriod.Daily or LocalCashPurchasePeriod.Lifetime)
                || characterPolicies.TryGetValue(offer.CharacterRestriction,out var knownPolicy)&&knownPolicy.Period!=offer.CharacterPeriod
                || characterLimits.TryGetValue(offer.CharacterRestriction,out uint known) && known!=offer.CharacterDailyLimit)
                throw new InvalidDataException("Cash restriction identity has incompatible character limits");
            characterLimits[offer.CharacterRestriction]=offer.CharacterDailyLimit;
            characterPolicies[offer.CharacterRestriction]=new(offer.CharacterDailyLimit,offer.CharacterPeriod);
        }
        CharacterCashPurchaseLimits=characterLimits.ToImmutable();
        CharacterCashPurchasePolicies=characterPolicies.ToImmutable();
        _resources.Text("etc/disjoint.etc");
        foreach(uint id in supported)PreheatItem(id);
        // Gold coins can arrive in a GM mail after login without ever being stocked by a merchant.
        // Resolve their resale value at startup, with the same sale restrictions as other materials.
        if(_resources.TryResolve("stackable",3340) is {} coin&&coin.EndsWith("material/gold_coin.stk",StringComparison.OrdinalIgnoreCase))
            PreheatItem(3340);
        _prepared=true;return _npc.Count+_dungeonNpc.Count+_cash.Count;
    }
    // 商品取自商店 280，单价取自客户端显示价格所用的同一张表；两处都有的才出售。
    private void PrepareEmergencyCubes(HashSet<uint> supported)
    {
        if(_resources.TryResolve("itemshop",LocalEmergencyCubeRules.Shop) is not {} path
            ||_resources.OptionalText("etc/serverparameter_chn.etc") is not {} parameters)return;
        var prices=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(parameters,"emergency consumable shop")).Chunk(2)
            .ToDictionary(row=>checked((uint)row[0]),row=>checked((uint)row[1]));
        foreach(double id in CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(_resources.Text(path),"item list")))
            if(prices.TryGetValue(checked((uint)id),out uint price)&&price>0)
            {_emergencyCubes.Add((uint)id,new((uint)id,price,false));supported.Add((uint)id);}
    }
    public LocalNpcOffer ResolveEmergencyCube(uint template)
    {Ready();return _emergencyCubes.GetValueOrDefault(template)??throw new InvalidDataException("Emergency cube shop does not sell this product");}
    // Explicit startup preload also covers already saved ordinary instances and reward inputs.
    public void PreheatItem(uint id)
    {
        if(_preheatedItems.Contains(id))return;
        var item=_resources.Cached("commerce-item-sale-price-v2",id.ToString(CultureInfo.InvariantCulture),()=>ParseItemPreheat(id));
        if(item.SalePrice is {} price)_sale.Add(id,price);
        if(item.Disassembly is {} recipe)_disassembly.Add(id,recipe);
        if(item.Repair is {} repair)_repairItems.Add(id,repair);
        _preheatedItems.Add(id);
    }
    private CommerceItemPreheat? LateItem(uint id)
    {
        if(_preheatedItems.Contains(id))return null;
        try{return _lateItems.Get(id,()=>ParseItemPreheat(id));}
        catch(IOException ex){throw new InvalidDataException("Commerce item resource is unavailable",ex);}
    }
    private CommerceItemPreheat ParseItemPreheat(uint id)
    {
        string? equipmentPath=_resources.TryResolve("equipment",id);
        string text=_resources.Text(equipmentPath??_resources.Resolve("stackable",id));
        if(equipmentPath is null)
        {
            var (saleRaw,banned)=CommerceResourceTexts.SaleValue(text,stackable:true);
            if(saleRaw<0 || saleRaw>uint.MaxValue || saleRaw!=Math.Truncate(saleRaw) || banned)
                return new(null,null,null);
            return new((uint)((long)saleRaw/5),null,null);
        }
        var repair=ParseEquipmentRepair(id,equipmentPath,text);
        double raw=CommerceResourceTexts.ItemValue(text,missing:0);
        if(raw<0 || raw>uint.MaxValue || raw!=Math.Truncate(raw) || CommerceResourceTexts.Number(text,"not for sale")!=0
            || CommerceResourceTexts.Number(text,"not sell")!=0 || CommerceResourceTexts.Number(text,"cannot sell")!=0)
            return new(null,null,repair);
        // 无标价的装备只扣物品，不能套用正价装备最低 1 金币的计算，也不生成分解配方。
        if(raw==0)return new(0,null,repair);
        uint price=CommerceResourceTexts.EquipmentSalePrice(raw,_resources.Text("equipment/pricetable.tbl"));
        try
        {
            var recipe=LocalDisassemblyRecipe.Parse(id,text,_resources.Text("etc/disjoint.etc"),price);
            foreach(uint reward in recipe.Additional.Append(recipe.Cube).Append(recipe.Expanded).Where(x=>x!=0))
                if(_resources.TryResolve("equipment",reward)!=null || _resources.TryResolve("stackable",reward)==null)
                    throw new InvalidDataException("Disassembly reward is not stackable");
            return new(price,recipe,repair);
        }
        catch(InvalidDataException){return new(price,null,repair);}
    }
    private void Ready(){if(!_prepared)throw new InvalidOperationException("Commerce catalog must be prepared before accepting requests");}
    public void RequireNpc(LocalCharacter character,uint npc)
    {
        Ready();
        if(_townScenes is null || !_townScenes.HasNpc(character,npc) || !_merchantNpcs.Contains(npc) || !_visibility!.Allows(character,npc))
            throw new InvalidDataException("NPC is absent, hidden or current area/story phase is not eligible");
    }
    public void RequireSale(LocalCharacter character,uint npc,uint shop)
    {
        Ready();
        if(LocalRaidShopRules.Contains(npc,shop))return;
        if(_townShops.TryGetValue((npc,shop),out var placements)
            && placements.Any(placed=>_townScenes!.HasNpc(character,placed)&&_visibility!.Allows(character,placed)))
            return;
        // The native shop window can carry an event/dynamic shop identity that
        // has no PVF itemshop resource (the Fate merchant sends 400001221 while
        // its role binds 400000197). Do not use this fallback for a known
        // shop owned by a different NPC or an actor with no shop role.
        if(shop is <400000000 or >=500000000 || _resources.OptionalIndex("itemshop").ContainsKey(shop)
            || _townScenes is null || !_townScenes.HasNpc(character,npc) || !_repairNpcs.Contains(npc)
            || !_visibility!.Allows(character,npc))
            throw new InvalidDataException("Shop wire NPC has no visible qualified placement in the current area/story phase");
    }
    public void RequireDisassembly(LocalCharacter character,uint npc)
    {
        RequireNpc(character,npc);
        if(!_disassemblers.Contains(npc))throw new InvalidDataException("NPC has no ordinary disassembly role");
    }
    public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)
    {
        RequireSale(character,npc,shop);
        return QualifiedPurchase(character,_npc.GetValueOrDefault((npc,shop,character.Job,template))
            ??throw new InvalidDataException("NPC/shop/job/product is unavailable or has unsupported rules"));
    }
    public Func<ushort,bool>? GuildOfficer {get;init;}
    private LocalNpcOffer QualifiedPurchase(LocalCharacter buyer,LocalNpcOffer offer)
    {
        if(offer.Purchase?.RequiresGuildOfficer==true&&GuildOfficer?.Invoke(buyer.Id)!=true)
            throw new InvalidDataException("This purchase requires the guild master or deputy");
        return offer;
    }
    public void RequireDungeonShop(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop)
    {
        Ready();
        if(string.IsNullOrWhiteSpace(dungeon.ResourceHash) || !LocalDungeonNavigation.OrderedRooms(dungeon).Contains(room)
            || !HasDungeonMerchant(dungeon,room,npc,shop))
            throw new InvalidDataException("NPC/shop has no supported binding in the declared dungeon room");
    }
    private bool HasDungeonMerchant(LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop)
    {
        // Dynamic Oculus placement only establishes the resource edge. Game
        // separately proves rescue and the current scene from committed deaths.
        // A static NPC row must never bypass this exact actual-dungeon binding.
        if(npc is 100000277 or 400001123)
            return _oculusDungeonShops.Contains((dungeon.Id,npc,shop));
        if(!_dungeonShops.Contains((npc,shop)))return false;
        if(room.NpcTemplates.Contains(npc))return true;
        // The matched client exposes Delilah after quest3170 clears map57918,
        // although that map has no static NPC row. Keep this observed exception
        // scoped to its exact quest maze and boss room; run/clear gates stay in Game.
        return npc==1000 && dungeon.Id==13 && dungeon.MazeIndex==2
            && dungeon.QuestConnections.SetEquals(new ushort[]{3170})
            && room.MapId==57918 && room.X==dungeon.BossX && room.Y==dungeon.BossY;
    }
    public LocalNpcOffer ResolveDungeonNpc(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop,uint template)
    {
        RequireDungeonShop(character,dungeon,room,npc,shop);
        return QualifiedPurchase(character,_dungeonNpc.GetValueOrDefault((npc,shop,character.Job,template))
            ??throw new InvalidDataException("Dungeon NPC product is unavailable or has unsupported pricing rules"));
    }
    public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)
    {Ready();return _cash.GetValueOrDefault(commodity)??throw new InvalidDataException("Cash recovery product is unavailable or requires a special delivery owner");}
    public LocalCashPackageOffer ResolvePackage(uint template)
    {Ready();return _packages.GetValueOrDefault(template)??throw new InvalidDataException("Cash package opening is unavailable");}
    public uint SalePrice(uint template)
    {
        Ready();
        uint basePrice=_sale.TryGetValue(template,out uint price)?price:LateItem(template)?.SalePrice
            ??throw new InvalidDataException("Sale product is unavailable or requires unsupported rules");
        return basePrice;
    }
    public uint SalePrice(uint template, ushort characterId)
    {
        uint basePrice=SalePrice(template);
        long overridden=Serve100.Game.LocalHotUpdateOverrides.SellPrice(template,characterId,basePrice);
        return overridden<0||overridden>uint.MaxValue?throw new InvalidDataException("热更新售价超出本版金币范围"):(uint)overridden;
    }
    public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)
    {
        Ready();
        var recipe=_disassembly.GetValueOrDefault(template)??LateItem(template)?.Disassembly
            ??throw new InvalidDataException("Equipment disassembly product is unavailable or has unsupported rules");
        return recipe.Roll(random);
    }
}
