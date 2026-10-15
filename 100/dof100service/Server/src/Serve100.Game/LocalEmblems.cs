namespace Serve100.Game;

// Native100 emblem-page capacity is a fixed72, independent of ordinary bag expansion.
public static class LocalEmblemRules
{
    public static bool IsTemplateId(uint id)=>id is >=2500000 and <=2500004 or >=2510000 and <=2510004
        or >=2520000 and <=2520004 or >=2530000 and <=2530004;
    public static bool IsEmblem(LocalItemTemplate template)=>(IsTemplateId(template.TemplateId)||template.PvfGiftItem)&&template.Kind==LocalItemKind.Stackable
        &&template.FirstBagSlot==289&&template.LastBagSlot==360;
}
