using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>祭坛通关奖励。Cards 是奖励页显示的内容（物品号 0 表示金币），Gold 和 Grants 是实际入账的部分。</summary>
public sealed record LocalAltarPrizePlan(ImmutableArray<LocalValleyPrize> Cards,uint Gold,ImmutableArray<LocalAssetGrant> Grants)
{
    public static LocalAltarPrizePlan Create(IEnumerable<(uint Gold,LocalAssetGrant? Item)> cards)
    {
        var shown=ImmutableArray.CreateBuilder<LocalValleyPrize>();var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        ulong gold=0;
        foreach(var card in cards)
        {
            if(card.Item is {} item){grants.Add(item);shown.Add(new(item.Template.TemplateId,item.Count));}
            else if(card.Gold>0){gold+=card.Gold;shown.Add(new(0,card.Gold));}
        }
        // 奖励页没有任何一件时客户端停在黑幕上不再前进；每个队员最多显示 10 件。
        if(shown.Count is 0 or >10||gold>uint.MaxValue)throw new InvalidDataException("Altar prize page needs one to ten entries");
        return new(shown.ToImmutable(),(uint)gold,grants.ToImmutable());
    }
}
public interface ILocalAltarPrizeCatalog
{
    /// <param name="level">副本等级，决定金币基数和物品品级范围。</param>
    /// <param name="weightedKills">普通怪 1、精英 2、领主 4 的击杀权重合计。</param>
    LocalAltarPrizePlan Draw(byte level,int round,int rounds,uint weightedKills,DateTimeOffset now,Random random);
}
