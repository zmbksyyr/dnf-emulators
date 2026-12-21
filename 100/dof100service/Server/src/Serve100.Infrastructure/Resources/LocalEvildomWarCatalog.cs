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

    public static LocalEvildomWarRules? Load(PvfResourceProvider resources)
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
            return modes.Count==0?null:new(modes.ToImmutable());
        }
        catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or OverflowException)
        {return null;}
    }
}
