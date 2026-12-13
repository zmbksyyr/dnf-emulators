namespace Serve100.Game;

// Native equipment kind32 selects inventory38. The verified medal search uses
// its first56 slots; acquisition into the remaining partition is not enabled.
public static class LocalMedalInventory
{
    public const byte Location=38;
    public const ushort FirstSlot=0,LastSlot=55;
    public static bool IsMedal(LocalItemTemplate template)
        =>template is {Kind:LocalItemKind.Equipment,WornSlotIsNative:true,WornSlot:32};
    public static bool Slot(ushort slot)=>slot<=LastSlot;
    // Keep historical template metadata and receipts intact. The native
    // destination is derived here, not from their old ordinary-bag interval.
    public static bool GrantDestination(LocalItemTemplate template,byte location,ushort slot)
        =>location==Location&&IsMedal(template)&&Slot(slot)
            ||location==0&&LocalSharedMaterialRules.GrantSlot(template,slot);
}
