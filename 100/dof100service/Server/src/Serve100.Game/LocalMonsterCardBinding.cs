using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalCardBinder(byte Kind,int Parameter,int RequiredGrade,bool Tower,byte MinimumLevel);
public sealed record LocalCardBindingEntry(LocalItemTemplate Template,int Weight);
public sealed record LocalCardBindingPool(bool Tower,byte Rarity,float Coefficient,int Limit,
    ImmutableArray<LocalCardBindingEntry> Entries,int Total)
{
    // 013E16C8、02153223 的普通合成与 02151BA3 的塔合成分别计算，显示单位为整百分数。
    public int HigherChance(int count)
    {
        if(count<2||count>Limit)throw new InvalidDataException("该品级不支持选择这么多张卡片。");
        if(Rarity>=3)return 0;
        int value=Tower?(int)MathF.Pow(count,Coefficient)+6*(count-1):(int)(count*Coefficient);
        return Math.Clamp(value,0,100);
    }

    public LocalItemTemplate Pick(int roll)
    {
        if(roll<0||roll>=Total)throw new InvalidDataException("合成抽取值超出范围。");
        foreach(var entry in Entries)
        {
            if(roll<entry.Weight)return entry.Template;
            roll-=entry.Weight;
        }
        throw new InvalidDataException("合成卡片权重不完整。");
    }
}

public interface ILocalCardBindingCatalog
{
    LocalCardBinder? Binder(uint id);
    LocalCardBindingPool Pool(bool tower,byte rarity);
}

public static partial class LocalMonsterCardRules
{
    public const string TowerUnavailable="塔系列卡片合成器暂未开放，合成器和卡片均已保留。";

    private static LocalMonsterCardPlan Bind(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalMonsterCardCommand request,ILocalMonsterCardCatalog catalog,Func<int,int> draw,LocalItemAsset? tool,
        Func<ushort,(LocalItemAsset,LocalMonsterCard)> read)
    {
        if(catalog is not ILocalCardBindingCatalog binding||tool is null
            ||tool.Template is not {Kind:LocalItemKind.Stackable,FirstBagSlot:65,LastBagSlot:120}
            ||!LocalItemQuickSlots.OpenInventory(tool,before)||!LocalEquipmentCraftRules.Available(tool)
            ||!LocalItemRules.PlainCore(tool)||binding.Binder(tool.Template.TemplateId) is not {} rule
            ||account.Selected!.Level<rule.MinimumLevel)
            throw new InvalidDataException("请检查合成器、使用等级和锁定状态。");

        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        debits.Add(new(tool.InstanceId,1,tool));
        int grade=rule.RequiredGrade;
        foreach(var group in request.Picks.GroupBy(x=>x))
        {
            var (row,card)=read(group.Key);
            uint count=(uint)group.Count();
            if(grade<0)grade=card.Rarity;
            if(row.InstanceId==tool.InstanceId||count>row.Count||!card.CanBind||card.Guaranteed
                ||card.Rarity!=grade||grade>3||row.Template is not {FirstBagSlot:233,LastBagSlot:288})
                throw new InvalidDataException("请放入足量的同品级可合成卡片。");
            debits.Add(new(row.InstanceId,count,row));
        }
        var pool=binding.Pool(rule.Tower,(byte)grade);
        int chance=pool.HigherChance(request.Picks.Length);
        // 该组道具明确允许直接产出升级卡。未确定额外升级表的单位和阶数前，不发基础卡代替。
        if(rule.Tower)throw new InvalidDataException(TowerUnavailable);
        var higherPool=chance>0?binding.Pool(false,(byte)(grade+1)):pool;
        var costs=debits.ToImmutable();
        var remaining=LocalAssetMutations.PlanChange(account,before,costs,[],new());
        // 在抽取前保证即使结果不能合堆也有空格，不能靠满包无损筛选结果。
        var template=pool.Entries[0].Template;
        int first=template.FirstBagSlot,last=LocalItemRules.BagLastSlot(template,before);
        if(remaining.Items.Count(x=>x.Location==0&&x.Slot>=first&&x.Slot<=last)>=last-first+1)
            throw new InvalidDataException("请在副职业栏中留出一个空位。");

        bool higher=chance==100||chance>0&&draw(100)<chance;
        var selected=higher?higherPool:pool;
        var output=selected.Pick(draw(selected.Total));
        var grant=LocalGiftBoxRules.Grant(output,1,DateTimeOffset.UtcNow);
        var after=LocalAssetMutations.PlanChange(account,before,costs,[grant],new());
        // 可能把同款合回原来的材料堆，数量差只能和已扣料的快照相比。
        var result=LocalAssetMutations.Granted(remaining,after).Single();
        if(result.Location!=0||result.TemplateId!=output.TemplateId||result.Granted!=1)
            throw new InvalidDataException("卡片合成结果与背包不一致。");
        return new(after,higher,output.TemplateId,0,result.Slot);
    }
}
