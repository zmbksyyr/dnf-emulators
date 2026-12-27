using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>一件物品从一个来源掉出至少一件的概率（0–1）。</summary>
public sealed record LocalDropPreviewItem(uint Item,string Source,double Chance,uint Maximum);
public sealed record LocalDropPreviewChannel(string Name,double Chance);
public sealed record LocalDropPreview(double GoldChance,uint GoldMinimum,uint GoldMaximum,ImmutableArray<LocalDropPreviewChannel> Channels,
    ImmutableArray<LocalDropPreviewItem> Items);

/// <summary>GM 掉落预览：用实际掉落的同一份数据算概率，不掷骰子。按单人、幸运值中性计算。</summary>
public sealed partial class LocalDungeonDropCatalog
{
    private static readonly string[] ChannelNames=["金币","消耗品/材料","装备","设计图","宠物装备"];
    public ImmutableArray<LocalDungeonDefinition> PreviewDefinitions=>Current.Definitions;

    /// <summary>attempts 次独立尝试、最多成功 cap 次，每次成功以 share 抽中该物品，至少得到一件的概率。</summary>
    internal static double AtLeastOne(double probability,uint attempts,uint cap,double share)
    {
        if(attempts==0||cap==0||probability<=0||share<=0)return 0;
        probability=Math.Min(1,probability);
        if(cap>=attempts)return 1-Math.Pow(1-probability*share,attempts);
        double miss=0,term=Math.Pow(1-probability,attempts);
        if(probability>=1)return 1-Math.Pow(1-share,cap);
        for(uint hits=0;hits<=attempts;hits++)
        {
            miss+=term*Math.Pow(1-share,Math.Min(hits,cap));
            term*=(attempts-hits)/(hits+1d)*probability/(1-probability);
        }
        return Math.Clamp(1-miss,0,1);
    }

