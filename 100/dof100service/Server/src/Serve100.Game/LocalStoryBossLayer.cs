namespace Serve100.Game;

// 同一首领在基础房和死亡演出中各出现一次。末层第 0 行沿用基础房的生成号，
// 两次报告共用同一条死亡收据，不按参考端的绝对 actor 编号匹配。
public sealed record LocalStoryBossLayer(ushort Quest,uint Dungeon,byte Maze,uint Map,uint FinalMap,
    byte Slot,uint Code,uint Movie,uint Prelude=0)
{
    public static LocalStoryBossLayer? Find(uint dungeon,int maze,uint map)=>(dungeon,maze,map) switch
    {
        (159,4,70311)=>new(3465,159,4,70311,70352,3,70177,2012),
        (160,2,70338)=>new(3468,160,2,70338,70353,7,70185,2017),
        (165,4,91697)=>new(3508,165,4,91697,91699,0,70160,2142,91698),
        (91,0,70077)=>new(3581,91,0,70077,70078,0,70136,2448),
        (193,1,70458)=>new(3851,193,1,70458,70486,0,70218,2706,70485),
        (194,5,70528)=>new(3864,194,5,70528,70530,6,70205,2716),
        (312,4,76979)=>new(3984,312,4,76979,76989,0,74652,2843),
        _=>null
    };

    public static LocalStoryBossLayer? Binding(LocalDungeonDefinition? definition,LocalDungeonRoom room)
    {
        if(definition is null||room.CinematicLayer is not {Monsters.Length:>0} layer
            ||Find(definition.Id,definition.MazeIndex,room.MapId) is not {} rule
            ||!definition.QuestConnections.Contains(rule.Quest)||!definition.IsBossRoom(room)
            ||rule.FinalMap!=layer.MapId||!room.MapAliases.Contains(layer.MapId)
            ||rule.Slot>=room.Monsters.Length||room.Monsters[rule.Slot] is not {Type:3,AiScriptIndex:null} boss
            ||boss.Code!=rule.Code||layer.Monsters[0]!=(boss with {Dummy=false})
            ||(rule.Quest==3581?layer.Monsters is not [_,{Code:65478,BlocksRoom:false}]:layer.Monsters.Length!=1))return null;
        return rule;
    }

    public static bool SharedLayer(LocalDungeonDefinition? definition,LocalDungeonRoom room)=>Binding(definition,room) is not null;
    public static bool Loaded(LocalDungeonState run)=>run is {InCinematicLayer:true,InCinematicPrelude:false,Room:{} room}
        &&SharedLayer(run.Definition,room)&&run.InitializedLayers.Contains((room.X,room.Y));
}
