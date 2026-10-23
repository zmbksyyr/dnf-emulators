namespace Serve100.Game;

public sealed record LocalInventorySortCommand(uint Category,uint Order) : SessionCommand;

public static class LocalInventorySortRules
{
    // Native ordinary tabs: equipment, consumables, materials, quests, professions.
    // Slot order compacts holes without merging or recreating instances.
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalInventorySortCommand command)
    {
        LocalAssetsRules.Validate(before,account);
        if(command.Order!=0)throw new InvalidDataException("Inventory sort order is not supported");
        ushort first=command.Category switch {1=>9,2=>65,3=>121,4=>177,10=>233,
            _=>throw new InvalidDataException("Inventory sort category is not supported")};
        ushort last=checked((ushort)(first+31+before.BagExpansion));
        last=Math.Min(last,checked((ushort)(first+55)));
        var all=LocalItemRules.All(before);
        var selected=all.Where(row=>row.Location==0&&row.Slot>=first&&row.Slot<=last).OrderBy(row=>row.Slot).ToArray();
        if(selected.Any(row=>row.Template.FirstBagSlot!=first||row.Template.LastBagSlot!=first+55||LocalSharedMaterialRules.IsShared(row)))
            throw new InvalidDataException("Inventory sort contains an incompatible category");
        var occupied=selected.Where(row=>row.Attributes.Locked).Select(row=>row.Slot).ToHashSet();
        var destinations=new Dictionary<Guid,ushort>();int slot=first;
        foreach(var row in selected.Where(row=>!row.Attributes.Locked))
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
