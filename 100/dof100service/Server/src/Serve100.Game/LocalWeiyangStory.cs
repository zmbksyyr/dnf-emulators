namespace Serve100.Game;

// 云珂的 8720 只在电影切换后的第二张地图销毁首领。第一张空场景不能作为清图依据。
public static class LocalWeiyangStory
{
    public const uint Dungeon=400000186;
    public const ushort Quest=8720;
    public const string QuestHash="320B674A3A3215E82F5824DDF72BB564A36CFD0C1E1CCD0E11AA0A48976B5D40";
    public static bool Layer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:Dungeon,MazeIndex:0,Difficulty:1,BossX:6,BossY:1}
            &&definition.QuestConnections.SetEquals([Quest])
            &&room is {MapId:400000709,X:6,Y:1,Monsters.Length:0,Companions.Length:0,MapAliases.Count:0}
            &&room.CinematicLayer is {MapId:400000708,X:6,Y:1,Monsters.Length:1,Companions.Length:0,CinematicDestroys.Length:1} layer
            &&layer.Monsters[0] is {Code:407000676,Level:95,Type:3,Dummy:false,BlocksRoom:true,AiScriptIndex:null}
            &&layer.CinematicDestroys[0] is {Index:0,Movie:400000065,TriggerIndex:null};
}
