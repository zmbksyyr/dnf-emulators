using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfGiftUsagePolicies
{
    // 冷却由客户端自己计时；服务端只执行 PVF 写明的次数限制和累计奖励。
    internal static LocalGiftBoxUsagePolicy? Parse(IReadOnlyList<GiftResourceScript.Field> fields,
        Func<uint,uint,string?,LocalGiftBoxReward> resolve)
    {
        string Last(string name)=>fields.LastOrDefault(f=>f.Name==name)?.Value??"";
        uint Number(string name)=>uint.TryParse(Last(name),NumberStyles.None,CultureInfo.InvariantCulture,out uint value)?value:0;
        bool consume=!fields.Any(f=>f.Name=="impossible contents"&&f.Value.Contains("`delete booster`",StringComparison.Ordinal));
        uint daily=Number("total usable count"),weekly=Number("total weekly usable count"),accumulated=Number("total accumulated usable count");
        byte reset=fields.Any(f=>f.Name=="total weekly usable count reset day")&&Number("total weekly usable count reset day") is <=6 and var day?(byte)day:(byte)4;
        var rewards=LocalPvfGiftBoxCatalog.Tuples(GiftResourceScript.Numbers(Last("total accumulated usable count reward")),3)
            .Where(row=>row[0] is >0 and <=uint.MaxValue&&LocalPvfGiftBoxCatalog.Identity(row[1])&&row[2] is >0 and <=uint.MaxValue)
            .GroupBy(row=>(uint)row[0]).OrderBy(group=>group.Key)
            .Select(group=>new LocalGiftBoxAccumulatedReward(group.Key,group.Select(row=>resolve((uint)row[1],(uint)row[2],null)).ToImmutableArray()))
            .ToImmutableArray();
        return consume&&daily==0&&weekly==0&&accumulated==0&&rewards.IsEmpty?null
            :new(consume,0,daily,weekly,reset){AccumulatedLimit=accumulated,AccumulatedRewards=rewards};
    }
}
