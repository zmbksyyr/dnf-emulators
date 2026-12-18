using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    // 2026-12-18 04:17:50，怀隐的 C36 明确落在 510/263。李博士本人的地图坐标是 511/192。
    // 李博士的 [move town] 指向星罗馆的 400001092，[enter town] 不作为反向传送许可。
    private static NpcWarp? ReadMiangNpcWarp(IReadOnlyDictionary<AreaKey,Area> areas,
        IReadOnlyDictionary<string,Map> maps,IReadOnlyDictionary<uint,string>? definitions,Gaps gaps)
    {
        var origin=new AreaKey(125,0);var destination=new AreaKey(122,0);
        if(!areas.TryGetValue(origin,out var source)||!areas.TryGetValue(destination,out var target))return null;
        var huaiyin=new TownNpcPlacements.Placement(400001114,679,232);
        var doctor=new TownNpcPlacements.Placement(400001093,511,192);
        if(source.Permission.Level!=100||!source.Permission.All.Contains((ushort)8717)||target.Permission.Level!=17
            ||!MatchesNpc(source,huaiyin,["`[move town]`","400001093","`[odd tool real]`","0","`[odd tool virtual]`","0",
                "`[disjoint item]`","0","`[compass tool]`","0"])
            ||!MatchesNpc(target,doctor,["`[move town]`","400001092","`[enter town]`","400001114"]))
        {
            gaps.Add(origin,"npc/400001114+400001093","Miang NPC roles, placements or permissions differ from the observed transfer");
            return null;
        }
        return new(origin,destination,huaiyin,doctor,new LocalTownPoint(122,0,510,263,5),NpcWarpKind.MiangToObservatory);

        bool MatchesNpc(Area area,TownNpcPlacements.Placement placement,string[] role)
        {
            if(definitions is null||!definitions.TryGetValue(placement.Id,out var script)
                ||!maps.TryGetValue(area.Path,out var map)||!map.Npcs.Where(n=>n.Id==placement.Id).SequenceEqual([placement])
                ||BareTagCount(script,"role")!=1||BareTagCount(script,"/role")!=1||BareTagCount(script,"npc role data")!=0)return false;
            var roles=Blocks(script,"role");
            return roles.Count==1&&Tokens(roles[0].Groups[1].Value).SequenceEqual(role);
        }
    }
}
