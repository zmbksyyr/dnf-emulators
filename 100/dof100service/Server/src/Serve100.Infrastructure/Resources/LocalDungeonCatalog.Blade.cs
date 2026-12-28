using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    // 320–322 的 worldmap 保留 150 条选择行。当前 dungeon.lst / map.lst 未列这些脚本。
    // 同一地下城的十个阶段共用房间，怪物等级从选中的 DGN 计算。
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

    internal LocalDungeonDefinition BladeArea(uint id)
    {
        const string root="Contents/2021/BladeAreaDungeon";
        int index=checked((int)(id-400001401)),area=index/10,stage=index%10+1;
        string region=area switch {<5=>"grand_flores",<10=>"northmyre",_=>"metro_center"};
        var (script,folder,_,_)=BladeAreas[area];
        string text=resources.ReadText($"{root}/Dungeon/{region}/{script}_{stage}.dgn",Budget);
        // 只有第 1、6 阶段列出各自五档，其他阶段以 parent 和 next level 标识其位置。
        long parent=id-(stage-1)%5;
        if(Scalar(text,"difficulty another dungeon parent",-1)!=parent
            ||Scalar(text,"difficulty another dungeon next level",0)!=(stage==10?-1L:id+1L)
            ||id==parent&&!Numbers(Section(text,"difficulty another dungeon")).SequenceEqual(Enumerable.Range(0,5).Select(i=>parent+i))
            ||Scalar(text,"limit party count",0)!=1||Section(text,"dungeon type").Trim().Trim('`')!="character growth event dungeon")
            throw new InvalidDataException($"Blade stage {id} identity or solo requirement changed");
        // 此处的 [difficulty dropitem list] 只有一行预览道具，不能按普通副本的五档奖励解析。
        text=Regex.Replace(text,@"(?s)\[difficulty dropitem list\].*?\[/difficulty dropitem list\]","");
        var monsters=resources.ReadIndex("monster",Budget);var aics=resources.ReadIndex("aicharacter",Budget);
        var d=ParseDefinition(id,text,map=>resources.ReadDungeonMapText(
            $"{root}/Map/{region}/{folder}/{BladeMapFile(area,map)}.map",Budget),
            code=>monsters.Entries.ContainsKey(code),0,true,code=>aics.Entries.ContainsKey(code));
        if(d is not {MinimumLevel:17}||!d.Rooms.Any(r=>d.IsBossRoom(r)&&r.Monsters.Any(m=>m.Type==3&&!m.Dummy)))
            throw new InvalidDataException("Blade stage requires its declared combat boss");
        return d with {PartyLimit=1,EventDungeon=true,UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false};
    }
    private ImmutableArray<uint> BladeSelectors(int gate,LocalCharacter character)
    {
        if(!LocalBladeStory.AllowsTown(character,132)||quests?.Get((ushort)(12443+gate-320))
            is not {Kind:LocalQuestKind.HuntMonster,UnsupportedReason:null} guide)return [];
        return guide.DestinationDungeons.Select(id=>(uint)id).ToImmutableArray();
    }
}
