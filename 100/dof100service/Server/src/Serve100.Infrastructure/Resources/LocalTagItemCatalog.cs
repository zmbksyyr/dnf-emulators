using System.Collections.Concurrent;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>按 [action type] 识别直接生效道具，同一标签的所有道具编号效果相同。</summary>
public sealed class LocalTagItemCatalog(PvfResourceProvider provider):ILocalTagItemCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly ConcurrentDictionary<uint,LocalTagItem?> _items=new();
    public LocalTagItem? Get(uint item)=>_items.GetOrAdd(item,id=>
        _resources.TryResolve("stackable",id) is {} path?Parse(_resources.Text(path)):null);

    public static LocalTagItem? Parse(string text)
    {
        if(!text.Contains("[action type]",StringComparison.Ordinal))return null;
        var script=new GiftResourceScript(text);
        if(script.Tags("action type") is not [var tag])return null;
        return (tag,GiftResourceScript.Numbers(script.Section("action type"))) switch
        {
            ("change bg select character",[>=0 and <=255 and var group,>=0 and <=short.MaxValue and var number])=>new(LocalTagItemKind.RosterImage,(int)group,(int)number),
            ("battle pass exp up",[>0 and <=int.MaxValue and var experience])=>new(LocalTagItemKind.BattlePassExperience,(int)experience),
            ("book of genesis add piece of creation",[>0 and <=int.MaxValue and var pieces])=>new(LocalTagItemKind.Creation,(int)pieces),
            ("upgrade account cargo",_)=>new(LocalTagItemKind.AccountCargo),
            _=>null
        };
    }
}
