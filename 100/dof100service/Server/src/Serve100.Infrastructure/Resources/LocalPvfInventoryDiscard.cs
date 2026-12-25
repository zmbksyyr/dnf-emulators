using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfInventoryDiscard
{
    private static readonly Regex Restriction=new(@"(?i)delet|discard|drop|quest|lock|period|expir|contract");
    // Disposal is independent of acquisition, binding and a future expiry.
    // Only complete ordinary bag instances enter this path; explicit deletion
    // restrictions and unknown lifecycle fields still do not grant permission.
    internal static LocalInventoryDiscardDefinition? Parse(LocalItemTemplate template,string text)
    {
        if(template.FateCollection || template.AccountCommonInventory || template.PetConsumable
            || template.Kind==LocalItemKind.Stackable && template.FirstBagSlot is not (65 or 121))return null;
        // 单次交易后转账号绑定的券不另写 attach type。只接受与实例一致的已解析规则。
        string attach=CommerceResourceTexts.Section(text,"attach type").Trim();
        if(attach is not ("`[free]`" or "`[account]`")
            && !BoundConsumable(template,text,attach)
            && !(attach.Length==0 && template is {Kind:LocalItemKind.Stackable,PvfGiftItem:true,AccountAfterFirstTrade:true}
                && CommerceResourceTexts.Section(text,"trade limit").Trim()=="1 `[account]`"))return null;
        foreach(Match field in Regex.Matches(text,@"(?im)^\[/?([^\]\r\n]+)\]"))
        {
            string name=field.Groups[1].Value.ToLowerInvariant();
            // 任务经验药的加成是使用效果，不是任务道具或删除限制。
            if(template.FirstBagSlot==65&&name is "quest exp bonus rate" or "quest exp bonus rate limit level")continue;
            if(name=="expiration date" && template.ResourceExpiration is not null
                || name=="usable period" && template.RelativeLifetimeSeconds>0
                || name=="daily delete item" && template.DailyDeletion
                || name=="weekly delete item" && template.WeeklyDeletionDay is not null
                || name=="fatiguetime monthly delete" && template.FatigueTimeMonthlyDeletion)continue;
            if(Restriction.IsMatch(name))return null;
        }
        return new(template.TemplateId,template.ResourceHash);
    }

    // Native C18 removes ordinary items; it does not transfer them. Restrict this
    // distinction to observed bag consumables. [trade delete] is a different policy.
    private static bool BoundConsumable(LocalItemTemplate template,string text,string attach)
    {
        if(attach is not ("`[trade]`" or "`[trade limit]`")
            || template is not {TemplateId:>2,Kind:LocalItemKind.Stackable,FirstBagSlot:65,LastBagSlot:120,AccountAfterFirstTrade:false}
            || Regex.Matches(text,@"(?im)^\[attach type\]").Count!=1)return false;
        string type=CommerceResourceTexts.Section(text,"stackable type").Trim();
        if(type is not ("`[etc]` 1" or "`[etc]` 8" or "`[waste]` 0" or "`[waste]` 1" or "`[waste]` 4" or "`[town and dungeon]` 0"
            or "`[booster]` 0" or "`[booster selection]` 0"))return false;
        if(Regex.IsMatch(text,@"(?im)^\[trade limit\]"))return false;
        int maxima=Regex.Matches(text,@"(?im)^\[trade limit max\]").Count;
        return attach=="`[trade]`"?maxima==0:maxima==1 && CommerceResourceTexts.Section(text,"trade limit max").Trim()=="1";
    }
}

public sealed partial class LocalPvfItemTemplates
{
    public (LocalItemTemplate? Template,LocalInventoryDiscardDefinition? Permission) ResolveDiscard(LocalItemTemplate saved)
    {
        uint id=saved.TemplateId;
        var prepared=Get(id);
        if(prepared!=null && LocalItemRules.SameBoxSourceTemplate(saved,prepared))return (prepared,GetDiscard(id));
        // A previous session may have granted an intact consumable without its
        // parent box, or kept a separate ordinary template for this same ID.
        // Rebuild only the matching acquisition shape, never change the shop,
        // use or grant catalogs and never trust a different resource revision.
        if(saved is not {Kind:LocalItemKind.Stackable,FirstBagSlot:65,LastBagSlot:120}
            || prepared!=null && prepared.ResourceHash!=saved.ResourceHash)return (prepared,null);
        try
        {
            if(_resources.TryResolve("stackable",id) is not {} path)return (null,null);
            string hash=_resources.Hash(path);
            if(hash!=saved.ResourceHash)return (null,null);
            string text=_resources.Text(path);
            var current=saved.PvfGiftItem?ParseGm(id,false,text,hash):Parse(id,false,text,hash);
            if(current is null || !LocalItemRules.SameBoxSourceTemplate(saved,current))return (current,null);
            return (current,LocalPvfInventoryDiscard.Parse(current,text));
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or OverflowException)
        {return (null,null);}
    }
}
