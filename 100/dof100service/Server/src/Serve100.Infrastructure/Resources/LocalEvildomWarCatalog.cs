using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 PVF 读取魔界大战各模式的节点地图。每组 6 张连号：首张最终图螺旋王座，
/// 接着四个常规节点，最后是隐藏图吉赛尔实验室。只接受带 [evildom war dungeon] 的地图。
/// </summary>
public static class LocalEvildomWarCatalog
{
    // 模式号与 C12 的 semiRaidMode 一致：0 普通、1 困难、2 引导、4 挑战、6 单人。
    private static readonly (ushort Mode,uint First,byte Capacity,byte Level)[] Groups=
        [(0,5416,4,95),(1,5422,4,95),(2,5436,1,95),(4,100000225,1,100),(6,100002670,1,95)];

    private const string RulesPath="etc/semiraid/evildomwar/evildomwar.etc";
    // [reward group items]：组号后每 5 列一行；[reward data list]：模式号后跟要抽的组号。
    internal static ImmutableDictionary<ushort,ImmutableArray<ImmutableArray<LocalEvildomWarRewardRow>>> Rewards(string text)
    {
        static int[][] Lists(string value,string tag)=>Regex.Matches(value,@"\["+tag+@"\]\s*([-\d\s]+)\[/"+tag+@"\]")
            .Select(m=>m.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray()).ToArray();
        var groups=Lists(text,"reward group items").ToDictionary(v=>v[0],v=>
        {
            if((v.Length-1)%5!=0)throw new InvalidDataException("Evildom reward group row is truncated");
            return v.Skip(1).Chunk(5).Select(r=>new LocalEvildomWarRewardRow(checked((byte)r[0]),checked((byte)r[1]),
                r[2]<0?0:(uint)r[2],checked((uint)r[3]),r[4]>=0?r[4]:throw new InvalidDataException("Evildom reward weight is negative"))).ToImmutableArray();
        });
        return Lists(text,"reward data list").ToImmutableDictionary(v=>checked((ushort)v[0]),v=>v.Skip(1).Select(g=>groups[g]).ToImmutableArray());
    }

    public static LocalEvildomWarRules? Load(PvfResourceProvider resources,LocalPvfItemTemplates? items=null)
    {
        const int budget=1048576;
        try
        {
            var dungeons=resources.ReadIndex("dungeon",budget);
            var maps=resources.ReadIndex("map",budget);
            var monsters=resources.ReadIndex("monster",budget);
            var modes=ImmutableDictionary.CreateBuilder<ushort,LocalEvildomWarMode>();
            foreach(var group in Groups)
            {
                var nodes=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(6);
                // 单个模式资源缺失（如挑战模式引用的地图不在 PVF 中）只跳过该模式，不拖垮其它模式。
                try
                {
                for(uint id=group.First;id<group.First+6;id++)
                {
                    if(!dungeons.Entries.TryGetValue(id,out string? path))break;
                    string text=resources.ReadText(path,budget);
                    if(!Regex.IsMatch(text,@"(?m)^\[evildom war dungeon\]"))break;
                    var definition=LocalDungeonCatalog.ParseDefinition(id,text,
                        map=>resources.ReadDungeonMapText(maps.Entries[map],budget),code=>monsters.Entries.ContainsKey(code),mainline:true);
                    if(definition is null||definition.Rooms.IsDefaultOrEmpty)break;
                    // PVF 声明 [no fatigue]/[enter without fatigue]：节点入场和过图都不扣疲劳。
                    nodes.Add(definition with {EntryFatigueCost=0,RoomFatigueCost=0});
                }
                }
                catch(Exception e) when(e is InvalidDataException or KeyNotFoundException or OverflowException){continue;}
                if(nodes.Count!=6)continue;
                var all=nodes.MoveToImmutable();
                modes[group.Mode]=new(group.Mode,group.Capacity,group.Level,all[..5],all[5]);
            }
            if(modes.Count==0)return null;
            var rewards=Rewards(resources.ReadText(RulesPath,budget));
            // 物品模板按需加载，不提前准备的话 Get 永远返回空，奖励发不出去。
            if(items is not null)
                foreach(uint id in rewards.Where(r=>modes.ContainsKey(r.Key)).SelectMany(r=>r.Value).SelectMany(g=>g)
                    .Select(r=>r.Item).Where(id=>id!=0).Distinct())
                {
                    // 单件解析不了只影响发奖（结算时会提示），不关掉整个玩法。
                    try{items.Prepare([id]);if(items.Get(id) is null)items.PrepareGm(id);}
                    catch(Exception e) when(e is InvalidDataException or KeyNotFoundException){}
                }
            return new LocalEvildomWarRules(modes.ToImmutable()){Rewards=rewards};
        }
        catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or OverflowException)
        {return null;}
    }
}
