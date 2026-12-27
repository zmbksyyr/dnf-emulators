using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalPvfContainerCouponCatalog:ILocalContainerCouponCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint,LocalContainerCouponSource?> _sources=new();
    public LocalPvfContainerCouponCatalog(PvfResourceProvider provider)=>_resources=new(provider);
    /// <summary>按道具自己写的动作识别，不限编号；不是扩展券时返回空。</summary>
    public LocalContainerCouponSource? Source(uint id)=>_sources.GetOrAdd(id,key=>
    {
        if(_resources.TryResolve("stackable",key) is not {} path)return null;
        string text=_resources.Text(path);
        if(new GiftResourceScript(text).Section("action type") is not ("`[upgrade cargo]`" or "`[upgrade inventory]`"))return null;
        return Parse(key,text,_resources.Hash(path));
    });
    public static LocalContainerCouponSource Parse(uint id,string text,string hash)
    {
        var script=new GiftResourceScript(text);
        string action=script.Section("action type");
        bool cargo=action=="`[upgrade cargo]`";
        if(!cargo&&action!="`[upgrade inventory]`")throw new InvalidDataException("Container coupon action parameters are unsupported");
        var places=Regex.Matches(script.Section("action usable place"),@"`(\[[^`]+\])`",RegexOptions.CultureInvariant)
            .Select(m=>m.Groups[1].Value).ToArray();
        var template=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
        if(template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.LastBagSlot!=120)
            throw new InvalidDataException("Container coupon requires a complete ordinary consumable instance");
        return new(template,cargo,places.Length==0||places.Contains("[village]"),places.Length==0||places.Contains("[seria room]"),places.Contains("[dont use assult]"));
    }
}
