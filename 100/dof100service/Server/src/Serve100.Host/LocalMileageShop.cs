using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Host;

/// <summary>
/// 积分商店目录：PVF etc/mileageshop.etc。
/// [item] 每行14项：SKU 道具 数量 0 积分价 0 0 0 `名称` 分类 0 -1 `` -1；
/// [avatar]/[premium]/[creature]/[package] 每行13项：SKU 道具 数量 0 积分价 0 0 0 0 0 -1 -1 ``。
/// 魔改：不执行 [purchasing limit] 限购。
/// </summary>
public static class LocalMileageShop
{
    public sealed record Offer(uint Sku,uint TemplateId,uint Count,uint Price);
    private static Dictionary<uint,Offer> _offers=new();
    public static int Count=>_offers.Count;
    public static Offer? Find(uint sku)=>_offers.GetValueOrDefault(sku);

    public static void Load(string text)
    {
        var offers=new Dictionary<uint,Offer>();
        foreach(var (section,width) in new[]{("item",14),("item second",14),("item event",14),("avatar",13),("premium",13),("creature",13),("package",13)})
        {
            var block=Regex.Match(text,@"\["+Regex.Escape(section)+@"\](.*?)\[/"+Regex.Escape(section)+@"\]",RegexOptions.Singleline);
            if(!block.Success)continue;
            var tokens=Regex.Matches(block.Groups[1].Value,@"`[^`]*`|-?\d+").Select(m=>m.Value).ToArray();
            if(tokens.Length==0||tokens.Length%width!=0)continue;
            for(int i=0;i<tokens.Length;i+=width)
            {
                if(!uint.TryParse(tokens[i],NumberStyles.None,CultureInfo.InvariantCulture,out uint sku)
                    ||!uint.TryParse(tokens[i+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
                    ||!uint.TryParse(tokens[i+2],NumberStyles.None,CultureInfo.InvariantCulture,out uint count)
                    ||!uint.TryParse(tokens[i+4],NumberStyles.None,CultureInfo.InvariantCulture,out uint price))continue;
                if(sku==0||id==0||count==0)continue;
                offers.TryAdd(sku,new(sku,id,count,price));
            }
        }
        _offers=offers;
    }
}
