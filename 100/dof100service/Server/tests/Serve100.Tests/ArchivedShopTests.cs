using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class ArchivedShopTests
{
    internal static void Verify()
    {
        foreach(string name in new[]{"10099831.stk","stackable/10099001/chn_10099831.stk","card_10099831.EQU"})
            Check.True(PvfResourceProvider.ShopTemplateSuffix(name,out uint id)&&id==10099831);
        foreach(string name in new[]{"x10099831.stk","card_10099831_alt.stk","_0.stk","item_10099831.txt","card_4294967296.equ"})
            Check.True(!PvfResourceProvider.ShopTemplateSuffix(name,out _));
        var indexes=new Dictionary<string,IReadOnlyDictionary<long,string>>
        {
            ["stackable"]=new Dictionary<long,string>{{10099831,"first"},{10099837,"second"},{10099829,"chips"}},
            ["equipment"]=new Dictionary<long,string>()
        };
        var texts=new Dictionary<string,string>
        {
            ["first"]="[need material]\n10099829 300\n[/need material]\n",
            ["second"]="[need material]\n10099829 400\n[/need material]\n"
        };
        const string shop="[NPC]\n348\n[type]\n`[etc shop]`\n[sell info]\n[tab]\n`cards`\n[item list]\n10099831 300 10099837 400\n[/item list]\n[/tab]\n[/sell info]\n";
        var reader=new LocalPvfNpcShopCatalog(new CommerceResourceTexts(texts,indexes));
        Check.True(reader.ReadShopProducts(shop,0).SetEquals([10099831L,10099837L]));
        Check.True(reader.ReadShopProducts(shop.Replace("37 400","37 450",StringComparison.Ordinal),0)
            .SetEquals([10099831L,300L,10099837L,450L]));
        indexes["equipment"]=new Dictionary<long,string>{{300,"registered-item"}};
        reader=new LocalPvfNpcShopCatalog(new CommerceResourceTexts(texts,indexes));
        Check.True(reader.ReadShopProducts(shop,0).Contains(300));
    }
}
