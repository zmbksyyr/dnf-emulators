#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// Stored in the account ledger so shared items and bag deltas use one
// AdventureSave revision, including when two characters withdraw at once.
internal sealed partial class AdventureLedger
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int[]? SharedCollection { get; set; }
}

public sealed partial class CharStore
{
    private const string CollectKey="collect_box";
    private sealed record PersonalBoxes(byte Selected,int[] Items);
    internal sealed record BoxView(byte Selected,IReadOnlySet<int> Items)
    {
        internal CollectBoxCN.Bonus Current => CollectBoxCN.Benefits(Selected,Items);
        internal int[] Group(byte group) => CollectBoxCN.Ordered(group,Items);
    }

    // Caller holds _gate. A selection belongs to this character. Only the
    // account-bound themes whose own CN text shares the benefit use account
    // storage. Do not migrate or return older entries just because time passed.
    private static BoxView? ReadCollectBoxes(CharRow row,AdventureLedger ledger)
    {
        var personal=new PersonalBoxes(CollectBoxCN.Default,[]);
        try
        {
            using var doc=JsonDocument.Parse(row.StateJson);
            if (doc.RootElement.TryGetProperty(CollectKey,out var data))
                personal=data.Deserialize<PersonalBoxes>();
        }
        catch (JsonException) { return null; }
        if (personal?.Items==null || !CollectBoxCN.Valid(personal.Selected)) return null;
        var items=new HashSet<int>();
        foreach (int item in personal.Items)
            if (CollectBoxCN.Group(item) is 0 or >=10 || !items.Add(item)) return null;
        if (ledger.SharedCollection is {} shared)
        {
            foreach (int item in shared)
                if (!CollectBoxCN.Shared(CollectBoxCN.Group(item)) || !items.Add(item)) return null;
        }
        return new(personal.Selected,items);
    }

    internal BoxView? CollectBoxes(CharRow row)
    {
        var current=FindCharacter(row.Id);
        return current?.AccountId==row.AccountId ? ReadCollectBoxes(current,AdventureSnapshot(row.AccountId)) : null;
    }

    private static string? ReturnCollectionItem(CharRow row,JsonObject root,
        List<(int Slot,long ItemId,long Count)> bag,byte group,int item)
    {
        // V34 has 21 profession cards and 103 consumables. Do not merge
        // nonstackable pieces, use a locked slot or exceed the script cap.
        int start=CollectBoxCN.IsCard(group)?233:65;
        int end=Math.Min(start+55,start+23+GetExpansionExtraSlots(row));
        int at=CollectBoxCN.StackOfThousand(item)
            ? bag.FindIndex(x=>x.ItemId==item && x.Slot>=start && x.Slot<=end &&
                x.Count is >0 and <1000 && !EpicLocked(root,x.Slot)) : -1;
        if(at>=0)bag[at]=(bag[at].Slot,item,bag[at].Count+1);
        else
        {
            int slot=Enumerable.Range(start,end-start+1).FirstOrDefault(pos=>
                !EpicLocked(root,pos) && !bag.Any(x=>x.Slot==pos));
            if(slot==0)return null;
            bag.Add((slot,item,1));
        }
        return WithInventory(root.ToJsonString(),bag);
    }

    internal sealed record BoxChange(CharRow Row,BoxView View);
    internal BoxChange? ChangeCollectBox(CharRow expected,ushort op,byte group,int slot,int item,out string reason)
    {
        reason="收集箱状态已变化，请重新打开。";
        if (!CollectBoxCN.Valid(group) || op is not (1015 or 1016 or 1017))return null;
        var before=AdventureRead(expected.AccountId);
        var ledger=Ledger(before);
        if(ReadCollectBoxes(expected,ledger) is not {} current)return null;
        if (op==1015 && group==current.Selected) return new(expected,current);
        var contents=new HashSet<int>(current.Items);
        string state=expected.StateJson;
        if (op!=1015)
        {
            if (group!=current.Selected || CollectBoxCN.Group(item)!=group)
            {
                reason="请先选中对应收集箱，并使用该格指定的宝珠或卡片。";
                return null;
            }
            if (op==1016)
            {
                if (!contents.Add(item)) { reason="这一格已有该物品，没有重复放入。"; return null; }
                var bag=GetInventory(expected);
                var source=JsonNode.Parse(state)!.AsObject();
                if (bag.Select(i=>i.Slot).Distinct().Count()!=bag.Count ||
                    !EpicSpend(source,bag,slot,item,1)) return null;
                state=WithInventory(source.ToJsonString(),bag);
                if (!GetInventory(expected with {StateJson=state}).OrderBy(i=>i.Slot)
                    .SequenceEqual(bag.OrderBy(i=>i.Slot))) return null;
            }
            else
            {
                if (!contents.Remove(item)) { reason="收集箱中没有这件物品，请刷新后再取。"; return null; }
                var bag=GetInventory(expected);
                if (bag.Select(i=>i.Slot).Distinct().Count()!=bag.Count ||
                    ReturnCollectionItem(expected,JsonNode.Parse(state)!.AsObject(),bag,group,item) is not {} updated ||
                    !GetInventory(expected with {StateJson=updated}).OrderBy(i=>i.Slot)
                       .SequenceEqual(bag.OrderBy(i=>i.Slot)))
                {
                    reason=CollectBoxCN.IsCard(group) ? "请在副职业栏留出可用位置，卡片仍在收集箱中。" :
                        "请在消耗品栏留出可用位置，宝珠仍在收集箱中。";
                    return null;
                }
                state=updated;
            }
        }

        var root=JsonNode.Parse(state)!.AsObject();
        if (group!=current.Selected || !CollectBoxCN.Shared(group))
            root[CollectKey]=JsonSerializer.SerializeToNode(new PersonalBoxes(group,
                contents.Where(i=>!CollectBoxCN.Shared(CollectBoxCN.Group(i))).Order().ToArray()));
        var next=expected with {StateJson=root.ToJsonString()};
        CharRow? saved;
        if(op!=1015 && CollectBoxCN.Shared(group))
        {
            ledger.SharedCollection=contents.Where(i=>CollectBoxCN.Shared(CollectBoxCN.Group(i))).Order().ToArray();
            saved=AdventureSave(expected,next,before,ledger);
        }
        else saved=CommitCharacterState(expected,next.StateJson);
        if(saved==null)return null;
        return new(saved,new(group,contents));
    }
}
