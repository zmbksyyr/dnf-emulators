using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>etc/bloodclearreward.etc 的通关抽取规则。每张牌的金币和物品沿用普通翻牌的资源表。</summary>
public sealed class LocalAltarPrizeCatalog(PvfResourceProvider resources,LocalDungeonCardRewardCatalog cards):ILocalAltarPrizeCatalog
{
    private const string Path="etc/bloodclearreward.etc";
    private Rules? rules;
    public sealed record Rules(int GoldChance,int ItemChance,int Whole,decimal GoldWeight)
    {
        public static Rules Parse(string text)
        {
            var prob=Numbers(text,"reward item prob",3);var gold=Numbers(text,"reward gold weight",1);
            if(prob.Any(n=>n<0||n!=decimal.Truncate(n))||prob[2] is <=0 or >1000||prob[0]+prob[1]>prob[2]||gold[0] is <=0 or >1000)
                throw new InvalidDataException("Altar reward probabilities are invalid");
            return new((int)prob[0],(int)prob[1],(int)prob[2],gold[0]);
        }
        private static decimal[] Numbers(string text,string tag,int count)
        {
            var values=LocalGameplayResourceText.Section(text,tag).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
                .Select(v=>decimal.TryParse(v,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal n)
                    ?n:throw new InvalidDataException("Altar reward value is invalid: "+tag)).ToArray();
            return values.Length==count?values:throw new InvalidDataException("Altar reward section is incomplete: "+tag);
        }
    }

    /// <summary>须在翻牌目录准备好之后调用。</summary>
    public Rules Prepare()=>rules??=Rules.Parse(resources.ReadText(Path,64*1024));

    public LocalAltarPrizePlan Draw(byte level,int round,int rounds,uint weightedKills,DateTimeOffset now,Random random)
        =>Draw(rules??throw new InvalidOperationException("Altar rewards must be prepared before listening"),round,rounds,random,
            ()=>(uint)Math.Clamp(decimal.Truncate(cards.AltarGold(level,weightedKills,random)*rules.GoldWeight),1,100_000_000),
            ()=>cards.AltarItem(level,now,random));

    /// <summary>张数按完成进度取 1–10，每完成一轮中奖率提高一档，十轮封顶。没抽中的牌不下发。</summary>
    public static LocalAltarPrizePlan Draw(Rules rules,int round,int rounds,Random random,Func<uint> gold,Func<LocalAssetGrant?> item)
    {
        int count=Math.Clamp(round*10/rounds,1,10),progress=Math.Clamp(round,0,10);
        var drawn=new List<(uint,LocalAssetGrant?)>();
        for(int n=0;n<count;n++)
        {
            int roll=random.Next(rules.Whole*10);
            if(roll<rules.GoldChance*progress)drawn.Add((gold(),null));
            else if(roll<(rules.GoldChance+rules.ItemChance)*progress&&item() is {} grant)drawn.Add((0,grant));
        }
        if(drawn.Count==0)drawn.Add((gold(),null));
        return LocalAltarPrizePlan.Create(drawn);
    }
}
