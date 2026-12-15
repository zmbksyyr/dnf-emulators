using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>解析战令定义及其点券商品。</summary>
public static class LocalBattlePassCatalog
{
    public static LocalBattlePassDefinition Parse(string text,string hash)
    {
        uint Scalar(string key)
        {
            var values=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,key));
            if(values.Length!=1||values[0]<=0||values[0]>uint.MaxValue||values[0]!=Math.Truncate(values[0]))
                throw new InvalidDataException("Invalid Battle Pass resource field: "+key);
            return (uint)values[0];
        }
        var rewards=ImmutableDictionary.CreateBuilder<int,ImmutableArray<LocalBattlePassReward>>();
        foreach(Match match in Regex.Matches(text,@"(?s)\[level reward\]\s*(.*?)\[/level reward\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            var numbers=CommerceResourceTexts.Numbers(match.Groups[1].Value);
            if(numbers.Length<4||(numbers.Length-1)%3!=0||numbers.Any(n=>n<0||n>uint.MaxValue||n!=Math.Truncate(n)))
                throw new InvalidDataException("Invalid Battle Pass reward tuple");
            int level=checked((int)numbers[0]);var rows=ImmutableArray.CreateBuilder<LocalBattlePassReward>();
            for(int i=1;i<numbers.Length;i+=3)
            {
                if(numbers[i]==0||numbers[i+1]==0||numbers[i+2]>1)throw new InvalidDataException("Invalid Battle Pass reward grant");
                rows.Add(new((uint)numbers[i],(uint)numbers[i+1],(byte)numbers[i+2]));
            }
            if(level is <1 or >100||!rewards.TryAdd(level,rows.ToImmutable()))throw new InvalidDataException("Duplicate Battle Pass reward level");
        }
        var exp=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"exp table"));
        if(exp.Length!=200||Enumerable.Range(0,100).Any(i=>exp[i*2]!=i+1)||exp.Where((_,i)=>i%2==1&&i<199).Any(n=>n<=0||n>int.MaxValue||n!=Math.Truncate(n))||exp[199]!=0||rewards.Count!=100)
            throw new InvalidDataException("Battle Pass level progression is incomplete");
        var bonus=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"max level bonus"));
        if(bonus.Length!=5||bonus.Any(n=>n<=0||n>uint.MaxValue||n!=Math.Truncate(n))||bonus[0]>int.MaxValue)
            throw new InvalidDataException("Battle Pass maximum-level reward is incomplete");
        var definition=new LocalBattlePassDefinition(hash,Scalar("certificate index"),Scalar("package index"),Scalar("buy restrict code"),rewards.ToImmutable(),exp.Where((_,i)=>i%2==1).Select(n=>(int)n).ToImmutableArray())
            {MaximumBonus=new((int)bonus[0],(uint)bonus[1],(uint)bonus[2],(uint)bonus[3],(uint)bonus[4])};
        return LocalBattlePassMissionCatalog.Apply(definition,text);
    }
    internal static (LocalBattlePassDefinition? Definition,ImmutableArray<LocalCashOffer> Offers) Prepare(CommerceResourceTexts resources,LocalBattlePassSchedule schedule)
    {
        const string path="etc/chn_battlepass.etc";
        var text=resources.OptionalText(path);if(string.IsNullOrWhiteSpace(text))return(null,[]);
        schedule.Validate();
        var definition=Parse(text,resources.Hash(path)) with {Schedule=schedule};
        var offers=ImmutableArray.CreateBuilder<LocalCashOffer>();
        string package=CommerceResourceTexts.Block(resources.Text("etc/(r)cerashop.etc"),"package");
        foreach(bool deluxe in new[]{false,true})
        {
            uint template=deluxe?definition.Package:definition.Certificate;
            var matches=Regex.Matches(package,@"(?<!\S)(\d+)\s+"+template+@"\s+0\s+0\s+(\d+)\s+``\s+1\s+(\d+)\s+-1\s+-1\s+255(?=\s|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(matches.Count!=1)throw new InvalidDataException("Battle Pass immediate package quote is absent or ambiguous");
            uint Number(int group)=>uint.Parse(matches[0].Groups[group].Value,CultureInfo.InvariantCulture);
            if(Number(3)!=(deluxe?definition.BuyCode:definition.BuyCode+1)||Number(2)==0)
                throw new InvalidDataException("Battle Pass purchase dependency code differs from the matched pair");
            var item=resources.Text(resources.Resolve("stackable",template));
            if(Regex.Replace(CommerceResourceTexts.Section(item,"stackable type").Trim(),@"\s+"," ")!="`[contract]` 0")
                throw new InvalidDataException("Battle Pass source is not an immediate contract");
            offers.Add(new(Number(1),template,1,Number(2)){BattlePass=new(definition,deluxe)});
        }
        return(definition,offers.ToImmutable());
    }
}
