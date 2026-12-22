using System.Collections.Generic;
using System.Linq;
using System.IO;
namespace FreshRoot;
public sealed partial class CharStore
{
    internal static List<(int Slot,long ItemId,long Count)> PlanExpeditionOutfit(CharRow row,int slot,long source,
        IReadOnlyList<GiftCatalog.Reward> rewards)
    {
        var set=AeternaCN.Outfits.FirstOrDefault(s=>s.Box==source && s.Items.Length==rewards.Count &&
            s.Items.Select(i=>(long)i).ToHashSet().SetEquals(rewards.Select(r=>r.Item)));
        if(set==null || rewards.Count!=9 || rewards.Any(r=>r.Kind!="avatar" || r.Count!=1 || r.Ability!=0))
            throw new InvalidDataException("请在原礼盒中选择同组的武器和八部位装扮，无需选择属性。");
        if(rewards.Any(r=>!AvatarOptionRules.CanWear(row,r.Item,0)))
            throw new InvalidDataException("请选择当前职业可以穿戴的套装。");
        if(!AllowedBagPosition(row,source,slot) || !GetInventory(row).Any(i=>i.Slot==slot && i.ItemId==source && i.Count==1))
            throw new InvalidDataException("请核对装扮礼盒位置和期限。");
        var lines=new List<(uint,int,long,long)>{(0u,slot,source,1L)};
        if(!PlanLandMaterial(row,490019648,8,lines) || PrepareBagRemoval(row,lines,out var bag)==null)
            throw new InvalidDataException("请备好8个守护神的意志，并解除礼盒和材料的道具锁。");
        return bag;
    }
}
