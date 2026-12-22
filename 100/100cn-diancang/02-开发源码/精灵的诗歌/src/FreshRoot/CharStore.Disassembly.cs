using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private static bool LockedForCraft(JsonObject root, int slot)
    {
        foreach (string name in new[] { "equipment_lock", "inventory_locks", "sort_lock" })
            if (root[name] != null && (root[name] is not JsonObject map || map.ContainsKey(slot.ToString())))
                return true;
        return false;
    }

    // NPC, shortcuts and expert work all use the same inventory transaction.
    // Only an actual self-service request updates the shop and the tutorial.
    public (CharRow Row, List<(ushort Slot,uint ItemId,uint Granted)> Rewards) CommitDisassembly(
        CharRow expected, IReadOnlyList<ushort> slots, IReadOnlyList<(uint ItemId,uint Qty)> rewards,
        bool self = false, int extractor = -1, int experience = 0)
        => CommitDisassemblyWithPieces(expected,slots,rewards,out _,self,extractor,experience);

    internal long EpicPieceBalance(string account,uint material)
    {
        lock(_gate) return _file.AdventureAccounts.GetValueOrDefault(account)?.EpicPieces?.GetValueOrDefault(material) ?? 0;
    }

    internal (CharRow Row, List<(ushort Slot,uint ItemId,uint Granted)> Rewards) CommitDisassemblyWithPieces(
        CharRow expected, IReadOnlyList<ushort> slots, IReadOnlyList<(uint ItemId,uint Qty)> rewards,
        out List<(long Equipment,int Added,long Total)> pieces, bool self, int extractor, int experience)
    {
        pieces = new();
        if (expected == null || slots.Count == 0 || slots.Distinct().Count() != slots.Count ||
            rewards.Count is 0 or > 255 || (self && extractor >= 0)) return (null,null);
        var inv = GetInventory(expected);
        var root = JsonNode.Parse(expected.StateJson)!.AsObject();
        int end = Math.Min(64, 40 + GetExpansionExtraSlots(expected));
        var craft = GetCraftState(expected);
        if (slots.Any(slot => craft.TryGetValue(slot, out var state) && (state.NoDisassembly || state.Fusion!=null) &&
            inv.Any(i => i.Slot == slot && i.ItemId == state.Item))) return (null,null);
        if (slots.Any(slot => slot < 9 || slot > end || LockedForCraft(root, slot) ||
            inv.Count(i => i.Slot == slot) != 1 ||
            !inv.Any(i => i.Slot == slot && i.Count == 1 && i.ItemId > 0 && i.ItemId <= uint.MaxValue &&
                EquipmentMetadata.Rarity(i.ItemId) >= 0))) return (null,null);

        if (self)
        {
            if (ExpertJobs.Current(expected) != 3 || root["expert_job"] is not JsonObject job) return (null,null);
            int uses = job["durability"]?.GetValue<int>() ?? 0;
            if (uses < slots.Count) return (null,null);
            job["durability"] = uses - slots.Count;
        }
        if (extractor >= 0 && (LockedForCraft(root, extractor) || slots.Any(slot => slot == extractor) ||
            inv.Count(i => i.Slot == extractor) != 1 ||
            !inv.Any(i => i.Slot == extractor && i.Count == 1 && ExpertJobs.CanExtract(expected,i.ItemId))))
            return (null,null);

        // Keep the original instance until all normal costs and rewards are validated.
        var inputs = extractor < 0 && !PostgresUp
            ? inv.Where(i => slots.Contains((ushort)i.Slot) && i.Slot is >=9 and <=64 &&
                EpicPieceCN.Material(i.ItemId)!=0).Select(i=>i.ItemId).ToArray()
            : Array.Empty<long>();
        inv.RemoveAll(i => i.Slot is >= 9 and <= 64 && slots.Contains((ushort)i.Slot));
        var result = new List<(ushort,uint,uint)>();
        foreach (var r in rewards)
        {
            if (r.ItemId == 0 || r.Qty is 0 or > int.MaxValue ||
                !PlaceInBag(expected, inv, r.ItemId, r.Qty, out var grant)) return (null,null);
            result.Add((checked((ushort)grant.Slot),r.ItemId,r.Qty));
        }

        foreach (ushort slot in slots)
            if (!ClearBagPosition(root, expected, slot, false)) return (null,null);
        if (self || extractor >= 0) ExpertJobs.Progress(root, expected, experience, self);
        // titlebook_1_specific05: one receipt, five alternative colors.
        // Count only new grants of the same color. Extraction is not disassembly.
        if (extractor < 0 && rewards.Where(r=>r.ItemId is >=3033 and <=3036 or 3262)
                .GroupBy(r=>r.ItemId).Any(g=>g.Sum(r=>(long)r.Qty)>=50))
            TitleBook.Advance(expected,root,6537);
        var state = WriteReceivedItems(expected, root.ToJsonString(), inv);
        if (state == null) return (null,null);
        // Count the accepted input slots exactly once, irrespective of the
        // number of materials returned. The pass excludes extraction.
        var awarded = new List<(long Equipment,int Added,long Total)>();
        var saved = CommitWithPassFact(expected,17,extractor<0 ? slots.Count : 0,()=>
        {
            bool journey = !PostgresUp && expected.Level>=1 && ActivitySwitches.Enabled(389);
            if(!journey && inputs.Length==0)
                return CommitCharacterState(expected,state);
            lock(_gate)
            {
                var data=AdventureData(expected.AccountId);
                if(journey)
                {
                    if(data.JourneyDismantled<0 || data.JourneyDismantled>long.MaxValue-slots.Count)return null;
                    data=data with {JourneyDismantled=data.JourneyDismantled+slots.Count};
                }
                if(inputs.Length!=0)
                {
                    // CN100 disjoint.etc [epicpiece disjoint result]. Account collection
                    // and bag changes have one durable commit. Extraction awards no pieces.
                    var next=new Dictionary<uint,long>(data.EpicPieces??new());
                    foreach(var group in inputs.GroupBy(x=>x))
                    {
                        uint material=EpicPieceCN.Material(group.Key);
                        long before=next.GetValueOrDefault(material);
                        int added=group.Sum(_=>Random.Shared.Next(90,111));
                        if(before<0 || before>long.MaxValue-added)return null;
                        next[material]=before+added;
                        awarded.Add((group.Key,added,before+added));
                    }
                    data=data with {EpicPieces=next};
                }
                return CommitTeamAndCharacter(expected,data,state,expected.Level);
            }
        });
        if(saved!=null) pieces=awarded;
        return (saved, saved == null ? null : result);
    }

    internal long JourneyDismantledTotal(string account)
    {
        lock(_gate)return _file.AdventureAccounts.GetValueOrDefault(account)?.JourneyDismantled ?? 0;
    }
}
