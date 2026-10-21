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
            || template.Kind==LocalItemKind.Stackable && template.FirstBagSlot is not (65 or 121)
            || CommerceResourceTexts.Section(text,"attach type").Trim() is not ("`[free]`" or "`[account]`"))return null;
        foreach(Match field in Regex.Matches(text,@"(?im)^\[/?([^\]\r\n]+)\]"))
        {
            string name=field.Groups[1].Value.ToLowerInvariant();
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
