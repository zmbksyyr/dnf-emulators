using Serve100.Game;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private LocalPvfGiftBoxCatalog? _giftBoxes;
    private readonly object _giftBoxGate=new();
    private LocalPvfItemTemplates? _useItems;
    private enum UseKind { Other,Gift,Lottery }
    private readonly ResourceReadCache<uint,UseKind> _lateUses=new(2048,2048,1,static _=>1);
    private UseKind ClassifyUse(uint id)=>_lateUses.Get(id,()=>
    {
        if(_resources.TryResolve("stackable",id) is not {} path)return UseKind.Other;
        string text=_resources.Text(path);
        var script=new GiftResourceScript(text);
        if(script.Fields.Any(f=>f.Name=="stackable type"&&f.Value is "`[upgradable legacy]` 0" or "`[upgradable legacy]` 1"))
            return UseKind.Lottery;
        return LocalPvfGiftBoxCatalog.IsUseSource(script,text)?UseKind.Gift:UseKind.Other;
    });
    public LocalGiftBoxDefinition? FindGiftBox(uint template)=>_giftBoxes?.Get(template);
    private ImmutableDictionary<uint,LocalGiftSpecialProduct> _gmSpecialItems=ImmutableDictionary<uint,LocalGiftSpecialProduct>.Empty;
    private long _gmSpecialBytes;
    private readonly object _gmSpecialGate=new();
    private ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>? _gmAbilityCases;
    public LocalGiftSpecialProduct? FindGmSpecialItem(uint template)=>_gmSpecialItems.GetValueOrDefault(template)??_giftBoxes?.GetSpecialProduct(template);
    public void PrepareGmSpecialItem(uint template){lock(_gmSpecialGate)PrepareGmSpecialCore(template);}
    private void PrepareGmSpecialCore(uint template)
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
        if(_giftBoxes?.UnavailableReasons.ContainsKey(template)==true)return null;
        PrepareGrantedItem(template,_useItems);
        return FindGiftBox(template);
    }
    // The web/mail GM and in-game GM share this per-catalog gate. Register only
    // the newly visited dependency graph, never every previous gift or lottery.
    public uint[] PrepareGrantedItem(uint id,LocalPvfItemTemplates? items)
    {
        lock(_giftBoxGate)
        {
            var kind=ClassifyUse(id);
            if(kind==UseKind.Other||kind==UseKind.Lottery&&_lottery?.Prepared(id)==true)return [id];
            _giftBoxes??=new(_resources);
            HashSet<uint> added=kind==UseKind.Lottery?[id]:_giftBoxes.PrepareAdditional(id);
            if(added.Count==0)return [id];
            var dependencies=new Dictionary<uint,LocalItemTemplate>();
            foreach(uint candidate in added)
            {
                if(_giftBoxes.Templates.TryGetValue(candidate,out var item))dependencies[candidate]=item;
                if(ClassifyUse(candidate)!=UseKind.Lottery)continue;
                _lottery??=new(_resources);
                _lottery.Prepare([candidate]);
                foreach(var dependency in _lottery.Dependencies(candidate))dependencies[dependency.TemplateId]=dependency;
            }
            if(items is not null)
            {
                var missing=dependencies.Values.Where(t=>items.Get(t.TemplateId) is null).ToArray();
                if(missing.Length!=0)items.RegisterGiftTemplates(missing);
            }
            return dependencies.Keys.Append(id).Distinct().ToArray();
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
            if(items is not null){_useItems=items;items.BindUses(this);}
            return count;
        }
    }
    public IEnumerable<uint> GiftTemplateIds=>_giftBoxes?.TemplateIds??[];
    private IEnumerable<uint> GiftSpecialTemplateIds=>_giftBoxes?.SpecialProducts.Select(product=>product.Template.TemplateId)??[];
}
