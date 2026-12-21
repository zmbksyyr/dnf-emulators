using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog:ILocalLotteryCatalog
{
    private LocalPvfLotteryCatalog? _lottery;
    public LocalLotteryDefinition? FindLottery(uint template)=>LotteryFor(template)?.FindLottery(template);
    public LocalGoldPotDefinition? FindGoldPot(uint template)=>LotteryFor(template)?.FindGoldPot(template);
    private LocalPvfLotteryCatalog? LotteryFor(uint id)
    {
        if(_useItems is not {} items)return _lottery;
        lock(_giftBoxGate)
        {
            if(_lottery?.Prepared(id)==true||ClassifyUse(id)!=UseKind.Lottery)return _lottery;
            _lottery??=new(_resources);
            _lottery.Prepare([id]);
            var missing=_lottery.Dependencies(id).DistinctBy(item=>item.TemplateId).Where(item=>items.Get(item.TemplateId) is null).ToArray();
            if(missing.Length!=0)items.RegisterGiftTemplates(missing);
            return _lottery;
        }
    }
    public IReadOnlyDictionary<uint,string> LotteryUnavailable=>_lottery?.Unavailable??System.Collections.Immutable.ImmutableDictionary<uint,string>.Empty;
    public IReadOnlyDictionary<uint,string> GoldPotUnavailable=>_lottery?.GoldPotUnavailable??System.Collections.Immutable.ImmutableDictionary<uint,string>.Empty;
    public int PrepareLottery(IEnumerable<uint> roots,LocalPvfItemTemplates? items=null)
    {
        lock(_giftBoxGate)
        {
            _lottery??=new(_resources);int count=_lottery.Prepare(LocalGoldPotSourceSnapshot.Ids.Concat(LocalLotterySourceSnapshot.Ids).Concat(roots));
            items?.RegisterGiftTemplates(_lottery.Templates);
            if(items is not null){_useItems=items;items.BindUses(this);}
            return count;
        }
    }
}
