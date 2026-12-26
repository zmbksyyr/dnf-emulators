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
        // C18 只移除自己的物品，不发生交易。绑定、封装、可交易次数及使用子类型都不是删除许可。
        if(CommerceResourceTexts.Section(text,"attach type").Trim()=="`[trade delete]`")return null;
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
