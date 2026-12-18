using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// 解析 PVF etc/adventurersystem/adventurersystem2018.etc 的商店与胶囊配置。
// 注意：该文件有 1400+ 行，CommerceResourceTexts.Section 会在遇到下一个 "[" 行时截断，
// 无法用于嵌套的 [adventurer shop list]，这里改为逐行状态机解析。
internal sealed class LocalPvfAdventureShopCatalog : IAdventureShopCatalog
{
    private const string Path="etc/adventurersystem/adventurersystem2018.etc";
    private static readonly System.Text.RegularExpressions.Regex InlineShopField=
        new(@"(index|max_point|exp_to_point)\s*=\s*(\d+)",System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private ImmutableArray<LocalAdventureShop> _shops=[];
    private LocalAdventureCapsuleRules _capsules=new(0,0,0,1,100,0);
    private bool _ready;

    public LocalPvfAdventureShopCatalog(CommerceResourceTexts resources)=>_resources=resources;

    public ImmutableArray<LocalAdventureShop> Shops{get{EnsureReady();return _shops;}}
    public LocalAdventureCapsuleRules Capsules{get{EnsureReady();return _capsules;}}

    public LocalAdventureShopOffer? FindOffer(byte shop,uint itemId)
    {
        EnsureReady();
        foreach(var definition in _shops)
        {
            if(definition.Index!=shop)continue;
            foreach(var offer in definition.Offers)
                if(offer.ItemId==itemId)return offer;
        }
        return null;
    }

    private void EnsureReady()
    {
        if(_ready)return;
        lock(_gate)
        {
            if(_ready)return;
            string text=_resources.Text(Path);
            ParseShops(text);
            ParseCapsules(text);
            _ready=true;
        }
    }

    private void ParseShops(string text)
    {
        var shops=ImmutableArray.CreateBuilder<LocalAdventureShop>();
        bool inList=false,inShop=false;
        byte index=0;
        uint maxPoint=0,expPerPoint=0;
        var offers=new List<LocalAdventureShopOffer>();
        string pending="";
        foreach(var raw in text.Replace("\r","").Split('\n'))
        {
            string line=raw.Trim();
            if(line.Length==0)continue;
            if(line=="[adventurer shop list]"){inList=true;continue;}
            if(line.StartsWith("[/adventurer shop list]",StringComparison.Ordinal))
            {
                if(inShop)shops.Add(new LocalAdventureShop(index,maxPoint,expPerPoint,[..offers]));
                inList=false;inShop=false;continue;
            }
            if(!inList)continue;
            if(line.StartsWith("[shop]",StringComparison.Ordinal))
            {
                // 段落之间可能没有 [/shop]，进入下一家店前先把上一家收尾，否则除最后一家外全部丢失。
                if(inShop)shops.Add(new LocalAdventureShop(index,maxPoint,expPerPoint,[..offers]));
                inShop=true;index=0;maxPoint=0;expPerPoint=0;offers.Clear();pending="";
                // PVF 实际写法是同行带参数：[shop] index=0  max_point=250  exp_to_point=15000000
                foreach(System.Text.RegularExpressions.Match match in InlineShopField.Matches(line))
                {
                    long value=long.Parse(match.Groups[2].Value,CultureInfo.InvariantCulture);
                    switch(match.Groups[1].Value)
                    {
                        case "index":index=(byte)Math.Clamp(value,0,byte.MaxValue);break;
                        case "max_point":maxPoint=(uint)Math.Max(0,value);break;
                        case "exp_to_point":expPerPoint=(uint)Math.Max(0,value);break;
                    }
                }
                continue;
            }
            if(line.StartsWith("[/shop]",StringComparison.Ordinal))
            {
                if(inShop)shops.Add(new LocalAdventureShop(index,maxPoint,expPerPoint,[..offers]));
                inShop=false;pending="";continue;
            }
            if(!inShop)continue;
            if(line[0]=='[')
            {
                int close=line.IndexOf(']');
                pending=close>0?line[1..close]:line.Trim('[',']');
                continue;
            }
            var numbers=Numbers(line);
            switch(pending)
            {
                case "index":
                    if(numbers.Length>0)index=(byte)Math.Clamp(numbers[0],0,byte.MaxValue);
                    break;
                case "max shop point":
                    if(numbers.Length>0)maxPoint=(uint)Math.Max(0,numbers[0]);
                    break;
                case "exp to get shop point":
                    // 形如：15000000 1 —— 每 N 点经验换 1 点数
                    if(numbers.Length>0)expPerPoint=(uint)Math.Max(0,numbers[0]);
                    break;
                case "adventurer shop purchase info":
                    for(int i=0;i+4<numbers.Length;i+=5)
                    {
                        long itemId=numbers[i];
                        long minimum=numbers[i+1];
                        long price=numbers[i+2];
                        long limit=numbers[i+3];
                        long code=numbers[i+4];
                        if(itemId<=0)continue;
                        offers.Add(new LocalAdventureShopOffer((uint)itemId,
                            (byte)Math.Clamp(minimum,0,byte.MaxValue),(uint)Math.Max(0,price),
                            (uint)Math.Max(0,limit),(byte)Math.Clamp(code,0,byte.MaxValue)));
                    }
                    break;
            }
            // 注意：不能在这里清 pending。段标记要保持到下一个 "[" 行为止，
            // 否则 [adventurer shop purchase info] 下的多行商品只有第一行会被读到。
        }
        _shops=shops.ToImmutable();
    }

    private void ParseCapsules(string text)
    {
        // 这几个键在 PVF 里是单行声明（[capsule max exp] 116914950），没有 [/...] 结束标记，
        // CommerceResourceTexts.Section 只认成对标记，会把它们全读成 0 —— 胶囊于是永远不可用。
        ulong need=0,maximum=0,count=0,minimumLevel=0,maximumLevel=0,giveExperience=0;
        foreach(var raw in text.Replace("\r","").Split('\n'))
        {
            string line=raw.Trim();
            if(line.Length==0 || line[0]!='[')continue;
            int close=line.IndexOf(']');
            if(close<0)continue;
            string tag=line[1..close];
            var numbers=Numbers(line[(close+1)..]);
            if(numbers.Length==0)continue;
            ulong value=(ulong)Math.Max(0,numbers[0]);
            switch(tag)
            {
                case "capsule need minimum exp":need=value;break;
                case "capsule max exp":maximum=value;break;
                case "capsule max count":count=value;break;
                case "capsule limit level min":minimumLevel=value;break;
                case "capsule limit level max":maximumLevel=value;break;
                case "capsule give exp":giveExperience=value;break;
            }
        }
        // 配置缺失时给一个"不可用"的规则，胶囊请求会回错误码而不是崩。
        if(maximum==0 || count==0 || maximumLevel==0)
        {
            _capsules=new(0,0,0,1,100,0);
            return;
        }
        _capsules=new(need,maximum,(uint)count,
            (byte)Math.Clamp(minimumLevel,1,100),(byte)Math.Clamp(maximumLevel,1,100),giveExperience);
    }

    private ulong FirstNumber(string text,string tag)
        =>(ulong)CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,tag)).FirstOrDefault();

    // 提取一行里的非负整数（PVF 用反引号包数字，这里直接扫描数字字符）。
    private static long[] Numbers(string line)
    {
        var result=new List<long>();
        int at=0;
        while(at<line.Length)
        {
            if(!char.IsDigit(line[at])){at++;continue;}
            int start=at;
            while(at<line.Length && char.IsDigit(line[at]))at++;
            if(long.TryParse(line[start..at],NumberStyles.None,CultureInfo.InvariantCulture,out long value))
                result.Add(value);
        }
        return [..result];
    }
}
