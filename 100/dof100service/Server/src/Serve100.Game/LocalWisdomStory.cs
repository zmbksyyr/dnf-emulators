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
    // 12171 首房末行 [monster team] 0、[monster follow type] follow。
    // 13405 要跨房引用此演员，13406 在悲鸣洞穴层开场将它无奖励销毁。
    public static int StormEscortIndex(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:100000196,MazeIndex:0}&&definition.QuestConnections.SetEquals([12171])
            &&room is {MapId:100000486,X:0,Y:0,Monsters.Length:8}
            &&room.Monsters[7] is {Code:107001260,Type:0,BlocksRoom:false,Dummy:false,AiScriptIndex:null}?7:-1;
    public static bool StormLayer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:100000196,MazeIndex:0}&&definition.QuestConnections.SetEquals([12171])
            &&room is {MapId:100000487,X:1,Y:0,Monsters.Length:5,MapAliases.Count:0}
            &&room.Monsters.All(m=>m is {Code:210,Level:135,Type:0,Dummy:false,BlocksRoom:true})
            &&room.CinematicLayer is {MapId:100000488,X:1,Y:0,Monsters.Length:5,Companions.Length:0} layer
            &&layer.Monsters.All(m=>m is {Code:1088,Level:135,Type:0,Dummy:false,BlocksRoom:true});
    public static bool CombatLayer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>Layer(definition,room)||LocalWeiyangStory.Layer(definition,room)||StormLayer(definition,room)
            ||SkyCastleStage(definition,room);
    // 12308 在 Loaded 后替换 Room，但舞台的 9 个演员不能复用原房 5 个槽位：
    // 否则末 4 个编号会撞到先前到访的剧情房，结算也会用错误的地图回放击杀。
    internal static bool SkyCastleStage(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:100000326}&&room is {MapId:100001177,X:2,Y:0,CinematicLayer:{MapId:100001178,X:2,Y:0}};
    public static bool Loaded(LocalDungeonState run)=>run.InCinematicLayer&&run.Room is {} room
        &&CombatLayer(run.Definition,room)&&run.InitializedLayers.Contains((room.X,room.Y));
    /// <summary>12176 剧情层的终点死亡就是通关：客户端播完演出不会再发 C117，由服务端主动给通关通知。</summary>
    public static bool FinishedBy(LocalDungeonState run,ushort actor)=>run.DungeonCleared&&Loaded(run)&&run.Room is {} room
        &&Layer(run.Definition,room)&&actor==LocalDungeonNavigation.SceneActorBase(run)&&run.DeadActors.Contains(actor);
    public static LocalDungeonRoom Room(LocalDungeonState run)=>run.Room is {} room&&CombatLayer(run.Definition,room)
        &&run.InitializedLayers.Contains((room.X,room.Y))&&(run.InCinematicLayer||run.DungeonCleared)
            ?room.CinematicLayer!:run.Room??run.Definition!.Start;
    public static IEnumerable<LocalDungeonRoom> CombatRooms(LocalDungeonDefinition definition)
        =>LocalDungeonNavigation.OrderedRooms(definition).SelectMany(room=>CombatLayer(definition,room)?new[]{room,room.CinematicLayer!}:new[]{room});
}
