using System;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// Narrow [SERVER_POLICY]: life delivery and four hidden event handoffs only.
// Never turn a general hidden, time-limited or unsupported quest into an ordinary offer.
internal static class PvfQuestAcceptanceGift
{
    public static bool Hidden(ushort quest) => quest is 20643 or 20646 or 20648 or 20651;

    public static uint Item(PvfContentRecord record)
    {
        (uint item, int prior, int npc) = record.Id switch
        {
            15366 => (10334201u,0,400001303), 15427 => (10334230u,0,400001304),
            15462 => (10334201u,0,400001369), 20643 => (2749656u,20642,0),
            20646 => (2749680u,20645,0), 20648 => (2749656u,20647,13),
            20651 => (2749657u,20650,0), _ => (0u,0,0)
        };
        if (item == 0) return 0;
        var s = record.Sections;
        bool Row(string key, params int[] expected) => s.TryGetProperty(key,out var rows)
            && rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength()==1 && rows[0].ValueKind==JsonValueKind.Array
            && rows[0].GetArrayLength()==expected.Length && rows[0].EnumerateArray().Select((x,i)=>
                x.ValueKind==JsonValueKind.Number && x.TryGetInt32(out var n) && n==expected[i]).All(x=>x);
        bool Text(string key, string expected) => s.TryGetProperty(key,out var rows) && rows.ValueKind==JsonValueKind.Array
            && rows.GetArrayLength()==1 && rows[0].ValueKind==JsonValueKind.Array && rows[0].GetArrayLength()==1
            && rows[0][0].ValueKind==JsonValueKind.String && rows[0][0].GetString()==expected;
        if (!Row("[depend give item]",(int)item,1) || !Text("[reward type]","[item]")) return 0;
        if (prior == 0)
        {
            if (PvfQuestChain.CompletionScope(s)!=QuestCompletionScope.ServerGroupAccount
                || !Text("[grade]",record.Id==15462?"[dungeon and life normal]":"[dungeon and life]")
                || !Text("[type]","[seek n meet npc]") || !Row("[int data]",(int)item,1,npc)
                || !Row("[reward int data]",10333149,record.Id==15462?1:3)) return 0;
        }
        else if (PvfQuestChain.CompletionScope(s)!=QuestCompletionScope.Character || !Text("[grade]","[common unique]")
            || !Row("[exposed by npc]",0) || !Row("[event]",1) || !Row("[pre required quest]",prior)
            || !Row("[reward int data]",2749655,1) || (npc==0
                ? !Text("[type]","[seeking]") || !Row("[int data]",(int)item,1)
                : !Text("[type]","[meet npc]") || !Row("[int data]",npc))) return 0;
        return item;
    }

    public static QuestAcceptanceGift Build(uint item, bool group, Cn115ShopInventory delivery)
        => new(item,group,items =>
        {
            var plan = delivery.Plan(items, new[] { (item,1u) }, allowQuestItems:true);
            return plan==null ? null : new QuestGiftPlan(plan.NewItems,plan.Updates);
        });
}
