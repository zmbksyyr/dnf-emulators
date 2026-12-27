using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    // 实机 C36：两条普通营地回程都不使用 NPC 的 X / Y+30，且偏移各不相同。
    // 只补原生 NPC 配对各自的实发落点，保留基于地图的落点及原有区域、脚本检查。
    private static bool IsNormalRaidReturn(NpcWarp warp,LocalTownPoint to)=>
        warp.Kind==NpcWarpKind.NormalRaid && (warp.Source,warp.Target,warp.SourceNpc,warp.TargetNpc) switch
        {
            ((115,0),(38,0),{Id:400000041,X:862,Y:315},{Id:400000040,X:2146,Y:160})
                =>to==new LocalTownPoint(38,0,2292,220,5),
            ((118,0),(60,1),{Id:400000062,X:379,Y:199},{Id:8001,X:1147,Y:190})
                =>to==new LocalTownPoint(60,1,1140,90,5),
            _=>false
        };

    // 两个普通模式营地与攻坚频道（57/59）不同，只接入 PVF 明确互指的 move town。
    private static ImmutableArray<NpcWarp> ReadNormalRaidNpcWarps(IReadOnlyDictionary<AreaKey,Area> areas,
        IReadOnlyDictionary<string,Map> maps,IReadOnlyDictionary<uint,string>? definitions,Gaps gaps)
    {
        var warps=ImmutableArray.CreateBuilder<NpcWarp>();
        Pair(Outdoor,400000040,new(115,0),400000041,90);
        Pair(new(60,1),8001,new(118,0),400000062,95);
        return warps.ToImmutable();

        void Pair(AreaKey town,uint outside,AreaKey camp,uint inside,byte level)
        {
            if(!areas.TryGetValue(camp,out var target)||!areas.TryGetValue(town,out var source))return;
            if(target.Permission.Level!=level
                ||camp.Town==118&&(!target.Permission.Any.SequenceEqual(new ushort[]{6211,6219})
                    ||!source.Permission.Any.SequenceEqual(new ushort[]{6201,6212}))
                ||Endpoint(source,outside,inside) is not {} a||Endpoint(target,inside,outside) is not {} b)
            {
                gaps.Add(camp,$"npc/{outside}+{inside}","Normal camp NPC placements, move-town roles or permissions differ");
                return;
            }
            warps.Add(new(town,camp,a,b,Landing(camp,b),NpcWarpKind.NormalRaid));
            warps.Add(new(camp,town,b,a,Landing(town,a),NpcWarpKind.NormalRaid));
        }
        TownNpcPlacements.Placement? Endpoint(Area area,uint id,uint other)
        {
            if(definitions is null||!definitions.TryGetValue(id,out var text)||BareTagCount(text,"npc role data")!=0
                ||BareTagCount(text,"role")!=1||BareTagCount(text,"/role")!=1
                ||!maps.TryGetValue(area.Path,out var map))return null;
            var roles=Blocks(text,"role");
            string[] expected=id is 400000040 or 400000041
                ?["`[move town]`",other.ToString(),"`[item shop]`","400000047"]:["`[move town]`",other.ToString()];
            if(roles.Count!=1||!Tokens(roles[0].Groups[1].Value).SequenceEqual(expected))return null;
            var rows=map.Npcs.Where(n=>n.Id==id).ToArray();
            return rows.Length==1&&rows[0].Y<=short.MaxValue-30?rows[0]:null;
        }
        static LocalTownPoint Landing(AreaKey area,TownNpcPlacements.Placement npc)=>
            new(area.Town,area.Area,npc.X,(ushort)(npc.Y+30),5);
    }
}
