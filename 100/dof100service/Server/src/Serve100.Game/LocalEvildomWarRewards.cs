using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>evildomwar.etc [reward group items] 的一行：牌型、标志、物品（0 表示没有）、数量、权重。</summary>
public sealed record LocalEvildomWarRewardRow(byte Kind,byte Flag,uint Item,uint Count,int Weight);
public sealed record LocalEvildomWarGrant(byte Kind,uint Item,uint Count);

/// <summary>
/// 魔界大战通关奖励。表来自 PVF，列的含义和“每种牌型按权重抽一次”是推断：各牌型权重分别合计约 10000，
/// 且单人模式抽出三件（第四种约 95% 为空），与成品服单人 N1661 的密文长度（3 件）吻合。概率未经成品服验证。
/// </summary>
public static class LocalEvildomWarRewards
{
    public static ImmutableArray<LocalEvildomWarGrant> Roll(ImmutableArray<ImmutableArray<LocalEvildomWarRewardRow>> groups,Func<uint> random)
    {
        var result=ImmutableArray.CreateBuilder<LocalEvildomWarGrant>();
        foreach(var group in groups)
        foreach(var kind in group.GroupBy(r=>r.Kind).OrderBy(g=>g.Key))
        {
            var rows=kind.ToArray();
            int total=rows.Sum(r=>r.Weight);
            if(total<=0)continue;
            int at=(int)(random()%(uint)total);
            var hit=rows.First(r=>(at-=r.Weight)<0);
            if(hit.Item!=0&&hit.Count!=0)result.Add(new(hit.Kind,hit.Item,hit.Count));
        }
        return result.ToImmutable();
    }

    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,Guid challenge,
        ImmutableArray<LocalEvildomWarGrant> rewards,ILocalItemTemplates templates,DateTimeOffset now)
    {
        var grants=rewards.Select(r=>LocalGiftBoxRules.Grant(templates.Get(r.Item)
            ??throw new InvalidDataException("Evildom reward template is unavailable: "+r.Item),r.Count,now)).ToImmutableArray();
        string key="evildom-war:"+challenge.ToString("N");
        if(before.Receipts.ContainsKey(key))throw new InvalidDataException("Evildom reward is already granted");
        return LocalAssetMutations.PlanChange(account,before,[],grants,new(),new LocalRewardReceipt(key,"evildom-war:clear",
            string.Join(',',rewards.Select(r=>$"{r.Kind}:{r.Item}x{r.Count}"))));
    }
}
