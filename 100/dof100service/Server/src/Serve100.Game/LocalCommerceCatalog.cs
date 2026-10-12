namespace Serve100.Game;

public sealed record LocalNpcOffer(uint TemplateId,uint UnitPrice,bool Equipment);
public sealed record LocalCashOffer(uint Commodity,uint TemplateId,uint Count,uint Cera);
public interface ILocalCommerceCatalog
{
    LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template);
    LocalCashOffer ResolveCash(LocalCharacter character,uint commodity);
    uint SalePrice(uint template);
    IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null);
    void RequireNpc(LocalCharacter character,uint npc);
}
