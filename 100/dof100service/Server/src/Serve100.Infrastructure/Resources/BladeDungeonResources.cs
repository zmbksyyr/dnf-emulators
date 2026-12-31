using System.IO;

namespace Serve100.Infrastructure.Resources;

// 320–322 由客户端选图和服务端加载共用。各区域十个阶段共享房间。
// 脚本路径来自 100 版 PVF，早期发行包只保留文件，未挂入 dungeon.lst / map.lst。
internal static class BladeDungeonResources
{
    private static readonly (string Script,string Folder,uint First,uint Last)[] BladeAreas=
    [
        ("mirkwood","mirkwood",100002050,100002056),
        ("thunderland","thunderland",100002543,100002551),
        ("frost_mirkwood","frost_mirkwood",100002570,100002577),
        ("grakkarak_burning","grakkarak_burning",100002579,100002585),
        ("shadow_thunderland","shadow_thunderland",100002598,100002606),
        ("grozni","grozny",400003117,400003126),
        ("astraythief","astraythief",400003127,400003135),
        ("villageoftemptation","villigeoftemptation",400003136,400003143),
        ("danceingbutterfly","bloodbutterfly",400003105,400003116),
        ("suspiciousvillage","suspiciousvillage",400003145,400003157),
        ("time_plaza","time_plaza",400004174,400004183),
        ("canyon_of_beast","canyon_of_beast",400004195,400004206),
        ("hideout_of_fear","hideout_of_fear",400004207,400004215),
        ("gust_zone","gust_zone",400004216,400004225),
        ("forest_of_redwitch","forest_of_redwitch",400004226,400004235)
    ];
    private static string BladeMapFile(int area,uint map)
    {
        var (_,folder,first,last)=BladeAreas[area];
        if(map<first||map>last)throw new InvalidDataException("Blade stage names a room outside its area");
        int row=(int)(map-first);
        return area switch
        {
            0 when map==100002056=>"mirkwood_h",
            <5=>$"{folder}_{row+1}",
            5=>"grozny"+new[]{"01","02","03","08","10","11","12","14","16","13"}[row],
            6 or 8=>folder+(row+1),
            7=>folder+new[]{1,2,3,4,6,7,10,15}[row],
            // 疑惑之村沿用老图的文件名。400003148 在 (0,1)，出口为右和下，对应 (2,1)。
            9=>map switch
            {
                400003145=>"(1,4)normal",400003146=>"(1,3)normal_1",400003147=>"(1,5)normal",
                400003148=>"(2,1)normal",400003149=>"(2,2)normal",400003151=>"(2,5)start",
                400003152=>"(3,0)boss",400003153=>"(3,1)normal",400003154=>"(3,2)normal",
                400003155=>"(3,3)normal",400003157=>"(3,5)normal",
                _=>throw new InvalidDataException("Unknown Blade village room")
            },
            _=>map+(map==first?"_start":map==last?"_boss":"")
        };
    }

    internal static (string Dungeon,Func<uint,string> Room) Paths(uint id)
    {
        const string root="Contents/2021/BladeAreaDungeon";
        int index=checked((int)(id-400001401)),area=index/10,stage=index%10+1;
        string region=area switch {<5=>"grand_flores",<10=>"northmyre",_=>"metro_center"};
        var (script,folder,_,_)=BladeAreas[area];
        string dungeon=$"{root}/Dungeon/{region}/{script}_{stage}.dgn";
        string Room(uint map)=>$"{root}/Map/{region}/{folder}/{BladeMapFile(area,map)}.map";
        return (dungeon,Room);
    }
}
