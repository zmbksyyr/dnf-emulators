using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    public bool AllowsMovement(LocalCharacter character,LocalTownPoint point)
    {
        if(!LocalTownRules.SameArea(LocalTownRules.Point(character),point))return false;
        var snapshot=Current();var key=new AreaKey(point.Town,point.Area);
        if(Position(snapshot,key,character.Level,point.X,point.Y,character))return true;
        // A final hand-in closes admission while the return NPC remains reachable.
        // Retain every other resource condition and signed coordinate bound.
        ushort last=key switch { (82,0)=>6423,(75,0)=>6066,_=>0 };
        return last!=0 && character.Gameplay.Quests.Cleared.GetValueOrDefault(last)>0
            && point.X<=short.MaxValue && point.Y<=short.MaxValue && snapshot.Areas.TryGetValue(key,out var area)
            && area.Permission.Except.SequenceEqual(new ushort[]{last})
            && (area.Permission with {Except=[]}).Allows(character.Level,character)
            && EffectiveMaps(snapshot,area,character).All(path=>snapshot.Maps.ContainsKey(path));
    }
}