    public LocalDropPreview Preview(LocalDungeonDefinition definition,LocalDungeonRoom room,LocalDungeonMonster monster,int index=-1)
    {
        var snapshot=Current;
        var items=new List<LocalDropPreviewItem>();var channels=new List<LocalDropPreviewChannel>();
        double goldChance=0;uint goldMinimum=0,goldMaximum=0;
        bool noItems=RestrictsItems(monster),noGold=RestrictsGold(monster);
        bool combat=definition.AllowsOrdinaryMonsterDrops&&monster.BlocksRoom&&!monster.Dummy&&monster.AiScriptIndex is null;
        int difficulty=Math.Clamp((int)definition.Difficulty,0,4),kind=Math.Clamp((int)monster.Type,0,3);
        if(combat&&monster.HellPhase==0&&snapshot.Native is {} native)
        {
            byte level=MonsterProbabilityLevel(definition,monster);
            double nothingExtra=1;
            void Channel(string source,int channel,double chance,ImmutableArray<uint> thresholds,Func<int,ImmutableArray<LocalDungeonDropCandidate>> pools)
            {
                uint from=0;double found=0;
                for(int rarity=0;rarity<8;rarity++)
                {
                    uint to=Math.Max(from,Math.Min(1_000_000,thresholds[(channel-1)*8+rarity]));
                    double part=chance*(to-from)/1_000_000d;from=to;
                    var pool=pools(rarity);
                    if(part<=0||pool.IsDefaultOrEmpty)continue;
                    double total=pool.Sum(row=>(double)row.CreationWeight);
                    if(total<=0)continue;
                    found+=part;
                    foreach(var row in pool)
                        if(row.CreationWeight>0&&(row.Template is not null||row.Artifact is not null))
                            items.Add(new(row.Id,source,part*row.CreationWeight/total,1));
                }
                if(found>0)channels.Add(new(source+" · "+ChannelNames[channel],found));
                if(source=="额外掉落")nothingExtra*=1-found;
            }
            if(!noItems&&!definition.DisableDrops&&snapshot.Secondary?.Sources.SingleOrDefault(row=>row.Kind==LocalDungeonSecondaryDropSource.SourceKind.MonsterExtra) is {} extra
                &&extra.ProbabilityRows.FirstOrDefault(row=>level>=row.MinimumLevel&&level<=row.MaximumLevel) is {Values.Length:>=5} extraRow)
                for(int channel=1;channel<=4;channel++)
                {
                    decimal At(ImmutableArray<decimal> values,int index)=>index<values.Length?values[index]:1;
                    decimal value=extraRow.Values[channel]*At(extra.DifficultyBonus,channel*5+difficulty)*At(extra.PartyBonus,channel*4)*At(extra.MonsterBonus,channel*4+kind)
                        *(channel==2?LocalPlayPolicy.Current.Equipment/100m:1);
                    if(extra.RarityThresholds.Length>=channel*8)
                        Channel("额外掉落",channel,(double)Math.Clamp(decimal.Floor(value),0,10_000)/10_000,extra.RarityThresholds,
                            rarity=>SecondaryPool(snapshot,extra,monster.Level,rarity,channel));
                }
            var row=native.ForLevel(level);
            byte goldLevel=MonsterGoldLevel(definition,monster);
            if(!noGold&&GoldRate(native,snapshot.Gold,row,level,goldLevel) is {} goldRate)
            {
                var gold=snapshot.Gold.At(goldLevel);
                goldChance=native.GoldChance(goldRate.Per10000[0],native.DifficultyBonus[difficulty],native.MonsterBonus[kind],native.PartyBonus[0])/10_000d;
                goldMinimum=(uint)Math.Max(1,gold.Amount-(long)gold.Amount*gold.Variance/100);
                goldMaximum=(uint)Math.Max(1,gold.Amount+(long)gold.Amount*gold.Variance/100);
                if(kind==3&&!native.Auxiliary.ConditionRate.IsEmpty)
                {
                    var (volume,quantity)=(native.Auxiliary.GoldVolume,native.Auxiliary.GoldQuantity);
                    goldMinimum=Enumerable.Range(0,2).Min(tier=>(uint)Math.Max(1,(ulong)goldMinimum*(uint)volume[tier]/100)*(uint)quantity[tier*2]);
                    goldMaximum=Enumerable.Range(0,2).Max(tier=>(uint)Math.Max(1,(ulong)goldMaximum*(uint)volume[tier]/100)*(uint)quantity[tier*2+1]);
                }
            }
            if(row is not null)
            {
                // 额外掉落抽中物品后，本次不再走普通物品掉落。
                if(!noItems)for(int channel=1;channel<=4;channel++)
                {
                    ulong basis=native.Scale(row.Per10000[channel],native.DifficultyBonus[channel*5+difficulty],native.PartyBonus[channel*4],
                        native.MonsterBonus[channel*4+kind]);
                    double chance=LocalPlayPolicy.Scale(basis,channel==2?LocalPlayPolicy.Current.Equipment:100,10_000)/10_000d*nothingExtra;
                    Channel("普通掉落",channel,chance,native.RarityThresholds,
                        rarity=>snapshot.Pools.GetValueOrDefault((monster.Level,rarity,channel),[]));
                }
            }
        }
        if(!noItems)
        {
            if(combat&&LocalStormLaneRules.Supported(definition.Id))
            {
                if(index<0)
                    for(int i=0;i<room.Monsters.Length;i++)
                        if(ReferenceEquals(room.Monsters[i],monster)){index=i;break;}
                if(index>=0)
                    foreach(var storm in LocalStormLaneRules.MaterialSources(definition,room,index))
                        items.Add(new(storm.Item,"风暴航路专属材料",(double)storm.Chance/LocalStormLaneRules.MaterialDenominator,1));
            }
            if(combat)items.AddRange(snapshot.MonsterTemplates?.Preview(monster)??[]);
            if(monster.AiScriptIndex is null)items.AddRange(snapshot.IndependentCards?.Preview(definition,monster)??[]);
            items.AddRange(snapshot.IndependentDrops?.Preview(definition,monster)??[]);
            if(room.X==definition.BossX&&room.Y==definition.BossY&&monster.Type==3&&!monster.Dummy&&monster.AiScriptIndex is null&&!definition.DisableDrops)
                items.AddRange(snapshot.PvfRewards?.Preview(definition)??[]);
        }
        return new(goldChance,goldMinimum,goldMaximum,channels.ToImmutableArray(),
            items.GroupBy(row=>(row.Item,row.Source)).Select(rows=>new LocalDropPreviewItem(rows.Key.Item,rows.Key.Source,
                1-rows.Aggregate(1d,(miss,row)=>miss*(1-row.Chance)),rows.Max(row=>row.Maximum)))
                .Where(row=>row.Chance>0).OrderByDescending(row=>row.Chance).ThenBy(row=>row.Item).ToImmutableArray());
    }
}
