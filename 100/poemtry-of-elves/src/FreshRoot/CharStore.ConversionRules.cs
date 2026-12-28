using System;
using System.Linq;
using System.Collections.Generic;

namespace FreshRoot;

internal static partial class EpicChoiceCN
{
    internal static string OzmaOption(long item,bool perfect)
    {
        if (item<=0 || item>uint.MaxValue || !CompoundPool.Contains(OzmaChange.Basic((uint)item))) return null;
        int tier=perfect ? 3 : System.Security.Cryptography.RandomNumberGenerator.GetInt32(1,4);
        return tier.ToString("X2")+"00000000";
    }
    internal static bool ReplaceableOption(long item,string data) =>
        string.IsNullOrEmpty(data) || item is >0 and <=uint.MaxValue && CompoundPool.Contains(OzmaChange.Basic((uint)item)) &&
        data is "0000000000" or "0100000000" or "0200000000" or "0300000000";
}

public sealed partial class CharStore
{
    private static bool AllowedBagPosition(CharRow row,long item,int slot)
    {
        var range=CategoryRange(item);
        return item>0 && slot>=range.Start &&
            slot<=Math.Min(range.End,range.Start+23+GetExpansionExtraSlots(row));
    }
    private static bool LockedInBag(CharRow row,int slot)=>!GearSlotsOpen(row,slot);
    private static bool RegisteredForBuff(CharRow row,int slot)=>
        ProjectSkillSwitch(row).Rows.Any(p=>p.List==0 && p.Slot==slot);

    // Never discard upgrades through a UI that does not transfer them.
    private static bool HasInvestment(CharRow row,int slot,CraftState? c,bool allowRemodel=false) =>
        GetUnsealed(row).ContainsKey(slot) || RegisteredForBuff(row,slot) ||
        (c!=null && (c.Fusion!=null || c.Inherited || c.GrowthUntil!=0 || c.PrivilegeLease!=0 ||
            c.Type!=0 || c.Value!=0 || !allowRemodel && c.Upgrade!=0 || c.Forge!=0 ||
            c.Emblems is {Length:>0} || !string.IsNullOrEmpty(c.Gems) || c.EnchantCard!=0 ||
            c.EnchantStage!=0 || c.Reinforce11!=0 || c.Reinforce12!=0 || c.TitleOption!=0 || c.TitleTable!=0));
}
