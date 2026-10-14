using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Composes only the proved native NPC activity route with existing ordinary routes.</summary>
public sealed class LocalFateTownRoutes(ILocalTownRoutes ordinary,ILocalFateCatalog fate) : ILocalTownRoutes
{
    public bool IsRoom(ushort town,ushort area)=>ordinary.IsRoom(town,area);
    public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>ordinary.RoomExit(town,area,level);
    public LocalTownPoint? RoomEntry(ushort town,byte level)=>ordinary.RoomEntry(town,level);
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
        if(npc==0)return LocalTownRules.SameArea(from,route.Camp) && to==route.Seria;
        return character.Gameplay.Quests.Cleared.GetValueOrDefault(route.EntryQuest)!=0
            && AllowsNpcTransition(from,to,character.Level,npc);
    }
}
