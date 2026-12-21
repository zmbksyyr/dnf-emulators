namespace Serve100.Game;

// Quest12176 has a battle actor and a separate cinematic terminal, not the
// repeatable Wisdom pillar. Both keep distinct spawn identities and receipts.
public static class LocalWisdomStory
{
    public static bool Layer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:100000197,MazeIndex:0}&&definition.QuestConnections.SetEquals([12176])
            &&room is {MapId:100000485,X:2,Y:0,Monsters.Length:1,MapAliases.Count:0}
            &&room.Monsters[0] is {Code:109011083,Level:135,Type:0,Dummy:false,BlocksRoom:true}
            &&room.CinematicLayer is {MapId:100000656,X:2,Y:0,Monsters.Length:1,Companions.Length:0} scene
            &&scene.Monsters[0] is {Code:107002770,Level:135,Type:3,Dummy:true,BlocksRoom:true};
    public static bool CombatLayer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>Layer(definition,room)||LocalWeiyangStory.Layer(definition,room);
    public static bool Loaded(LocalDungeonState run)=>run.InCinematicLayer&&run.Room is {} room
        &&CombatLayer(run.Definition,room)&&run.InitializedLayers.Contains((room.X,room.Y));
    public static LocalDungeonRoom Room(LocalDungeonState run)=>run.Room is {} room&&CombatLayer(run.Definition,room)
        &&run.InitializedLayers.Contains((room.X,room.Y))&&(run.InCinematicLayer||run.DungeonCleared)
            ?room.CinematicLayer!:run.Room??run.Definition!.Start;
    public static IEnumerable<LocalDungeonRoom> CombatRooms(LocalDungeonDefinition definition)
        =>LocalDungeonNavigation.OrderedRooms(definition).SelectMany(room=>CombatLayer(definition,room)?new[]{room,room.CinematicLayer!}:new[]{room});
}
