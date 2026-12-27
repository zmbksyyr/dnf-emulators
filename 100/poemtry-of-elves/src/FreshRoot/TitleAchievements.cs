#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static class TitleAchievements
{
    // A historical hand-in requires the saved quest flag, including for legacy characters.
    private static readonly Dictionary<uint,uint> Prior = new()
    {
        [6501] = 4303, [6502] = 3, [6503] = 1028, [6504] = 4,
        [6505] = 5, [6506] = 6, [6507] = 59, [6508] = 2,
        [6509] = 4423, [6510] = 60, [6512] = 1, [6513] = 446,
        [6515] = 10, [6516] = 11, [6517] = 12, [6518] = 13,
        [6519] = 14, [6520] = 15, [6521] = 21, [6522] = 24,
        [6523] = 4572, [6524] = 25, [6525] = 26, [6526] = 58,
        [6527] = 93, [6528] = 5850, [6529] = 5851, [6530] = 5852,
        [6545] = 3606, [6549] = 399, [6550] = 403, [6551] = 400,
        [6552] = 401, [6553] = 402, [6554] = 1332, [6652] = 4392,
        [6653] = 4393, [6654] = 4394, [6655] = 4395, [6656] = 4396,
        [6657] = 4397, [6658] = 4541, [6659] = 4550, [6660] = 4551,
        [6661] = 4552, [6662] = 4553, [6698] = 10001, [6726] = 10002,
        [6727] = 10003, [6728] = 10004, [6729] = 10005, [6730] = 10006,
        [6731] = 10007, [6732] = 10008, [6733] = 10009, [6734] = 10010,
        [6735] = 3058, [6736] = 3059, [6737] = 3060, [6738] = 3061,
        [6739] = 3062, [6740] = 3063, [6771] = 2882, [6772] = 2883,
        [6773] = 2884, [6774] = 2885, [6775] = 2886, [6776] = 2887,
    };

    private static readonly int[] BasicGear = [11,12,13,14,15,16,21,22,23];
    private static readonly Dictionary<uint,(long Item,int Count)[]> Materials = new()
    {
        [6580] = [(7463,1000),(7464,1000)],
        [6585] = [(3033,5000),(3034,5000),(3035,5000),(3036,5000),(3262,5000)],
        [6586] = [(3243,200)],
        [6587] = [(3244,50)],
        [6588] = [(10158124,20)]
    };

    internal static bool Handles(uint id) => Prior.ContainsKey(id) || Materials.ContainsKey(id) ||
        id is >=6565 and <=6568 or 6532 or 6597 or 6581 or 6761 or 6762;

    internal static bool MayOffer(uint id, HashSet<uint> completed) =>
        id is not (6511 or 6514 or 6538) &&
        (!Prior.TryGetValue(id,out uint prior) || completed.Contains(prior));

    internal static uint Remaining(CharRow row, uint id)
    {
        if(id is 6532 or 6597)
        {
            int goal=id==6532?10000:500;
            var node=System.Text.Json.Nodes.JsonNode.Parse(row.StateJson)?["skill_title_"+id];
            return (uint)(goal-(node is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<int>(out int n)?Math.Clamp(n,0,goal):0));
        }
        if (Prior.TryGetValue(id,out uint prior))
            return CharStore.GetCompletedQuests(row).Contains(prior) ? 0u : 1u;
        if (Materials.TryGetValue(id,out var requirements))
        {
            var bag = CharStore.GetInventory(row);
            return (uint)requirements.Sum(r => Math.Max(0L, r.Count -
                bag.Where(x => x.ItemId == r.Item).Sum(x => Math.Min(x.Count,r.Count))));
        }
        if (id is 6761 or 6762)
        {
            int stage = CharStore.GetGrowType(row) >> 4;
            return stage <= 3 && stage >= (id == 6761 ? 1 : 2) ? 0u : 1u;
        }
        if (id == 6581)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            bool Valid(long item,int period,long start) => CharStore.AvatarWornSlot(item)>=0 &&
                period is >=1 and <=3 && Packets.AvatarExpiry(period,start,now).AvatarValue != uint.MaxValue;
            long count = CharStore.GetAvatarInventory(row).Where(a=>Valid(a.ItemId,a.Period,a.PurchasedAt))
                .Sum(a=>Math.Clamp(a.Count,0L,30L));
            count += CharStore.GetWornAvatars(row).Count(a=>a.Slot==CharStore.AvatarWornSlot(a.ItemId) &&
                Valid(a.ItemId,a.Period,a.PurchasedAt));
            return (uint)Math.Max(0,30-count);
        }
        if (id is <6565 or >6568) return 1;
        int[] slots = id switch { 6565=>BasicGear, 6566=>[..BasicGear,18,19], 6567=>[11], _=>[21,22,23] };
        int level = id switch { 6565=>1, 6567=>55, _=>50 };
        int grade = id<6567 ? 2 : 3;
        var worn = CharStore.GetEquipment(row);
        return (uint)slots.Count(slot =>
        {
            var matches = worn.Where(e=>e.EquipSlot==slot).ToArray();
            if (matches.Length!=1) return true;
            uint item = matches[0].ItemId;
            int rarity = EquipmentMetadata.Rarity(item);
            return EquipmentMetadata.WornSlot(item)!=slot || EquipmentMetadata.Level(item)<level ||
                rarity<grade || rarity is 5 or >7;
        });
    }
}

public sealed partial class CharStore
{
    internal CharRow? FinishTitleAchievement(CharRow row, uint id)
    {
        if (!TitleAchievements.Handles(id) || !GetAcceptedQuests(row).Contains(id) ||
            !QuestCatalog.Available(row).Contains(id) || TitleAchievements.Remaining(row,id)!=0) return null;
        var done = GetCompletedQuests(row);
        if (done.Contains(id)) return null;
        var items = QuestRewards.Resolve(row,id,ushort.MaxValue).Items;
        if (items.Count!=1 || items[0].Count!=1) return null;
        long item = items[0].Item;
        if (!TitleBookCatalog.TryFindItem(item,out var cat,out var index) ||
            !TitleBookCatalog.TryGetSlot(cat,index,out var slot) || slot.QuestId!=id) return null;
        string state = row.StateJson;
        if (!OwnsTitle(row,item))
        {
            var book = GetTitleBook(row);
            if (book.Any(t=>t.Category==cat && t.Index==index)) return null;
            book.Add(new TitleBookEntry(cat,index,item));
            state = WithTitleBook(state,book);
        }
        done.Add(id);
        state = WithAcceptedQuests(state,GetAcceptedQuests(row).Where(q=>q!=id).ToList());
        state = WithCompletedQuests(state,done);
        var planned = row with { StateJson = state };
        if (!OwnsTitle(planned,item) || !GetCompletedQuests(planned).Contains(id) ||
            GetAcceptedQuests(planned).Contains(id)) return null;
        return CommitCharacterState(row,state);
    }
}
