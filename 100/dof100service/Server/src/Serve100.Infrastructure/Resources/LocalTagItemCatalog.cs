using System.Collections.Concurrent;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>按 [action type] 识别直接生效道具，同一标签的所有道具编号效果相同。</summary>
public sealed class LocalTagItemCatalog:ILocalTagItemCatalog
{
    private readonly CommerceResourceTexts _resources;
    public LocalTagItemCatalog(PvfResourceProvider provider)
    {
        _resources=new(provider);
        _capsules=new(()=>Capsules(_resources));
    }
    private readonly ConcurrentDictionary<uint,LocalTagItem?> _items=new();
    public LocalTagItem? Get(uint item)=>_items.GetOrAdd(item,id=>
        _resources.TryResolve("stackable",id) is {} path?Parse(_resources.Text(path)):null);

    // 胶囊的 [package data] 是宠物蛋。蛋和之后每一级宠物都用 [output index] 指向下一级。
    private readonly Lazy<IReadOnlyDictionary<uint,uint>> _capsules;
    public uint Capsule(uint pet)=>_capsules.Value.GetValueOrDefault(pet);
    private static Dictionary<uint,uint> Capsules(CommerceResourceTexts resources)
    {
        var result=new Dictionary<uint,uint>();
        foreach(var (capsule,path) in resources.Index("stackable"))
        {
            if(!path.Contains("CreatureCapsule_1000",StringComparison.OrdinalIgnoreCase))continue;
            if(GiftResourceScript.Numbers(new GiftResourceScript(resources.Text(path)).Section("package data")) is not [var egg,1])continue;
            for(uint pet=(uint)egg;pet!=0&&result.TryAdd(pet,(uint)capsule);)
                pet=resources.TryResolve("equipment",pet) is {} next?new GiftResourceScript(resources.Text(next)).Scalar("output index",0):0;
        }
        return result;
    }

    public static LocalTagItem? Parse(string text)
    {
        bool effect=text.Contains("[shared effect]",StringComparison.Ordinal);
        if(!effect&&!text.Contains("[action type]",StringComparison.Ordinal))return null;
        var script=new GiftResourceScript(text);
        // 城镇烟火：[shared effect] 加动画。带随机画面时每条为画面、权重、奖品，有奖品的烟火不在这里处理。
        if(effect&&script.Scalar("shared effect",0)==1&&!script.Has("action type"))
        {
            if(script.Has("chn random image percent"))
                return GiftResourceScript.Numbers(script.Section("chn random image percent")) is [0,_,<=0]?new(LocalTagItemKind.TownEffect):null;
            return script.Section("string data").Contains(".ani`",StringComparison.OrdinalIgnoreCase)?new(LocalTagItemKind.TownEffect):null;
        }
        if(script.Tags("action type") is not [var tag])return null;
        return (tag,GiftResourceScript.Numbers(script.Section("action type"))) switch
        {
            ("change bg select character",[>=0 and <=255 and var group,>=0 and <=short.MaxValue and var number])=>new(LocalTagItemKind.RosterImage,(int)group,(int)number),
            ("battle pass exp up",[>0 and <=int.MaxValue and var experience])=>new(LocalTagItemKind.BattlePassExperience,(int)experience),
            ("book of genesis add piece of creation",[>0 and <=int.MaxValue and var pieces])=>new(LocalTagItemKind.Creation,(int)pieces),
            ("oculus time bonus",[>0 and <=100 and var percent])=>new(LocalTagItemKind.OculusTime,(int)percent)
                {Dungeons=string.Join(' ',GiftResourceScript.Numbers(script.Section("action usable dungeon")))},
            ("upgrade account cargo",_)=>new(LocalTagItemKind.AccountCargo),
            _=>null
        };
    }
}
