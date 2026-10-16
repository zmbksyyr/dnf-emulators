namespace Serve100.Game;

/// <summary>The six native consumable positions share list0 and the same real item UID.</summary>
public static class LocalItemQuickSlots
{
    public static bool Slot(ushort slot)=>slot is >=3 and <=8;
    // Existing ordinary65..120 templates are the admitted plain consumables.
    // Special boxes/lifetimes and the dedicated unlimited communicator keep
    // their own source contracts; moving them here is not implied by this fix.
    public static bool Eligible(LocalItemTemplate template)=>template.Kind==LocalItemKind.Stackable
        &&template.FirstBagSlot==65&&template.LastBagSlot==120
        &&!template.CashPackage&&!template.CashPackageReward&&!template.PvfGiftItem
        &&!template.FateCollection&&!template.AccountCommonInventory
        &&template.TemplateId!=LocalCommunicatorRules.ItemId;
    public static bool InventorySlot(LocalItemTemplate template,ushort slot)
        =>slot>=template.FirstBagSlot&&slot<=template.LastBagSlot || Slot(slot)&&Eligible(template);
    public static bool OpenInventory(LocalItemAsset row,LocalAssetsSnapshot assets)=>row.Location==0
        &&(Slot(row.Slot)&&Eligible(row.Template)
            ||row.Slot>=row.Template.FirstBagSlot&&row.Slot<=LocalItemRules.BagLastSlot(row,assets));
}
