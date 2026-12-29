#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY] Weekly selections rotate continuously at Thursday 06:00 +08:00,
// aligned to the fixed calendar week. A historic display date is not a cutoff.
public sealed class Cn115SnowMagePool
{
    public const int Width=10000;
    public sealed record Entry(uint Item, uint Count, int Tier, int Begin, int End, uint DuplicateCoins);
    public IReadOnlyList<Entry> Outcomes {get;}
    public int Week {get;}
    public static int WeekAt(DateTimeOffset instant)
    {
        var anchor=Cn115LocalActivityCalendar.Anchor;
        var first=anchor.AddDays(-(((int)anchor.DayOfWeek-(int)DayOfWeek.Thursday+7)%7));
        long period=28L*TimeSpan.TicksPerDay;
        long offset=((instant-first).Ticks%period+period)%period;
        return 1+(int)(offset/(7L*TimeSpan.TicksPerDay));
    }
    public Cn115SnowMagePool(PvfCapsule2567Script source,DateTimeOffset instant)
    {
        Week=WeekAt(instant);
        if(source.Event!=2567 || source.Ticket==0 || source.Coin==0 || source.Coin==source.Ticket ||
           source.Box.Length!=18 || source.Weekly.Length!=4 || source.CrateMap.Length!=22 || source.Creatures.Length!=22 ||
           source.CoinRate.Length!=3 || source.DuplicateCoin.Length!=3 || source.Collection.Length!=3 ||
           !source.CrateMap.Select(x=>x.Index).Order().SequenceEqual(Enumerable.Range(0,22)) ||
           source.Creatures.Select(x=>x.Item).Distinct().Count()!=22 || source.CrateMap.Select(x=>x.Item).Distinct().Count()!=22 ||
           !source.Weekly.Select(x=>x.Week).Order().SequenceEqual(new[]{1,2,3,4}))throw Invalid();
        var mapped=source.CrateMap.ToDictionary(x=>x.Item);
        var dup=source.DuplicateCoin.ToDictionary(x=>x.Tier,x=>x.Coins);
        foreach(var row in source.CrateMap)
        {
            var pet=source.Creatures[row.Index];
            if(row.Tier is <1 or >3 || row.Item==0 || row.Item==source.Coin || row.Item==source.Ticket ||
               pet.Tier!=row.Tier || pet.Item==0 || !dup.TryGetValue(row.Tier,out var coins) || coins==0)throw Invalid();
        }
        foreach(var tier in new[]{1,2,3})
            if(source.Creatures.Count(x=>x.Tier==tier)!=(tier==1?12:tier==2?6:4) ||
                source.Collection.Count(x=>x.Tier==tier && x.Count>0 && x.Item>0)!=1)throw Invalid();
        var special=source.CrateMap.Where(x=>x.Tier==3).Select(x=>x.Item).ToHashSet();
        foreach(var week in source.Weekly)
            if(week.Items.Length!=4 || week.Rates.Length!=4 || !special.SetEquals(week.Items) || week.Rates.Any(x=>x==0) || week.Rates.Sum(x=>(long)x)!=250)throw Invalid();
        var rows=new List<Entry>(25);var used=new HashSet<uint>();int edge=0;
        void Append(uint item,uint count,int tier,uint weight)
        {
            if(weight==0 || weight>Width-edge || count==0)throw Invalid();
            if(tier!=0 && (!used.Add(item) || !mapped.TryGetValue(item,out var rec) || rec.Tier!=tier))throw Invalid();
            int next=checked(edge+(int)weight);
            rows.Add(new Entry(item,count,tier,edge,next,tier==0?0:dup[tier]));edge=next;
        }
        // The baseline sums to 3000 base + 250 weekly + 6750 currency. One ticket,
        // one interval, never an additional random currency draw or an empty result.
        foreach(var row in source.Box)
        {
            if(row.Tier is not (1 or 2))throw Invalid();
            Append(row.Item,1,row.Tier,row.Weight);
        }
        if(edge!=3000)throw Invalid();
        var bonus=source.Weekly.Single(x=>x.Week==Week);
        for(int i=0;i<bonus.Items.Length;i++)Append(bonus.Items[i],1,3,bonus.Rates[i]);
        foreach(var row in source.CoinRate)Append(source.Coin,row.Coins,0,row.Rate);
        if(edge!=Width || used.Count!=22)throw Invalid();
        Outcomes=rows.AsReadOnly();
    }
    public Entry Pick(int roll)
    {
        if(roll<0 || roll>=Width)throw new ArgumentOutOfRangeException(nameof(roll));
        foreach(var row in Outcomes)if(roll<row.End)return row;
        throw Invalid();
    }
    private static InvalidDataException Invalid()=>new("Invalid snow mage pool, tier, creature or weekly mapping");
}
