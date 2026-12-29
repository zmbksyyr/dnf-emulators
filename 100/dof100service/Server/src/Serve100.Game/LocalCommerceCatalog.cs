namespace Serve100.Game;

public sealed record LocalNpcMaterialCost(uint TemplateId,uint Count);
public sealed record LocalNpcOffer(uint TemplateId,uint UnitPrice,bool Equipment)
{
    public LocalNpcPurchaseDefinition? Purchase {get;init;}
    public System.Collections.Immutable.ImmutableArray<LocalNpcMaterialCost> Materials { get; init; }=[];
}
public sealed record LocalCashBonus(uint TemplateId,uint Count);
public sealed record LocalAutumnPurchaseGifts(System.Collections.Immutable.ImmutableArray<LocalItemTemplate> Boxes,
    LocalItemTemplate Token,uint TokenCount,uint LastPurchase)
{
    // 账号累计，三档共用原价商品号，不作为客户端的限购码发送。
    public const uint Counter=106034;
}
public sealed record LocalCashOffer(uint Commodity,uint TemplateId,uint Count,uint Cera)
{
    public LocalAutumnPurchaseGifts? AutumnGifts {get;init;}
    public LocalCharacterSlotOffer? CharacterSlot {get;init;}
    public LocalSkillStyleOffer? SkillStyle {get;init;}
    public LocalBattlePassOffer? BattlePass { get; init; }
    public uint Gold { get; init; }
    public LocalPremiumOffer? Premium { get; init; }
    public bool NativeFreePointOnly { get; init; }
    public System.Collections.Immutable.ImmutableArray<LocalCashBonus> BonusItems { get; init; }=[];
    public uint OriginalCommodity { get; init; }
    public System.Collections.Immutable.ImmutableArray<LocalItemTemplate> RequiredCouponTemplates { get; init; }=[];
    public ushort TargetBagExpansion { get; init; }
    public ushort TargetPersonalCargoCapacity { get; init; }
    public ushort TargetAccountCargoCapacity { get; init; }
    public ushort TargetAvatarExpansion { get; init; }
    public LocalCashNameTagOffer? NameTag { get; init; }
    public bool RevivalCoins { get; init; }
    public LocalSpecialTemplate? PetTemplate { get; init; }
    public uint AccountRestriction { get; init; }
    public uint AccountLimit { get; init; }
    public LocalCashPurchasePeriod AccountPeriod { get; init; }=LocalCashPurchasePeriod.Weekly;
    public uint CharacterRestriction { get; init; }
    public uint CharacterDailyLimit { get; init; }
    public LocalCashPurchasePeriod CharacterPeriod { get; init; }=LocalCashPurchasePeriod.Daily;
    public System.Collections.Immutable.ImmutableArray<uint> OwnedItemExclusions { get; init; }=[];
}
public interface ILocalCommerceCatalog
{
    LocalSeriaExchangeOffer? SeriaExchange=>null;
    System.Collections.Immutable.ImmutableArray<LocalNpcOffer> DungeonPurchaseOffers(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc)
        =>throw new InvalidDataException("Dungeon purchase query is unavailable");
    System.Collections.Immutable.ImmutableArray<LocalNpcOffer> NpcPurchaseOffers(LocalCharacter character,uint npc)
        =>throw new InvalidDataException("NPC purchase query is unavailable");
    LocalDungeonRepairSource? DungeonRepairSource=>null;
    LocalAccountCargoDefinition? AccountCargo=>null;
    // Original row buy codes use N68 membership, independently of N851 period counters.
    IReadOnlySet<uint> AccountPurchaseCodes=>System.Collections.Immutable.ImmutableHashSet<uint>.Empty;
    IReadOnlyDictionary<uint,uint> CashPurchaseLimits=>System.Collections.Immutable.ImmutableDictionary<uint,uint>.Empty;
    IReadOnlyDictionary<uint,LocalCashPurchasePolicy> CashPurchasePolicies=>System.Collections.Immutable.ImmutableDictionary<uint,LocalCashPurchasePolicy>.Empty;
    IReadOnlyDictionary<uint,uint> CharacterCashPurchaseLimits=>System.Collections.Immutable.ImmutableDictionary<uint,uint>.Empty;
    IReadOnlyDictionary<uint,LocalCashPurchasePolicy> CharacterCashPurchasePolicies=>System.Collections.Immutable.ImmutableDictionary<uint,LocalCashPurchasePolicy>.Empty;
    void RequireRepair(LocalCharacter character,uint npc)=>throw new InvalidDataException("NPC equipment repair is unavailable");
    bool IsRepairTool(LocalItemTemplate template)=>false;
    /// <summary>紧急修理费率（百分数），0 表示资源里没有。</summary>
    int QuickRepairPercent=>0;
    LocalEquipmentRepairDefinition? FindRepair(uint template)=>null;
    LocalGiftBoxDefinition? FindGiftBox(uint template)=>null;
    // A single owned box/package row may be admitted after startup; catalogs that can
    // parse it override this. Pure fixtures keep the frozen snapshot behavior.
    LocalGiftBoxDefinition? EnsureGiftBox(uint template)=>FindGiftBox(template);
    LocalCashPackageOffer ResolvePackage(uint template)=>throw new InvalidDataException("Cash package opening is unavailable");
    LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template);
    LocalNpcOffer ResolveTradingNpc(LocalCharacter character,uint npc,uint template,byte kind)
        =>throw new InvalidDataException("NPC trading system is unavailable");
    bool TradingAvailable(LocalCharacter character,uint npc)=>false;
    LocalCashOffer ResolveCash(LocalCharacter character,uint commodity);
    uint SalePrice(uint template);
    uint SalePrice(uint template, ushort characterId) => SalePrice(template);
    uint SalePrice(LocalItemAsset item, ushort characterId) => SalePrice(item.Template.TemplateId,characterId);
    IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null);
    (uint Piece,uint Count)? DisassemblyPieces(uint template,Random random)=>null;
    void RequireNpc(LocalCharacter character,uint npc);
    void RequirePurchaseShop(LocalCharacter character,uint npc,uint shop)=>RequireNpc(character,npc);
    void RequireDisassembly(LocalCharacter character,uint npc)=>RequireNpc(character,npc);
    void RequireDungeonShop(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop)
        =>throw new InvalidDataException("Dungeon NPC shop is not supported");
    LocalNpcOffer ResolveDungeonNpc(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop,uint template)
        =>throw new InvalidDataException("Dungeon NPC product is not supported");
    LocalNpcOffer ResolveEmergencyCube(uint template)=>throw new InvalidDataException("Emergency cube shop is unavailable");
}
public static class LocalEmergencyCubeRules
{
    // 应急晶块窗口没有 NPC，C21 固定带这个商店号。
    public const uint Shop=280;
    public static bool IsRequest(LocalCommerceCommand command)=>command is LocalNpcBuyCommand {Shop:Shop,Npc:0,Kind:0};
}
