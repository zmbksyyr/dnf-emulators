using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // V34 stackable.lst 中逐项读取 [stackable type] 和 [action type] 后合并相邻同类编号。
    // 仅加载职业资源或缺少外部 PVF 的部署也必须使用完整分类，不能依赖邮件物品子集。
    private static readonly Lazy<int[][]> StackableRanges = new(() =>
    {
        using var stream=typeof(CharStore).Assembly.GetManifestResourceStream("FreshRoot.v34-stackable-tabs.json")
            ?? throw new InvalidDataException("Missing V34 inventory ranges");
        return JsonSerializer.Deserialize<int[][]>(stream)!;
    });

    private static (int Start,int End)? BuiltInStackableTab(long id)
    {
        var ranges=StackableRanges.Value;
        int lo=0, hi=ranges.Length-1;
        while(lo<=hi){
            int mid=lo+(hi-lo)/2;
            var r=ranges[mid];
            if(id<r[0])hi=mid-1;
            else if(id>r[1])lo=mid+1;
            else return (r[2],r[2]==289?360:r[2]+55);
        }
        return null;
    }

    internal static int LastOpenSlot(CharRow row,(int Start,int End) range) =>
        range.Start is 9 or 65 or 121 or 177 or 233 ?
            Math.Min(range.End,range.Start+23+GetExpansionExtraSlots(row)) : range.End;

    internal static bool MatchesTab(int slot,(int Start,int End) range) =>
        slot>=range.Start && slot<=range.End || range.Start==65 && slot is >=3 and <=8;

    // 登录时纠正误放的堆叠物品。保留原有锁、附加属性和满包时无处移动的物品。
    public CharRow NormalizeMaterialSlots(CharRow expected)
    {
        if(expected==null)return expected;
        JsonObject root;
        try{root=JsonNode.Parse(expected.StateJson) as JsonObject;}
        catch(JsonException){return expected;}
        if(root?["inventory"] is not JsonArray inventory || inventory.Count==0)return expected;
        var rows=inventory.OfType<JsonArray>().Where(x=>x.Count>=3).ToList();
        if(rows.Any(x=>x[0] is not JsonValue slot || !slot.TryGetValue<int>(out _) ||
            x[1] is not JsonValue id || !id.TryGetValue<long>(out _) ||
            x[2] is not JsonValue count || !count.TryGetValue<long>(out _)))return expected;
        var used=rows.Select(x=>x[0]!.GetValue<int>()).ToHashSet();
        if(used.Count!=rows.Count)return expected;
        bool Protected(int slot)=>EpicLocked(root,slot) ||
            new[]{"equipment_craft","durability","unsealed","change_ability"}.Any(k=>
                root[k] is JsonObject m && m.ContainsKey(slot.ToString()));
        bool changed=false;
        List<TalismanItem> stones=null;
        var misplaced=new List<(JsonArray Row,(int Start,int End) Tab)>();
        foreach(var entry in rows){
            int slot=entry[0]!.GetValue<int>();
            if(slot is <3 or >288 || Protected(slot))continue;
            long id=entry[1]!.GetValue<long>();
            if(id<=0 || entry[2]!.GetValue<long>()<=0)continue;
            if(IsRune(id)||IsTalisman(id)){
                // A legacy main-bag stack has no socket data. Move whole stacks only.
                if(entry.Count!=3)continue;
                bool rune=IsRune(id);
                long count=entry[2]!.GetValue<long>();
                if(count>(rune?240:80))continue;
                if(stones==null){
                    try{stones=GetTalismanItems(expected);}
                    catch(JsonException){return expected;}
                    if(stones==null || stones.Any(x=>x==null) || stones.Select(x=>x.Slot).Distinct().Count()!=stones.Count)
                        return expected;
                }
                var occupied=stones.Select(x=>x.Slot).ToHashSet();
                var slots=Enumerable.Range(rune?80:0,rune?240:80)
                    .Where(i=>!occupied.Contains(i)&&!EpicLocked(root,TalismanSortLockBase+i)).Take((int)count).ToArray();
                if(slots.Length!=count)continue;
                foreach(int at in slots)stones.Add(new TalismanItem(at,(uint)id,rune?new byte[3]:RollTalismanCamps()));
                inventory.Remove(entry);
                used.Remove(slot);
                changed=true;
                continue;
            }
            if(slot is >=9 and <=64)continue;
            var range=CategoryRange(id);
            if(MatchesTab(slot,range) || range.Start is not (65 or 121 or 177 or 233 or 289))continue;
            if(slot>=177 && BuiltInStackableTab(id)==null)continue;
            misplaced.Add((entry,range));
        }
        foreach(var (entry,tab) in misplaced){
            int source=entry[0]!.GetValue<int>();
            if(MatchesTab(source,tab))continue;
            int last=LastOpenSlot(expected,tab);
            int target=tab.Start;
            while(target<=last && (used.Contains(target)||Protected(target)))target++;
            if(target<=last){
                used.Remove(source);
                used.Add(target);
            }else{
                // Two full tabs can still exchange a pair of misplaced stacks.
                var other=misplaced.FirstOrDefault(x=>MatchesTab(source,x.Tab) &&
                    source<=LastOpenSlot(expected,x.Tab) && x.Row[0]!.GetValue<int>()>=tab.Start &&
                    x.Row[0]!.GetValue<int>()<=last && !MatchesTab(x.Row[0]!.GetValue<int>(),x.Tab));
                if(other.Row==null)continue;
                target=other.Row[0]!.GetValue<int>();
                other.Row[0]=source;
            }
            entry[0]=target;
            changed=true;
        }
        if(!changed)return expected;
        if(stones!=null)root["talisman_inventory"]=JsonSerializer.SerializeToNode(stones);
        return CommitCharacterState(expected,root.ToJsonString())??expected;
    }
}
