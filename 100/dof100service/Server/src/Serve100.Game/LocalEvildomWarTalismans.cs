namespace Serve100.Game;

public sealed partial class LocalTalismanRules
{
    /// <summary>半团本翻牌直接开箱。只修改调用方的规划副本，成功时和其余奖励一同写入 list 46。</summary>
    public LocalTalismanRow DrawSemiRaidBox(List<LocalTalismanRow> rows,LocalRuneBox box,LocalCharacter character,Func<uint> random)
    {
        var rule=Draw(box)??throw new LocalTalismanException("该礼盒的符文护石奖池不存在。");
        int Next(int limit)=>(int)(random()%(uint)limit);
        int total=rule.Rarities.Sum(x=>x.Weight);
        if(total<=0)throw new LocalTalismanException("该礼盒的符文护石奖池为空。");
        int pick=Next(total);
        byte rarity=rule.Rarities.First(x=>(pick-=x.Weight)<0).Rarity;
        return Create(rows,Pick(box.Family,rarity,character,rule.OwnRate,Next),Next);
    }
}
