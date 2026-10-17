namespace Serve100.Game;

public sealed record LocalNpcMaterialCost(uint TemplateId,uint Count);
public sealed record LocalNpcOffer(uint TemplateId,uint UnitPrice,bool Equipment)
{
    public System.Collections.Immutable.ImmutableArray<LocalNpcMaterialCost> Materials { get; init; }=[];
}
public sealed record LocalCashBonus(uint TemplateId,uint Count);
public sealed record LocalCashOffer(uint Commodity,uint TemplateId,uint Count,uint Cera)
{
    public System.Collections.Immutable.ImmutableArray<LocalCashBonus> BonusItems { get; init; }=[];
    public ushort TargetBagExpansion { get; init; }
    public bool RevivalCoins { get; init; }
    public LocalSpecialTemplate? PetTemplate { get; init; }
    public uint AccountRestriction { get; init; }
    public uint AccountLimit { get; init; }
    public uint CharacterRestriction { get; init; }
    public uint CharacterDailyLimit { get; init; }
}
public interface ILocalCommerceCatalog
{
    IReadOnlyDictionary<uint,uint> CashPurchaseLimits=>System.Collections.Immutable.ImmutableDictionary<uint,uint>.Empty;
    IReadOnlyDictionary<uint,uint> CharacterCashPurchaseLimits=>System.Collections.Immutable.ImmutableDictionary<uint,uint>.Empty;
    void RequireRepair(LocalCharacter character,uint npc)=>throw new InvalidDataException("NPC equipment repair is unavailable");
    LocalEquipmentRepairDefinition? FindRepair(uint template)=>null;
    LocalGiftBoxDefinition? FindGiftBox(uint template)=>null;
    LocalCashPackageOffer ResolvePackage(uint template)=>throw new InvalidDataException("Cash package opening is unavailable");
    LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template);
    LocalCashOffer ResolveCash(LocalCharacter character,uint commodity);
    uint SalePrice(uint template);
    IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null);
    void RequireNpc(LocalCharacter character,uint npc);
    void RequireSale(LocalCharacter character,uint npc,uint shop)=>RequireNpc(character,npc);
    void RequireDisassembly(LocalCharacter character,uint npc)=>RequireNpc(character,npc);
    void RequireDungeonShop(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop)
        =>throw new InvalidDataException("Dungeon NPC shop is not supported");
    LocalNpcOffer ResolveDungeonNpc(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop,uint template)
        =>throw new InvalidDataException("Dungeon NPC product is not supported");
}
