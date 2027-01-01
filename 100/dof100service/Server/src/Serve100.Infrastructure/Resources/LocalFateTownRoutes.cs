using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Composes only the proved native NPC activity route with existing ordinary routes.</summary>
public sealed class LocalFateTownRoutes(ILocalTownRoutes ordinary,ILocalFateCatalog fate) : ILocalTownRoutes
{
    public LocalTownLayout Layout(ushort town,ushort area,LocalCharacter? character=null)=>ordinary.Layout(town,area,character);
    public bool IsRoom(ushort town,ushort area)=>ordinary.IsRoom(town,area);
    public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>ordinary.RoomExit(town,area,level);
    public LocalTownPoint? RoomEntry(ushort town,byte level)=>ordinary.RoomEntry(town,level);
    public LocalTownPoint? RoomEntry(ushort town,ushort area,byte level)=>ordinary.RoomEntry(town,area,level);
    public LocalTownPoint? RoomEntry(LocalCharacter character)=>ordinary.RoomEntry(character);
    public LocalTownPoint? LoginRoomReturnPoint(LocalCharacter character)=>ordinary.LoginRoomReturnPoint(character);
    public bool RecordsRoomReturnFrom(ushort town,ushort area)=>ordinary.RecordsRoomReturnFrom(town,area);
    public bool HasNpc(LocalCharacter character,LocalQuestNpcRangeTarget target)=>ordinary.HasNpc(character,target);
    public bool HasQuestNpc(LocalCharacter character,uint npc)=>ordinary.HasQuestNpc(character,npc);
    public bool NearQuestNpc(LocalCharacter character,uint npc)=>ordinary.NearQuestNpc(character,npc);
    public bool AllowsMovement(LocalCharacter character,LocalTownPoint point)=>
        LocalTownRules.SameArea(LocalTownRules.Point(character),point) && (ordinary.AllowsMovement(character,point)
            || fate.Definition is {} definition && point.Town==definition.Town.Camp.Town && point.Area==definition.Town.Camp.Area
                && character.Level>=definition.MinimumLevel && point.X<=short.MaxValue && point.Y<=short.MaxValue);
    public bool AllowsPosition(LocalCharacter character,LocalTownPoint point)=>ordinary.AllowsPosition(character,point)
        || fate.Definition is {} definition && point.Town==definition.Town.Camp.Town && point.Area==definition.Town.Camp.Area
            && character.Level>=definition.MinimumLevel && point.X<=short.MaxValue && point.Y<=short.MaxValue;
    public bool AllowsTransition(LocalCharacter character,LocalTownPoint from,LocalTownPoint to)=>ordinary.AllowsTransition(character,from,to);
    public bool AllowsSeriaWarp(LocalCharacter character,LocalTownPoint from,LocalTownPoint to,byte kind)=>ordinary.AllowsSeriaWarp(character,from,to,kind);
    public int? DungeonGate(ushort town,ushort area)=>fate.Definition is {} definition
        && town==definition.Town.Camp.Town && area==definition.Town.Camp.Area
        ?definition.Town.Gate:ordinary.DungeonGate(town,area);
    public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>ordinary.AllowsPosition(town,area,level,x,y)
        || fate.Definition is {} definition && town==definition.Town.Camp.Town && area==definition.Town.Camp.Area
            && level>=definition.MinimumLevel && x<=short.MaxValue && y<=short.MaxValue;
    public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>ordinary.AllowsTransition(from,to,level);
    public bool AllowsNpcTransition(LocalTownPoint from,LocalTownPoint to,byte level,uint npc)
    {
        if(fate.Definition is not {} definition || level<definition.MinimumLevel)return false;
        var route=definition.Town;
        return LocalTownRules.SameArea(from,route.Seria) && to==route.Camp && npc==route.CampNpc
            && ordinary.AllowsPosition(from.Town,from.Area,level,from.X,from.Y);
    }
    public bool AllowsNpcTransition(LocalTownPoint from,LocalTownPoint to,LocalCharacter character,uint npc)
    {
        if(fate.Definition is not {} definition || character.Level<definition.MinimumLevel)return false;
        var route=definition.Town;
        if(npc==0)return LocalTownRules.SameArea(from,route.Camp)
            && LocalTownRules.SameArea(to,route.Seria) && to.Direction==route.Seria.Direction
            && ordinary.AllowsPosition(character,to);
        return character.Gameplay.Quests.Cleared.GetValueOrDefault(route.EntryQuest)!=0
            && AllowsNpcTransition(from,to,character.Level,npc);
    }
}
