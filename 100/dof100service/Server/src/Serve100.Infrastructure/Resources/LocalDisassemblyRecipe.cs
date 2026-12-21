using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

internal sealed record LocalDisassemblyRecipe(uint Cube,uint Cubes,ImmutableArray<uint> Additional,double LowDivisor,
    double HighDivisor,double LowChance,uint Expanded,double ExpandedDivisor,double ExtraChance,double ExpandedChance,int Level)
{
    internal static void RequireDisassemblable(string item)
    {
        if(CommerceResourceTexts.Number(item,"disjoint",1)==0 || CommerceResourceTexts.Number(item,"cannot disjoint")!=0
            || CommerceResourceTexts.Block(item,"impossible contents").Contains("disjoint",StringComparison.OrdinalIgnoreCase)
            || CommerceResourceTexts.Section(item,"attach type").Contains("trade delete",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("PVF prohibits equipment disassembly");
    }
    public static LocalDisassemblyRecipe Parse(uint template,string item,string config)
    {
        RequireDisassemblable(item);
        var events=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(config,"event result"));
        if(events.Length%3!=0 || events.Chunk(3).Any(row=>row[0]==template))throw new InvalidDataException("Event disassembly recipe is unsupported");
        foreach(Match block in Regex.Matches(CommerceResourceTexts.Block(config,"independent result"),@"(?ims)^\[particular item\]\s*(.*?)^\[/particular item\]"))
            if(CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(block.Groups[1].Value,"input index")).Contains(template))
                throw new InvalidDataException("Independent disassembly recipe is unsupported");
        int rarity=checked((int)CommerceResourceTexts.Number(item,"rarity",-1)),level=Math.Max(1,checked((int)CommerceResourceTexts.Number(item,"minimum level",1)));
        double value=CommerceResourceTexts.ItemValue(item);
        var constants=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(config,"cube creation const"));
        if(rarity<0 || rarity+1>=constants.Length || constants.Any(x=>!double.IsFinite(x)) || constants[0]<=0 || constants[rarity+1]<0 || value<=0)
            throw new InvalidDataException("Disassembly base parameters are invalid");
        var cubeSection=Regex.Matches(config,@"(?ims)^\[cube index\]\s*(.*?)^\[/cube index\]").Cast<Match>().SingleOrDefault(m=>m.Groups[1].Value.Contains("[no element]",StringComparison.Ordinal));
        var cubeIds=CommerceResourceTexts.Numbers(cubeSection?.Groups[1].Value??"");if(cubeIds.Length==0)throw new InvalidDataException("Disassembly cube mapping is absent");
        // Retained Serve100 DNF90 compatibility policy; native reader proves counts, not official server math.
        uint cubes=checked((uint)Math.Max(1,Math.Floor(value*constants[rarity+1]/constants[0])));
        var pools=Pools(config,"additional result","additional result const",4,rarity);
        var expanded=Pools(config,"additional result expand","additional result expand const",3,rarity);
        if(expanded.Items.Length>1)throw new InvalidDataException("Multi-item expanded disassembly selection is unsupported");
        bool excluded=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(config,"exclude additional result expand")).Contains(template);
        return new(Id(cubeIds[0]),cubes,pools.Items,pools.Coefficients.ElementAtOrDefault(0),pools.Coefficients.ElementAtOrDefault(1),pools.Coefficients.ElementAtOrDefault(2),
            excluded?0:expanded.Items.FirstOrDefault(),expanded.Coefficients.ElementAtOrDefault(0),expanded.Coefficients.ElementAtOrDefault(1),expanded.Coefficients.ElementAtOrDefault(2),level);
    }
    private static (ImmutableArray<uint> Items,double[] Coefficients) Pools(string config,string name,string coefficientName,int nonzeroWidth,int rarity)
    {
        var data=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(config,name));var constants=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(config,coefficientName));
        ImmutableArray<uint> chosen=[];double[] coefficients=[];int at=0,cp=0,grade=0;
        while(at<data.Length)
        {
            double n=data[at++];if(n<0 || n!=Math.Truncate(n) || n>10000 || at+n>data.Length || cp>=constants.Length)throw new InvalidDataException("Disassembly output table truncated");
            int count=(int)n,width=constants[cp]==0?1:nonzeroWidth;if(cp+width>constants.Length)throw new InvalidDataException("Disassembly coefficient table truncated");
            if(grade++==rarity)
            {
                chosen=data.Skip(at).Take(count).Select(Id).ToImmutableArray();coefficients=constants.Skip(cp).Take(width).ToArray();
                if(count>0 && width==1)throw new InvalidDataException("Disassembly output lacks verified quantity coefficients");
                if(coefficients.Any(x=>!double.IsFinite(x) || x<0))throw new InvalidDataException("Disassembly coefficient invalid");
            }
            at+=count;cp+=width;
        }
        if(cp!=constants.Length)throw new InvalidDataException("Disassembly coefficient tail mismatch");return(chosen,coefficients);
    }
    private static uint Id(double value)=>value is >0 and <uint.MaxValue && value==Math.Truncate(value)?(uint)value:throw new InvalidDataException("Disassembly reward ID invalid");
    public IReadOnlyDictionary<uint,uint> Roll(Random? random)
    {
        int Next(int maximum)=>random?.Next(maximum)??RandomNumberGenerator.GetInt32(maximum);
        double Percent()=>Next(1_000_000)/10_000.0;
        uint Quantity(double divisor)
        {if(divisor<=0)return 1;double expected=Level/divisor;return checked((uint)Math.Max(1,Math.Floor(expected)+(Percent()/100<expected-Math.Floor(expected)?1:0)));}
        var result=new Dictionary<uint,uint>{{Cube,Cubes}};
        void Add(uint id,uint count){if(count==0)throw new InvalidDataException("Disassembly amount is zero");result[id]=checked(result.GetValueOrDefault(id)+count);}
        if(!Additional.IsEmpty){double divisor=Percent()<LowChance && LowDivisor>0?LowDivisor:HighDivisor;Add(Additional[Next(Additional.Length)],Quantity(divisor));}
        if(Expanded!=0 && Percent()<ExpandedChance)Add(Expanded,checked(Quantity(ExpandedDivisor)+(Percent()<ExtraChance?1u:0u)));
        return result;
    }
}
