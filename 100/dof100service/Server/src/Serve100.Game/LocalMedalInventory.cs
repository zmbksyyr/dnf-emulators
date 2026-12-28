namespace Serve100.Game;

// Inventory 38: medals and their stackable gems use separate 56-slot partitions.
public static class LocalMedalInventory
{
    public const byte Location=38;
    public const ushort FirstSlot=0,LastSlot=55;
    public const ushort FirstGemSlot=56,LastGemSlot=111;
    public static bool IsMedal(LocalItemTemplate template)
        =>template is {Kind:LocalItemKind.Equipment,WornSlotIsNative:true,WornSlot:32};
    // The 52 stackable/flaggem entries in this PVF. Old unclaimed mail still carries
    // a frozen consumable interval; resolve its destination without rewriting receipts.
    public static bool GemId(uint id)=>id is >=90000 and <=90123 && id%10<=3;
    public static bool IsGem(LocalItemTemplate template)=>template.Kind==LocalItemKind.Stackable
        && (template is {FirstBagSlot:FirstGemSlot,LastBagSlot:LastGemSlot}
            || GemId(template.TemplateId) && template is {FirstBagSlot:65,LastBagSlot:120,PvfGiftItem:true,StackLimit:1000});
    public static bool Dedicated(LocalItemTemplate template)=>IsMedal(template)||IsGem(template);
    public static bool Slot(LocalItemTemplate template,ushort slot)=>slot<=LastSlot?IsMedal(template):slot<=LastGemSlot&&IsGem(template);
    // Keep historical template metadata and receipts intact. The native
    // destination is derived here, not from their old ordinary-bag interval.
    public static bool GrantDestination(LocalItemTemplate template,byte location,ushort slot)
        =>location==Location&&Slot(template,slot)
            ||location==0&&LocalSharedMaterialRules.GrantSlot(template,slot);
}
