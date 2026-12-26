using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    internal static LocalGraveRewardTable GraveRewards(PvfResourceProvider pvf,LocalPvfItemTemplates items)
    {
        string etc=pvf.ReadText("etc/dungeonetc/towerofgravedungeoninfo.etc",Budget);
        var index=pvf.ReadIndex("stackable",Budget).Entries;
        ImmutableArray<int> Amounts(long id)
        {
            var data=Numbers(Block(pvf.ReadText(index[id],Budget),"etc"));
            if(data.Length<4||data[0]!=1||(data.Length-1)%3!=0)
                throw new InvalidDataException("冥灵之塔奖励盒格式不符");
            var result=ImmutableArray.CreateBuilder<int>();
            for(int i=1;i<data.Length;i+=3)
            {
                if(data[i]!=LocalGraveRules.Coins||data[i+1]!=data[2]||data[i+2]<=0)
                    throw new InvalidDataException("冥灵之塔硬币奖励表格式不符");
                result.Add(checked((int)data[i+2]));
            }
            return result.ToImmutable();
        }
        var floors=Numbers(Block(etc,"stage reward")).Chunk(2).Select(r=>Amounts(r[1])).ToImmutableArray();
        var rank=Numbers(Block(etc,"rank reward")).Chunk(2).ToImmutableDictionary(r=>(int)r[0],r=>Amounts(r[1]).Single());
        string bonus=Block(etc,"bonus reward");
        var chance=Numbers(Block(bonus,"probability"));
        LocalItemTemplate Item(long id)
        {
            items.PrepareGm((uint)id);
            return items.Get((uint)id)??throw new InvalidDataException($"冥灵之塔缺少奖励物品 {id}");
        }
        return new(Item(LocalGraveRules.Coins),(int)Scalar(etc,"reward coin limit",0),floors,rank,
            (uint)Scalar(etc,"bonus monster index",0),(int)Scalar(etc,"bonus stage probability",0),
            (int)Scalar(etc,"bonus stage chance",0),Amounts(Scalar(bonus,"default",0)).Single(),
            (int)chance[0],chance.Skip(1).Select(Item).ToImmutableArray(),
            Numbers(Block(etc,"monster list")).Select(n=>(uint)n).ToImmutableArray());
    }
}
