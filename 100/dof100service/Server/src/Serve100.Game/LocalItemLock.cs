using System.Collections.Immutable;

namespace Serve100.Game;

// 物品锁（Alt+左键，C1/267）与位置锁（Ctrl+左键，C1/705）。成品服样本只有加锁，
// 解锁的协议和原生 unlock_at 等待期尚未抓到，这里不处理解锁。
public sealed record LocalItemLockCommand(byte List,ushort Slot,bool Position,ushort Sequence):SessionCommand;

public static class LocalItemLockRules
{
    public const ushort ProtectOpcode=267,PositionOpcode=705,ProtectionsOpcode=251;
    // 返回 null 表示目标格无物品；与原状态相同则原样返回。
    public static LocalAssetsSnapshot? Plan(LocalAssetsSnapshot before,LocalItemLockCommand request)
    {
        LocalItemAttributes Lock(LocalItemAttributes a)=>request.Position?a with {SortLocked=true}:a with {Locked=true};
        var item=before.Items.SingleOrDefault(row=>row.Location==request.List&&row.Slot==request.Slot);
        if(item is not null)
        {
            if(item.InstanceId==Guid.Empty||item.Count==0)return null;
            var next=Lock(item.Attributes);
            return next==item.Attributes?before:before with {Items=before.Items.Replace(item,item with {Attributes=next})};
        }
        var weapon=before.Weapons.SingleOrDefault(row=>row.Location==request.List&&row.Slot==request.Slot);
        if(weapon is null)return null;
        var current=LocalItemRules.FromWeapon(weapon).Attributes;
        var locked=Lock(current);
        return locked==current?before:before with {Weapons=before.Weapons.Replace(weapon,weapon with {Attributes=locked})};
    }
    // 加锁只收紧限制：只允许新增物品锁或位置锁，其他属性和字节必须不变；解锁不走这里。
    public static bool OnlyLocksAdded(LocalItemAsset before,LocalItemAsset after)
        =>(after.Attributes.Locked||!before.Attributes.Locked)&&(after.Attributes.SortLocked||!before.Attributes.SortLocked)
            &&(after.Attributes.Locked!=before.Attributes.Locked||after.Attributes.SortLocked!=before.Attributes.SortLocked)
            &&LocalAssetsRules.FrozenAsset(before,after with {Attributes=after.Attributes with
                {Locked=before.Attributes.Locked,SortLocked=before.Attributes.SortLocked}});
    public static IEnumerable<(byte List,ushort Slot)> Protected(LocalAssetsSnapshot assets)
        =>LocalItemRules.All(assets).Where(row=>row.Attributes.Locked).OrderBy(row=>row.Location).ThenBy(row=>row.Slot)
            .Select(row=>(row.Location,row.Slot));
}
