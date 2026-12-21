using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 PVF 读取流放者山脉各模式的五张节点图（资源顺序，类别 0/0/0/1/2）。
/// 只接受 [dungeon type] 为 `Mt range of exile` 的地图。
/// </summary>
public static class LocalExileCatalog
{
    // 模式号与 C12 的 semiRaidMode 一致：0 普通（4 人）、2 引导、6 单人。普通第二张图是 100000490，不连号。
    private static readonly (ushort Mode,byte Capacity,uint Count,uint[] Nodes)[] Groups=
    [
        (0,4,100000381,[100000377,100000490,100000379,100000380,100000381]),
        (2,1,100000386,[100000382,100000383,100000384,100000385,100000386]),
        (6,1,100000381,[100002664,100002665,100002666,100002667,100002668]),
    ];

    public static LocalExileRules? Load(PvfResourceProvider resources)
    {
        const int budget=1048576;
        try
        {
            var dungeons=resources.ReadIndex("dungeon",budget);
            var maps=resources.ReadIndex("map",budget);
            var monsters=resources.ReadIndex("monster",budget);
            var modes=ImmutableDictionary.CreateBuilder<ushort,LocalExileMode>();
            foreach(var group in Groups)
            {
                var nodes=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(5);
                // 单个模式资源缺失只跳过该模式，不拖垮其它模式。
                try
                {
                foreach(uint id in group.Nodes)
                {
                    if(!dungeons.Entries.TryGetValue(id,out string? path))break;
                    string text=resources.ReadText(path,budget);
                    if(!Regex.IsMatch(text,@"(?m)^`Mt range of exile`"))break;
                    var definition=LocalDungeonCatalog.ParseDefinition(id,text,
                        map=>resources.ReadDungeonMapText(maps.Entries[map],budget),code=>monsters.Entries.ContainsKey(code),mainline:true);
                    if(definition is null||definition.Rooms.IsDefaultOrEmpty)break;
                    // PVF 声明 [no fatigue]/[enter without fatigue]。
                    nodes.Add(definition with {EntryFatigueCost=0,RoomFatigueCost=0});
                }
                }
                catch(Exception e) when(e is InvalidDataException or KeyNotFoundException or OverflowException){continue;}
                if(nodes.Count!=5)continue;
                modes[group.Mode]=new(group.Mode,group.Capacity,100,group.Count,nodes.MoveToImmutable());
            }
            return modes.Count==0?null:new(modes.ToImmutable());
        }
        catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or OverflowException)
        {return null;}
    }
}
