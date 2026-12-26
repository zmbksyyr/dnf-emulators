using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    // DTT 普通/困难的起点、关卡顺序、实际怪物和通行方向均由本版 DGN 和 MAP 决定。
    private LocalDungeonDefinition? EmpireArenaDungeon(uint id,byte difficulty,uint seed)
    {
        if(!LocalEmpireArenaRules.Supported(id)||difficulty!=0)return null;
        var maps=resources.ReadIndex("map",Budget);
        var monsters=resources.ReadIndex("monster",Budget);
        var text=resources.ReadText(resources.ReadIndex("dungeon",Budget).Entries[id],Budget);
        var parsed=ParseDefinition(id,text,map=>resources.ReadDungeonMapText(maps.Entries[map],Budget),
            code=>monsters.Entries.ContainsKey(code),0,true);
        if(parsed is null||parsed.MinimumLevel!=90||parsed.Rooms.Length!=(id==320?6:8))return null;
        var rooms=parsed.Rooms.Select(room=>
        {
            if(room.X==0)return room;
            uint target=LocalEmpireArenaRules.Target(room.MapId);
            if(target==0||room.Monsters.Count(m=>m.Code==target)!=1)
                throw new InvalidDataException("帝国竞技场关卡缺少指定目标");
            // 小蜘蛛和分身不是过关条件。
            return room with {Monsters=room.Monsters.Select(m=>m with {BlocksRoom=m.Code==target}).ToImmutableArray()};
        }).ToImmutableArray();
        return parsed with {Rooms=rooms,Start=rooms.Single(r=>r.X==0),EntryFatigueCost=0,RoomFatigueCost=0,
            PartyLimit=1,DisableDrops=true,DisableExperience=true,DisableClearReward=true,UsesOrdinaryRewards=false,
            UsesOrdinaryMonsterDrops=false,DedicatedDropsOnly=true,SelectableDifficulties=[0]};
    }
}
