using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private LocalPvfGiftBoxCatalog? _giftBoxes;
    public LocalGiftBoxDefinition? FindGiftBox(uint template)=>_giftBoxes?.Get(template);
    public LocalGiftSpecialProduct? FindGmSpecialItem(uint template)=>_giftBoxes?.GetSpecialProduct(template);
    public void PrepareGmSpecialItem(uint template)
    {
        _giftBoxes??=new(_resources);
        _giftBoxes.PrepareSpecialProduct(template);
    }
    public LocalQuestTicketDefinition? FindQuestTicket(uint template)=>_giftBoxes?.Tickets.GetValueOrDefault(template);
    public LocalLevel100CapsuleDefinition? FindLevel100Capsule()=>_giftBoxes?.Level100Capsule;
    public LocalLevel100CapsuleDefinition? FindLevelCapsule(uint template)=>_giftBoxes?.GetLevelCapsule(template);
    public IReadOnlyDictionary<uint,string> GiftBoxUnavailableReasons=>_giftBoxes?.UnavailableReasons
        ??System.Collections.Immutable.ImmutableDictionary<uint,string>.Empty;
    public int PrepareGiftBoxes(IEnumerable<uint> roots,LocalPvfItemTemplates? items=null)
    {
        _giftBoxes??=new(_resources);
        int count=_giftBoxes.Prepare(roots);
        items?.RegisterGiftTemplates(_giftBoxes.Templates.Values);
        return count;
    }
    public IEnumerable<uint> GiftTemplateIds=>_giftBoxes?.TemplateIds??[];
    private IEnumerable<uint> GiftSpecialTemplateIds=>_giftBoxes?.SpecialProducts.Select(product=>product.Template.TemplateId)??[];
}
