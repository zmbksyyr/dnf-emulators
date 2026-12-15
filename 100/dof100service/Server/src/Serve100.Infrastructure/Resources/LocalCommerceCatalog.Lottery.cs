using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

// 商务目录：抽奖定义的查询与预加载。
public sealed partial class LocalCommerceCatalog:ILocalLotteryCatalog
{
    private LocalPvfLotteryCatalog? _lottery;
    public LocalLotteryDefinition? FindLottery(uint template)=>_lottery?.FindLottery(template);
    public IReadOnlyDictionary<uint,string> LotteryUnavailable=>_lottery?.Unavailable??System.Collections.Immutable.ImmutableDictionary<uint,string>.Empty;
    public int PrepareLottery(IEnumerable<uint> roots,LocalPvfItemTemplates? items=null)
    {
        _lottery??=new(_resources);int count=_lottery.Prepare(LocalLotterySourceSnapshot.Ids.Concat(roots));
        items?.RegisterGiftTemplates(_lottery.Templates);return count;
    }
}
