using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalItemProtectionKind:byte { EquipmentLock, PositionLock }
public sealed record LocalItemProtectionCommand(byte List,ushort Slot,LocalItemProtectionKind Kind):SessionCommand;
public sealed record LocalItemProtectionTarget(Guid InstanceId,uint TemplateId,byte List,ushort Slot,LocalItemProtectionKind Kind,bool Unlock=false);

/// <summary>
/// Equipment lock is a toggle in the matched client: an unlocked ordinary bag or
/// worn item gets state 1, and the same request on an already locked item unlocks
/// it. Single-player policy completes that unlock immediately (state 0) rather
/// than starting the native 72-hour pending state. Position lock remains set-only.
/// </summary>
public static class LocalItemProtectionRules
{
    public static LocalItemProtectionTarget Plan(LocalAssetsSnapshot before,LocalItemProtectionCommand request)
    {
        if(request.Kind==LocalItemProtectionKind.PositionLock?request.List!=0:request.List is not (0 or 3))
            throw new InvalidDataException("Equipment lock supports ordinary bag list0 and worn list3; position lock supports list0");
        var row=LocalItemRules.All(before).SingleOrDefault(item=>item.Location==request.List&&item.Slot==request.Slot);
        if(row is null)throw new InvalidDataException("Item protection target slot is empty");
        if(row.Template.Kind==LocalItemKind.Stackable)
            throw new InvalidDataException("Item protection requires an equipment or weapon item");
        if(LocalSharedMaterialRules.IsShared(row)||request.List==0&&(request.Slot<row.Template.FirstBagSlot
            ||request.Slot>LocalItemRules.BagLastSlot(row,before))||!LocalItemRules.Position(row,before))
            throw new InvalidDataException("Item protection target is not an open ordinary bag slot");
        bool unlock=request.Kind==LocalItemProtectionKind.EquipmentLock&&row.Attributes.NativeLockOverlay;
        ValidateFlags(row,request.Kind,unlock);
        return new(row.InstanceId,row.Template.TemplateId,row.Location,row.Slot,request.Kind,unlock);
    }

    public static void ValidatePlan(LocalAssetsSnapshot actual,LocalItemProtectionTarget target)
    {
        if(target.Kind==LocalItemProtectionKind.PositionLock?target.List!=0:target.List is not (0 or 3))
            throw new InvalidDataException("Equipment lock supports ordinary bag list0 and worn list3; position lock supports list0");
        var row=LocalItemRules.All(actual).SingleOrDefault(item=>item.InstanceId==target.InstanceId);
        if(row is null||row.Location!=target.List||row.Slot!=target.Slot||row.Template.TemplateId!=target.TemplateId)
            throw new InvalidDataException("Item protection target changed during preparation");
        if(row.Template.Kind==LocalItemKind.Stackable||LocalSharedMaterialRules.IsShared(row)
            ||row.Location==0&&(row.Slot<row.Template.FirstBagSlot||row.Slot>LocalItemRules.BagLastSlot(row,actual))
            ||!LocalItemRules.Position(row,actual))
            throw new InvalidDataException("Item protection target is not an open ordinary bag equipment slot");
        ValidateFlags(row,target.Kind,target.Unlock);
    }

    private static void ValidateFlags(LocalItemAsset row,LocalItemProtectionKind kind,bool unlock)
    {
        if(kind==LocalItemProtectionKind.EquipmentLock)
        {
            if(unlock)
            {
                if(!row.Attributes.NativeLockOverlay)
                    throw new InvalidDataException("Native equipment lock is not set");
            }
            else
            {
                // A local cargo_locked row does not prove the native equipment-lock state.
                // Do not translate an unrelated local lock into a successful native set.
                if(row.Attributes.Locked)
                    throw new InvalidDataException("Item is already locked by a local rule");
            }
        }
        else if(unlock||row.Attributes.NativeSortLocked)
            throw new InvalidDataException("Sort position lock is already set");
    }

    /// <summary>
    /// Expected native-protection overlay after the single prepared set. The
    /// returned snapshot is only used to verify the read-back and publish state;
    /// local attributes and the local row are not rewritten.
    /// </summary>
    public static LocalAssetsSnapshot Project(LocalAssetsSnapshot before,LocalItemProtectionTarget target)
    {
        var found=false;
        var rows=LocalItemRules.All(before).Select(row=>
        {
            if(row.InstanceId!=target.InstanceId)return row;
            found=true;
            var attributes=row.Attributes;
            attributes=target.Kind==LocalItemProtectionKind.EquipmentLock
                ?target.Unlock
                    ?attributes with {Locked=false,NativeLockOverlay=false}
                    :attributes with {Locked=true,NativeLockOverlay=!attributes.Locked}
                :attributes with {NativeSortLocked=true};
            return row with {Attributes=attributes};
        }).ToArray();
        if(!found)throw new InvalidDataException("Item protection target is absent from the prepared snapshot");
        return before with
        {
            Weapons=rows.Where(row=>row.Template.Kind==LocalItemKind.Weapon).Select(LocalItemRules.ToWeapon).ToImmutableArray(),
            Items=rows.Where(row=>row.Template.Kind!=LocalItemKind.Weapon).ToImmutableArray(),
            Revision=checked(before.Revision+1)
        };
    }
}
