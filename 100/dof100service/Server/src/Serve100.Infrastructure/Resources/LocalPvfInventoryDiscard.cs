using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfInventoryDiscard
{
    private static readonly Regex Restriction=new(@"(?im)^\[/?[^\]\r\n]*(?:delet|discard|drop|quest|lock|period|expir|contract)[^\]\r\n]*\]");
    // Narrow server policy: ordinary free equipment, potions and materials.
    // Any deletion/drop restriction or unknown lifecycle remains unsupported;
    // no request can grant permission to destroy a quest or special asset.
    internal static LocalInventoryDiscardDefinition? Parse(LocalItemTemplate template,string text)
    {
        if(template.FateCollection || template.AccountCommonInventory || template.CashPackage || template.CashPackageReward
            || template.PvfGiftItem || template.AccountAfterFirstTrade || template.InitialSealed
            || template.ResourceExpiration is not null || template.RelativeLifetimeSeconds!=0 || template.DailyDeletion || template.WeeklyDeletionDay is not null
            || template.Kind==LocalItemKind.Stackable && template.FirstBagSlot is not (65 or 121)
            || CommerceResourceTexts.Section(text,"attach type").Trim()!="`[free]`"
            || Restriction.IsMatch(text))return null;
        return new(template.TemplateId,template.ResourceHash);
    }
}
