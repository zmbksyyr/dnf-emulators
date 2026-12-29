namespace Serve100.Game;

// Shared by selector, room events, movie callbacks, hand-in and persisted proof validation.
public static class LocalQuestRoute
{
    public static bool Connected(LocalDungeonDefinition dungeon,LocalQuestDefinition quest)
        =>dungeon.QuestConnections.Contains(quest.Id)||quest.Parent!=0&&dungeon.QuestConnections.Contains(quest.Parent);

    public static bool MapOnly(LocalQuestDefinition quest)
        =>quest is {Grade:"side",Kind:LocalQuestKind.ClearMap,UnsupportedReason:null,
            DestinationDungeons.IsEmpty:true,Data:[>0],Parent:0,Children.IsEmpty:true};

    public static bool MatchesClearMap(LocalQuestDefinition quest,uint dungeon,uint map)
        =>quest is {Kind:LocalQuestKind.ClearMap,Data:[>0,..]}&&quest.Data[0]==map
            &&(quest.DestinationDungeons.IsEmpty||quest.DestinationDungeons.Contains(checked((int)dungeon)));

    public static bool AllowsMovie(LocalQuestDefinition quest,uint dungeon,uint map)
        =>quest.DestinationDungeons.Contains(checked((int)dungeon))||MapOnly(quest)&&MatchesClearMap(quest,dungeon,map);

    public static bool HasPendingMovie(LocalCharacter character,ILocalQuestCatalog quests,
        LocalDungeonDefinition dungeon,LocalDungeonRoom room)
        =>character.Gameplay.Quests.Active.Any(pair=>pair.Value.Remaining is [>0]
            &&quests.Get(pair.Key) is {Kind:LocalQuestKind.Cinematic,UnsupportedReason:null,DungeonCinematicTarget:{} movie} quest
            &&Connected(dungeon,quest)&&AllowsMovie(quest,dungeon.Id,movie.Map)
            &&(movie.Map==room.MapId||movie.Map==room.CinematicLayer?.MapId));

    public static bool ContainsMap(LocalDungeonRoom room,uint map)
        =>room.MapId==map||room.MapAliases.Contains(map)
            ||room.CinematicLayer is {} layer&&(layer.MapId==map||layer.MapAliases.Contains(map));
}
