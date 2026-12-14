using Serve100.Game;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private LocalPvfGiftBoxCatalog? _giftBoxes;
    private readonly object _giftBoxGate=new();
    public LocalGiftBoxDefinition? FindGiftBox(uint template)=>_giftBoxes?.Get(template);
    private ImmutableDictionary<uint,LocalGiftSpecialProduct> _gmSpecialItems=ImmutableDictionary<uint,LocalGiftSpecialProduct>.Empty;
    private long _gmSpecialBytes;
    private ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>? _gmAbilityCases;
    public LocalGiftSpecialProduct? FindGmSpecialItem(uint template)=>_gmSpecialItems.GetValueOrDefault(template)??_giftBoxes?.GetSpecialProduct(template);
    public void PrepareGmSpecialItem(uint template)
    {
        if(_gmSpecialItems.ContainsKey(template))return;
        string path=_resources.Resolve("equipment",template),text=_resources.Text(path);
        if(new GiftResourceScript(text).Fields.Any(f=>f.Name=="ability case index"))
            _gmAbilityCases??=LocalCashAvatarCatalog.ParseAbilityCases(_resources.Text("skill/abilitydatas.dat"));
        var product=LocalPvfGmSpecialResources.Parse(template,text,_resources.Hash(path),_gmAbilityCases);
        int bytes=JsonSerializer.SerializeToUtf8Bytes(product).Length;
        if(_gmSpecialItems.Count>=32768||_gmSpecialBytes+bytes>16*1024*1024)throw new InvalidDataException("GM special catalog exceeds its prepared item budget");
        _gmSpecialItems=_gmSpecialItems.SetItem(template,product);_gmSpecialBytes+=bytes;
    }
    public LocalQuestTicketDefinition? FindQuestTicket(uint template)=>_giftBoxes?.Tickets.GetValueOrDefault(template);
    public LocalLevel100CapsuleDefinition? FindLevel100Capsule()=>_giftBoxes?.Level100Capsule;
    public LocalLevel100CapsuleDefinition? FindLevelCapsule(uint template)=>_giftBoxes?.GetLevelCapsule(template);
    public LocalClassTicketDefinition? FindClassTicket(uint template)=>_giftBoxes?.GetClassTicket(template);
    public IReadOnlyDictionary<uint,string> GiftBoxUnavailableReasons=>_giftBoxes?.UnavailableReasons
        ??System.Collections.Immutable.ImmutableDictionary<uint,string>.Empty;
    private bool _contractsScanned;
    // A box acquired after startup (storage/quest/another gift pool) is not part of
    // the frozen startup root set. Its row is still the authoritative resource; parse
    // this single template on demand instead of misrouting it to the fixed-package
    // owner. The prepare gate is idempotent and keeps each failure reason.
    public LocalGiftBoxDefinition? EnsureGiftBox(uint template)
    {
        if(FindGiftBox(template) is {} prepared)return prepared;
        lock(_giftBoxGate)
        {
            if(FindGiftBox(template) is {} cached)return cached;
            if(_giftBoxes?.UnavailableReasons.ContainsKey(template)==true)return null;
            PrepareGiftBoxes([template]);
            return FindGiftBox(template);
        }
    }
    public int PrepareGiftBoxes(IEnumerable<uint> roots,LocalPvfItemTemplates? items=null)
    {
        lock(_giftBoxGate)
        {
            _giftBoxes??=new(_resources);
            int count=_giftBoxes.Prepare(roots);
            // 礼包根集不一定覆盖全部契约礼包；直接扫 stackable/cash 契约定义把映射登记齐全。
            if(!_contractsScanned){_contractsScanned=true;LocalPvfContractResources.Scan(_resources);}
            items?.RegisterGiftTemplates(_giftBoxes.Templates.Values);
            return count;
        }
    }
    public IEnumerable<uint> GiftTemplateIds=>_giftBoxes?.TemplateIds??[];
    private IEnumerable<uint> GiftSpecialTemplateIds=>_giftBoxes?.SpecialProducts.Select(product=>product.Template.TemplateId)??[];
}
