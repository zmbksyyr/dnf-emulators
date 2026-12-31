using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalInventorySortCommand(uint Category,uint Order) : SessionCommand
{public uint List {get;init;}}

public sealed record LocalInventorySortSource(uint TemplateId,bool Equipment,string ResourceHash);
public sealed record LocalInventorySortMetadata(int Grade,string Type,ushort? EmblemColor=null);
public interface ILocalInventorySortCatalog
{LocalInventorySortMetadata? Get(LocalInventorySortSource source);}

public static class LocalInventorySortRules
{
    public static IEnumerable<LocalInventorySortSource> MetadataSources(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalInventorySortCommand command)
    {
        if(command.Order==0)return [];
        if(command.List==1)return account.Selected?.Gameplay.SpecialAssets.Items.Where(r=>r.Location==1)
            .Select(r=>new LocalInventorySortSource(r.Template.TemplateId,true,r.Template.ResourceHash))??[];
        ushort first=command.Category switch {1=>9,2=>65,3=>121,4=>177,9=>289,10=>233,_=>ushort.MaxValue};
        return LocalItemRules.All(assets).Where(r=>r.Location==command.List&&(command.List!=0||r.Template.FirstBagSlot==first))
            .Select(r=>new LocalInventorySortSource(r.Template.TemplateId,r.Template.Kind!=LocalItemKind.Stackable,r.Template.ResourceHash));
    }
    private static LocalInventorySortMetadata Metadata(uint id,bool equipment,string hash,ILocalInventorySortCatalog? catalog)
        =>catalog?.Get(new(id,equipment,hash))??throw new InvalidDataException("Sort metadata is unavailable or differs from the saved template");
    private static ushort Part(LocalItemAsset row)=>row.Template.Kind==LocalItemKind.Weapon||row.Template.WornSlotIsNative
        ?row.Template.WornSlot:throw new InvalidDataException("Equipment has no verified native part for sorting");
    private static IEnumerable<LocalItemAsset> OrderOrdinary(IEnumerable<LocalItemAsset> rows,LocalInventorySortCommand command,ILocalInventorySortCatalog? catalog)
    {
        LocalInventorySortMetadata Info(LocalItemAsset row)=>Metadata(row.Template.TemplateId,row.Template.Kind!=LocalItemKind.Stackable,row.Template.ResourceHash,catalog);
        var ordered=command.Order switch
        {
            0=>rows.OrderBy(r=>r.Slot),
            1 or 9=>rows.OrderByDescending(r=>Info(r).Grade).ThenBy(r=>r.Template.TemplateId),
            2=>rows.OrderByDescending(r=>r.Template.MinimumLevel).ThenBy(r=>r.Template.TemplateId),
            3 when command.Category==1=>rows.OrderBy(Part).ThenBy(r=>r.Template.TemplateId),
            3 or 5 or 6=>rows.OrderBy(r=>Info(r).Type,StringComparer.Ordinal).ThenBy(r=>r.Template.TemplateId),
            4=>rows.OrderBy(r=>r.Attributes.ExpiresAt??long.MaxValue).ThenBy(r=>r.Template.TemplateId),
            10=>rows.OrderBy(r=>Info(r).EmblemColor??throw new InvalidDataException("Emblem color is not prepared")).ThenBy(r=>r.Template.TemplateId),
            _=>throw new InvalidDataException("Inventory sort order is not supported")
        };
        return ordered.ThenBy(r=>r.Slot);
    }
    private static void ValidateOrder(LocalInventorySortCommand command)
    {
        bool valid=command.List is 2 or 12?command.Order==0:command.List==0&&command.Category switch
        {
            1=>command.Order is 0 or 1 or 2 or 3,
            2=>command.Order is 0 or 3 or 4,
            3=>command.Order is 0 or 6,
            4=>command.Order==0,
            9=>command.Order is 0 or 9 or 10,
            10=>command.Order is 0 or 1 or 5,
            _=>false
        };
        if(!valid)throw new InvalidDataException("Inventory sort category or order is not supported");
    }
    public static LocalCharacter PlanSpecial(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalInventorySortCommand command,ILocalInventorySortCatalog? catalog=null)
    {
        LocalAssetsRules.Validate(before,account);
        var character=account.Selected??throw new InvalidDataException("No selected character");
        var state=character.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        var kind=(command.List,command.Category) switch
        {
            (1,8)=>LocalSpecialItemKind.Avatar,
            (7,6)=>LocalSpecialItemKind.Pet,
            _=>throw new InvalidDataException("Special inventory sort category is not supported")
        };
        if(!(kind==LocalSpecialItemKind.Avatar?command.Order is 0 or 1 or 3:command.Order==0))
            throw new InvalidDataException("Special inventory sort order is not supported");
        var bag=LocalSpecialAssetsRules.Bag(kind,state.AvatarExpansion);
        var selected=state.Items.Where(r=>r.Location==bag.List&&r.Template.Kind==kind).OrderBy(r=>r.Slot).ToArray();
        var occupied=selected.Where(r=>r.Attributes.Locked).Select(r=>r.Slot).ToHashSet();
        var destinations=new Dictionary<Guid,ushort>();int slot=bag.First;
        var movable=selected.Where(r=>!r.Attributes.Locked);
        var ordered=command.Order switch
        {
            0=>movable.OrderBy(r=>r.Slot),
            1=>movable.OrderByDescending(r=>Metadata(r.Template.TemplateId,true,r.Template.ResourceHash,catalog).Grade).ThenBy(r=>r.Template.TemplateId),
            3=>movable.OrderBy(r=>r.Template.WornSlot).ThenBy(r=>r.Template.TemplateId),
            _=>throw new InvalidDataException("Special inventory sort order is not supported")
        };
        foreach(var row in ordered.ThenBy(r=>r.Slot))
        {
            while(occupied.Contains(checked((ushort)slot)))slot++;
            if(slot>bag.Last)throw new InvalidDataException("Special inventory sort exceeds capacity");
            if(row.Slot!=slot)destinations.Add(row.InstanceId,checked((ushort)slot));
            slot++;
        }
        if(destinations.Count==0)return character;
        var next=state with {Items=state.Items.Select(r=>destinations.TryGetValue(r.InstanceId,out var to)?r with {Slot=to}:r).ToImmutableArray()};
        LocalSpecialAssetsRules.Validate(next);
        return character with {Gameplay=character.Gameplay with {SpecialAssets=next}};
    }
    // Native ordinary tabs: equipment, consumables, materials, quests, professions.
    // Slot order compacts holes without merging or recreating instances.
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalInventorySortCommand command,ILocalInventorySortCatalog? catalog=null)
    {
        LocalAssetsRules.Validate(before,account);
        ValidateOrder(command);
        if(command.List==12)
        {
            if(command.Category!=20||before.AccountCargoCapacity==0)throw new InvalidDataException("Account cargo sort category or capacity is not supported");
            return CompactVault(account,before);
        }
        if(command.List is not (0 or 2))throw new InvalidDataException("Inventory sort container is not supported");
        ushort first,last;
        if(command.List==2)
        {
            if(command.Category!=20||before.PersonalCargoCapacity==0)throw new InvalidDataException("Personal cargo sort category or capacity is not supported");
            first=0;last=checked((ushort)(before.PersonalCargoCapacity-1));
        }
        else
        {
            first=command.Category switch {1=>9,2=>65,3=>121,4=>177,9=>289,10=>233,
                _=>throw new InvalidDataException("Inventory sort category is not supported")};
            last=command.Category==9?(ushort)360:Math.Min(checked((ushort)(first+31+before.BagExpansion)),checked((ushort)(first+55)));
        }
        return Compact(account,before,command,first,last,catalog);
    }

    // The operator may compact the shared vault. Native sort packets still allow
    // only the lists and categories validated above.
    internal static LocalAssetsSnapshot CompactVault(LocalAccountSnapshot account,LocalAssetsSnapshot before)
    {
        LocalAssetsRules.Validate(before,account);
        if(before.AccountCargoCapacity==0)throw new InvalidDataException("请先开通账号金库。");
        return Compact(account,before,new(20,0){List=12},0,checked((ushort)(before.AccountCargoCapacity-1)),null);
    }

    private static LocalAssetsSnapshot Compact(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalInventorySortCommand command,ushort first,ushort last,ILocalInventorySortCatalog? catalog)
    {
        var all=LocalItemRules.All(before);
        var selected=all.Where(row=>row.Location==command.List&&row.Slot>=first&&row.Slot<=last).OrderBy(row=>row.Slot).ToArray();
        if(command.List==0&&selected.Any(row=>row.Template.FirstBagSlot!=first||row.Template.LastBagSlot!=(command.Category==9?360:first+55)||LocalSharedMaterialRules.IsShared(row)))
            throw new InvalidDataException("Inventory sort contains an incompatible category");
        // 成品服差分（144）：账号金库整理会把锁定物品一起压紧，锁标记保留；
        // 普通背包/个人仓库仍按锁定位钉住（本次只有金库有对拍证据）。
        bool pinLocked=command.List!=12;
        var occupied=pinLocked?selected.Where(row=>row.Attributes.PinnedForSort).Select(row=>row.Slot).ToHashSet():new HashSet<ushort>();
        var destinations=new Dictionary<Guid,ushort>();int slot=first;
        foreach(var row in OrderOrdinary(pinLocked?selected.Where(row=>!row.Attributes.PinnedForSort):selected,command,catalog))
        {
            while(occupied.Contains(checked((ushort)slot)))slot++;
            if(slot>last)throw new InvalidDataException("Inventory sort exceeds category capacity");
            if(row.Slot!=slot)destinations.Add(row.InstanceId,checked((ushort)slot));
            slot++;
        }
        if(destinations.Count==0)return before;
        var next=LocalItemRules.WithItems(before,all.Select(row=>destinations.TryGetValue(row.InstanceId,out var destination)
            ?row with {Slot=destination}:row)) with {Revision=checked(before.Revision+1)};
        LocalAssetsRules.Validate(next,LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,next));
        return next;
    }
}
