using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalInventorySortCommand(uint Category,uint Order) : SessionCommand
{public uint List {get;init;}}

public static class LocalInventorySortRules
{
    public static LocalCharacter PlanSpecial(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalInventorySortCommand command)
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
        if(command.Order!=0)throw new InvalidDataException("Special inventory sort order is not supported");
        var bag=LocalSpecialAssetsRules.Bag(kind,state.AvatarExpansion);
        var selected=state.Items.Where(r=>r.Location==bag.List&&r.Template.Kind==kind).OrderBy(r=>r.Slot).ToArray();
        var occupied=selected.Where(r=>r.Attributes.Locked).Select(r=>r.Slot).ToHashSet();
        var destinations=new Dictionary<Guid,ushort>();int slot=bag.First;
        foreach(var row in selected.Where(r=>!r.Attributes.Locked))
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
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalInventorySortCommand command)
    {
        LocalAssetsRules.Validate(before,account);
        if(command.Order!=0)throw new InvalidDataException("Inventory sort order is not supported");
        if(command.List is not (0 or 2))throw new InvalidDataException("Inventory sort container is not supported");
        ushort first,last;
        if(command.List==2)
        {
            if(command.Category!=20||before.PersonalCargoCapacity==0)throw new InvalidDataException("Personal cargo sort category or capacity is not supported");
            first=0;last=checked((ushort)(before.PersonalCargoCapacity-1));
        }
        else
        {
            first=command.Category switch {1=>9,2=>65,3=>121,4=>177,10=>233,
                _=>throw new InvalidDataException("Inventory sort category is not supported")};
            last=Math.Min(checked((ushort)(first+31+before.BagExpansion)),checked((ushort)(first+55)));
        }
        var all=LocalItemRules.All(before);
        var selected=all.Where(row=>row.Location==command.List&&row.Slot>=first&&row.Slot<=last).OrderBy(row=>row.Slot).ToArray();
        if(command.List==0&&selected.Any(row=>row.Template.FirstBagSlot!=first||row.Template.LastBagSlot!=first+55||LocalSharedMaterialRules.IsShared(row)))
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
