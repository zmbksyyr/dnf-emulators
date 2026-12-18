using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Dnf100.Multiplayer.Raids;

internal sealed record RaidRewardItem100(int Template,int Quantity);
internal sealed record RaidRewardCurrency100(int Template,int Quantity,int AccountLimit,int CharacterLimit);
internal sealed record RaidPlannedReward100(NativeTradeSelection Owner,int Container,int CardStyle,
    RaidRewardItem100[] Items,RaidRewardCurrency100? Currency);

internal static class RaidRewardPools100
{
    internal sealed record Choice(int Template,int Weight,int Quantity);
    internal sealed record Pool(ImmutableArray<Choice> Outcomes,int Weight);

    internal static RaidRewardItem100[] DrawItems(ImmutableArray<Pool> pools)=>
        pools.Select(pool=>Pick(pool.Outcomes,pool.Weight,row=>row.Weight))
            .GroupBy(row=>row.Template).OrderBy(group=>group.Key)
            .Select(group=>new RaidRewardItem100(group.Key,group.Sum(item=>item.Quantity))).ToArray();

    internal static T Pick<T>(ImmutableArray<T> rows,int total,Func<T,int> weight)
    {
        int roll=RandomNumberGenerator.GetInt32(total);
        foreach(var row in rows)
        {
            roll-=weight(row);
            if(roll<0)return row;
        }
        throw new InvalidDataException("CN100 raid reward weight exceeds its table");
    }

    internal static ImmutableArray<Pool> ReadPools(IReadOnlyList<RaidResourceToken> item)
    {
        int start=Unique(item,"[booster info]")+1,end=Unique(item,"[/booster info]");
        var pools=ImmutableArray.CreateBuilder<Pool>();
        for(int i=start;i<end;)
        {
            if(!Tag(item[i++],"[etc]")||ReadNumber(item,ref i,end)!=1)
                throw new InvalidDataException("CN100 raid booster must contain one draw per pool");
            var rows=ImmutableArray.CreateBuilder<Choice>();
            while(i<end&&!Tag(item[i],"[/etc]"))
                rows.Add(new(ReadNumber(item,ref i,end),ReadNumber(item,ref i,end),ReadNumber(item,ref i,end)));
            if(i>=end||rows.Count==0)throw new InvalidDataException("CN100 raid booster pool is incomplete");
            i++;
            pools.Add(new(rows.ToImmutable(),rows.Sum(row=>row.Weight)));
        }
        if(pools.Count==0)throw new InvalidDataException("CN100 raid booster has no pools");
        return pools.ToImmutable();
    }

    internal static (int Template,int Cap) ReadLimit(IReadOnlyList<RaidResourceToken> source,string tag)
    {
        int offset=Unique(source,tag)+1;
        return (ReadNumber(source,ref offset,source.Count),ReadNumber(source,ref offset,source.Count));
    }

    internal static bool StacksInAccountInventory(IReadOnlyList<RaidResourceToken> item)
    {
        int position=Unique(item,"[stack in account inventory]")+1;
        return position<item.Count&&item[position] is {Type:0,Value:1};
    }

    private static int ReadNumber(IReadOnlyList<RaidResourceToken> source,ref int index,int end)=>
        index<end&&source[index++] is {Type:0,Value:>0} scalar?scalar.Value:
            throw new InvalidDataException("CN100 raid reward value is invalid");

    private static int Unique(IReadOnlyList<RaidResourceToken> source,string tag)=>
        Enumerable.Range(0,source.Count).Single(i=>Tag(source[i],tag));

    private static bool Tag(RaidResourceToken token,string tag)=>token.Type==3&&
        string.Equals(token.StringValue,tag,StringComparison.OrdinalIgnoreCase);
}
