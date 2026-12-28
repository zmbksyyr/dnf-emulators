using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalAeternaWorld
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint,(int Capsule,ImmutableArray<int> Waypoint)> _supplies=new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint,(int Face,ImmutableDictionary<uint,uint> Upgrades)> _actions=new();
    /// <summary>道具的探险专用动作：经验胶囊的经验值，或移动卷轴的（区域, x, y）。</summary>
    public (int Capsule,ImmutableArray<int> Waypoint) Supply(uint item)=>_supplies.GetOrAdd(item,id=>
    {
        if(!_stackables.Value.Entries.TryGetValue(id,out var path))return (0,[]);
        string text=_source.ReadText(path,1048576);
        var capsule=Regex.Match(text,@"\x60\[ilrustrea exp capsule\]\x60\s+(\d+)");
        var way=Regex.Match(text,@"\x60\[ilrustrea way point\]\x60\s+(\d+)\s+(\d+)\s+(\d+)");
        return (capsule.Success?int.Parse(capsule.Groups[1].Value):0,
            way.Success?[int.Parse(way.Groups[1].Value),int.Parse(way.Groups[2].Value),int.Parse(way.Groups[3].Value)]:[]);
    });
    /// <summary>C507 使用的道具动作：加入账号皮肤仓库的表情，或精髓能升级的装备对照。</summary>
    public (int Face,ImmutableDictionary<uint,uint> Upgrades) Action(uint item)=>_actions.GetOrAdd(item,id=>
    {
        var none=ImmutableDictionary<uint,uint>.Empty;
        if(!_stackables.Value.Entries.TryGetValue(id,out var path))return (0,none);
        string text=_source.ReadText(path,1048576);
        var skin=Regex.Match(text,@"\x60\[add skin storage\]\x60\s+(\d+)");
        // 皮肤号按段分类：10000 段和 4.1 亿段是表情。
        int face=skin.Success&&int.Parse(skin.Groups[1].Value) is >=10000 and <20000 or >=410000000 and <420000000?int.Parse(skin.Groups[1].Value):0;
        var change=Regex.Match(text,@"\x60\[equipment item period change\]\x60([\s\d]+)");
        return (face,change.Success?Numbers(change.Groups[1].Value).Chunk(2).ToImmutableDictionary(x=>(uint)x[0],x=>(uint)x[1]):none);
    });
    private static ImmutableArray<LocalAeternaReward> Pairs(string text)
        =>Numbers(text).Chunk(2).Select(x=>new LocalAeternaReward((uint)x[0],(uint)x[1])).ToImmutableArray();
    private LocalAeternaRules LoadRules()
    {
        string Table(string name)=>_source.ReadText($"etc/chn_ilrustrea/ilrustrea_{name}.etc",1048576);
        string mission=Table("mission"),craft=Table("manufacturing"),book=Table("collection");
        string Section(string key)=>Blocks(book,key).Single();
        var catalyst=Regex.Match(craft,@"\[catalyst info\]\s+(\d+)\s+(\d+)");
        var stages=Regex.Matches(Section("monster mission"),@"(\d+)\s+\x60[^\x60]*\x60\s+(\d+)");
        (int,uint) Stage(string key)
        {
            var m=Regex.Match(Section(key),@"(\d+)\s+\x60[^\x60]*\x60\s+(\d+)");
            return (int.Parse(m.Groups[1].Value),uint.Parse(m.Groups[2].Value));
        }
        return new()
        {
            Required=Required,
            LevelRewards=Blocks(_levels,"level").Select(x=>(Level:Key(x),Rewards:Pairs(Blocks(x,"reward list").Single())))
                .Where(x=>x.Rewards.Length>0).ToImmutableDictionary(x=>x.Level,x=>x.Rewards),
            MissionLevel=Value(mission,"available level"),
            Missions=Blocks(mission,"mission").OrderBy(Key).Select(x=>new LocalAeternaMission(
                int.Parse(Regex.Match(x,@"\[type\]\s+\x60[^\x60]*\x60\s+(\d+)").Groups[1].Value),Pairs(Blocks(x,"reward list").Single()))).ToImmutableArray(),
            SlotLevels=Numbers(Regex.Match(craft,@"\[manufacturing slot expedition level\]([^\[]*)").Groups[1].Value).ToImmutableArray(),
            Catalyst=uint.Parse(catalyst.Groups[1].Value),CatalystSeconds=int.Parse(catalyst.Groups[2].Value),
            Recipes=Blocks(craft,"item recipe").Select(x=>new LocalAeternaRecipe(Key(x),Value(x,"expedition level"),Value(x,"weekly limit"),Value(x,"duration"),
                Pairs(Blocks(x,"material").Single()),Numbers(Blocks(x,"result list").Single()).Chunk(5)
                    .Select(r=>new LocalAeternaProduct(r[0],(uint)r[1],(uint)r[2],r[3],r[4]!=0)).ToImmutableArray())).ToImmutableDictionary(x=>x.Id),
            Groups=Regex.Matches(Section("monster list"),@"(\d+)\s+\d+\s+\x60\[(normal|boss)\]\x60\s+\x60[^\x60]*\x60\s+(\d+)")
                .ToImmutableSortedDictionary(m=>int.Parse(m.Groups[1].Value),m=>new LocalAeternaGroup(int.Parse(m.Groups[3].Value),m.Groups[2].Value=="boss")),
            MonsterRewards=stages.Select(m=>(int.Parse(m.Groups[1].Value),uint.Parse(m.Groups[2].Value))).ToImmutableArray(),
            // 套装号 101 起是专属装备，200 段和 300 段是两张功能型装备页。
            Pages=Numbers(Section("equip list")).Chunk(3).ToImmutableDictionary(x=>(uint)x[0],x=>x[1]/100),
            Standard=Numbers(Section("equip special")).Chunk(2).ToImmutableDictionary(x=>(uint)x[0],x=>(uint)x[1]),
            UniqueReward=Stage("equip mission"),SynergyReward=Stage("synergy equip mission")
        };
    }
}
