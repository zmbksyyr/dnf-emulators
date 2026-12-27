using System;
using System.Linq;
using System.Collections.Generic;
namespace FreshRoot;
public sealed partial class CharStore
{
    // PVF etc/sptable.etc: one TP per level 50 through 100 inclusive.
    public static int AvailableTp(CharRow row) {
        if(row==null)return 0;int spent=0;
        foreach(var pair in GetSkills(row)) {var d=SkillBranches.Get(row.Job,pair.Key,GetGrowType(row));if(d?.UsesTp==true)for(int r=1;r<=pair.Value.Level;r++)spent+=SkillCatalog.Cost(d,r);}
        return Math.Max(0,Math.Clamp(row.Level-49,0,51)+(GetCompletedQuests(row).Contains(2674u)?2:0)-spent);
    }
    // DIAG fix5-seal / fix5-repair: canonical seal + durability keys.
    // Bag = bare bag slot, worn = 65536 + worn slot. Display reads
    // 65536 + EquipSlot (Packets.cs). Legacy bare worn keys (pre-login
    // seals, e.g. 11/13/14/15/16) migrate to the bag slot on first
    // unequip. Never steal a legacy worn seal when equipping from a bag
    // slot whose number coincides with a worn slot (the 12-collision:
    // equipping the necklace from bag 12 moved the shoulder seal to
    // 65557). Swap-safe: sources are deleted first, destinations are
    // written from the snapshot, so bag->key and key->bag never clobber.
    public CharRow CommitEquipmentMove(CharRow expected,IReadOnlyList<(int EquipSlot,uint ItemId)> equipment,List<(int Slot,long ItemId,long Count)> inventory,int bag,int worn) {
        string state=WithInventory(WithEquipment(expected.StateJson,equipment),inventory);
        var records=GetUnsealed(expected);
        var dur=GetDurability(expected);
        int key=65536+worn;
        var oldWorn=new HashSet<int>(GetEquipment(expected).Select(e=>e.EquipSlot));
        // A real item in the source bag owns its bare-key record. A worn
        // slot with the same number is a separate namespace.
        bool sourceBagExists=GetInventory(expected).Any(i=>i.Slot==bag);
        bool bagIsLegacyWorn=oldWorn.Contains(bag)&&!sourceBagExists;
        // Equip: bag seal -> worn key, unless the bare bag key is a legacy worn seal.
        bool moveBagToKey=records.TryGetValue(bag,out var bagSeal)&&!bagIsLegacyWorn;
        // Unequip: worn seal -> bag. Prefer 65536+worn; legacy fallback bare worn.
        bool moveKeyToBag=false;bool legacyWornKey=false;
        (byte Count,byte[] Ids,byte[] W1,byte[] W2) wornSeal=default;
        if(records.TryGetValue(key,out var w)){moveKeyToBag=true;wornSeal=w;}
        else if(records.TryGetValue(worn,out var lw)&&oldWorn.Contains(worn)&&!GetInventory(expected).Any(i=>i.Slot==worn)){moveKeyToBag=true;legacyWornKey=true;wornSeal=lw;}
        if(moveBagToKey)state=WithoutUnsealed(state,bag);
        if(moveKeyToBag)state=WithoutUnsealed(state,legacyWornKey?worn:key);
        if(moveBagToKey)state=WithUnsealed(state,key,bagSeal.Count,bagSeal.Ids,bagSeal.W1,bagSeal.W2);
        if(moveKeyToBag)state=WithUnsealed(state,bag,wornSeal.Count,wornSeal.Ids,wornSeal.W1,wornSeal.W2);
        // Durability follows the item on the same canonical keys.
        bool moveDurBagToKey=dur.TryGetValue(bag,out var bagDur)&&!bagIsLegacyWorn;
        bool moveDurKeyToBag=false;bool legacyDurWornKey=false;int wornDur=0;
        if(dur.TryGetValue(key,out var dw)){moveDurKeyToBag=true;wornDur=dw;}
        else if(dur.TryGetValue(worn,out var ldw)&&oldWorn.Contains(worn)&&!GetInventory(expected).Any(i=>i.Slot==worn)){moveDurKeyToBag=true;legacyDurWornKey=true;wornDur=ldw;}
        if(moveDurBagToKey)state=WithoutDurability(state,bag);
        if(moveDurKeyToBag)state=WithoutDurability(state,legacyDurWornKey?worn:key);
        if(moveDurBagToKey)state=WithDurability(state,key,bagDur);
        if(moveDurKeyToBag)state=WithDurability(state,bag,wornDur);
        state=MoveCraftRecords(state,bag,key,true);
        var incoming=equipment.FirstOrDefault(x=>x.EquipSlot==worn).ItemId;
        var outgoing=GetEquipment(expected).FirstOrDefault(x=>x.EquipSlot==worn).ItemId;
        if(AmalgamationCN.NeedsBinding(incoming) || AmalgamationCN.NeedsBinding(outgoing))
        {
            var root=System.Text.Json.Nodes.JsonNode.Parse(state).AsObject();
            if(AmalgamationCN.NeedsBinding(incoming) && !MarkWornBinding(root,key,incoming) ||
               AmalgamationCN.NeedsBinding(outgoing) && !MarkWornBinding(root,bag,outgoing))return null;
            state=root.ToJsonString();
        }
        return CommitCharacterState(expected,state);
    }
}
