using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FreshRoot;

public sealed partial class CharStore
{
    // V34 C64 special-period lines select a voucher by family, never by client slot.
    private static bool RareAvatarSku(uint sku) =>
        sku is >=166000 and <=166999 or >=216000 and <=216999 or >=266000 and <=266999
            or >=316000 and <=316999 or >=366000 and <=366999 or >=416000 and <=416999
            or >=466000 and <=466999 or >=516000 and <=516999 or >=563000 and <=567999
            or >=614000 and <=618999 or >=680000 and <=684999 or >=750000 and <=754999
            or >=850000 and <=854999 or >=950000 and <=954999;

    private static bool VoucherEligible(CharRow row,string text)
    {
        if(row.Level<PvfParse.Int(text,"minimum level",1) || row.Level>PvfParse.Int(text,"maximum level",int.MaxValue) ||
           !EnchantCatalog.JobAllowed(PvfParse.Tokens(PvfParse.Section(text,"usable job")),row.Job))return false;
        var expiry=PvfParse.FirstValue(text,"expiration date");
        return expiry.Length==0 || DateTime.TryParseExact(expiry,"yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)
            && new DateTimeOffset(date,TimeSpan.FromHours(8))>DateTimeOffset.UtcNow;
    }

    private static bool AllowsVoucherAbility(string equip,int ability)
    {
        string choices=PvfParse.Section(equip,"avatar select ability").Trim();
        int shared=PvfParse.Int(equip,"ability case index",-1);
        if(shared>=0)
        {
            if(!PvfResources.TryRead("skill/abilitydatas.dat",out var cases))return false;
            var match=Regex.Match(cases,@"(?ms)^\[ability case\]\s+"+shared+@"\s+(.*?)^\[/ability case\]");
            if(!match.Success)return false;
            choices=match.Groups[1].Value.Trim();
        }
        if(choices.Length==0)return shared<0 && ability is 0 or 255;
        // A skill option has an extra job token. Only match keys at row boundaries.
        var fields=Regex.Matches(choices,@"`[^`]*`|\S+");
        for(int i=0;i<fields.Count;)
        {
            if(!int.TryParse(fields[i++].Value,out int key))return false;
            if(i==fields.Count)return key==ability && ability<255;
            string tag=fields[i++].Value;
            if(!tag.StartsWith("`[",StringComparison.Ordinal))return false;
            i+=tag=="`[SKILL_LEVEL]`" ? 3 : 2;
            if(i>fields.Count)return false;
            if(key==ability && ability<255)return true;
        }
        return false;
    }

    internal static bool ReserveAvatarVoucher(CharRow row,uint sku,long item,int period,int ability,
        Dictionary<int,(long Template,int Uses)> reserved)
    {
        if(period is <1 or >3 || !PvfResources.TryReadByListId("list/equipment.lst",(uint)item,out _,out var equip)
            || !VoucherEligible(row,equip))return false;
        var type=PvfParse.Token(equip,"equipment type");
        if(type is not ("[hat avatar]" or "[hair avatar]" or "[face avatar]" or "[coat avatar]"
            or "[pants avatar]" or "[shoes avatar]" or "[breast avatar]" or "[waist avatar]" or "[skin avatar]"))return false;
        if(!AllowsVoucherAbility(equip,ability))return false;
        int grade=PvfParse.Int(equip,"grade");
        int family=RareAvatarSku(sku)
            ? (period==3 && grade==3 && type!="[skin avatar]" && PvfParse.Int(equip,"rarity")==2 ? 9 : 0)
            : grade switch { 1=>period, 2=>period+3, _=>0 };
        if(family==0)return false;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        foreach(var entry in bag.OrderBy(x=>x.Slot))
        {
            int slot=entry.Slot;
            if(slot is not (>=3 and <=8 or >=65 and <=120) || entry.ItemId is <=0 or >uint.MaxValue
                || EpicLocked(root,slot) || bag.Count(x=>x.Slot==slot)!=1)continue;
            var prior=reserved.GetValueOrDefault(slot);
            if(entry.Count<=prior.Uses || prior.Uses>0 && prior.Template!=entry.ItemId)continue;
            if(!PvfResources.TryReadByListId("list/stackable.lst",(uint)entry.ItemId,out _,out var script)
                || !Regex.IsMatch(PvfParse.Section(script,"stackable type"),@"^\s*`\[avatar gift\]`\s+0\s*$")
                || PvfParse.Int(script,"avatar gift type")!=family || !VoucherEligible(row,script))continue;
            reserved[slot]=(entry.ItemId,prior.Uses+1);
            return true;
        }
        return false;
    }
}
