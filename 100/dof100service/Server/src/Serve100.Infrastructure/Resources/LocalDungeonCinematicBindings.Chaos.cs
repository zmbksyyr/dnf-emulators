using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class LocalDungeonCinematicBindings
{
    // 阿文图斯。两次切图来自怪物死亡电影，最后一段来自回程落点的被动物件。
    // 它不属于从地图 ACT 直接播放、只需等待基础首领的单段销毁。
    private LocalDungeonRoom BindChaos(LocalDungeonDefinition definition,LocalDungeonRoom room)
    {
        if(definition is not {Id:LocalChaosStory.Dungeon,MazeIndex:0,BossX:0,BossY:0,BasisLevel:100,Start.MapId:100003319}
            ||!definition.QuestConnections.SetEquals([LocalChaosStory.Quest])
            ||room is not {MapId:LocalChaosStory.Outer,X:0,Y:0,MapAliases.Count:0,Companions.Length:0,
                CinematicPrelude:null,CinematicLayer:{MapId:LocalChaosStory.Inner,X:0,Y:0,Companions.Length:0} stage}
            ||!room.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{109012976,109012883,109012884,109012887,109012888,109013064,75099})
            ||!room.PassiveObjectCodes.Contains(109080041U))
            throw new InvalidDataException("Aventus quest room or stage changed");

        var evidence=new List<string>();
        string Read(string path,bool map=false)
        {
            string source=map?resources.ReadDungeonMapText(path,Budget):resources.ReadText(path,Budget);
            evidence.Add(path+":"+Hash(source));
            return source;
        }
        static string Normalize(string source)=>Regex.Replace(source,@"\s+"," ",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2)).Trim();
        static void Require(bool value,string what)
        {
            if(!value)throw new InvalidDataException("Aventus story resource changed: "+what);
        }
        string outerPath=_index.Entries[room.MapId];
        string outer=Read(outerPath,true),inner=Read(_index.Entries[stage.MapId],true);
        Require(All(outer,@"^\[basic action\]\s*\x60Action[/\\]100003323\.act\x60").Count==1
            &&All(outer,@"(?<!\d)109080041\s+1311\s+424\s+0\b").Count==1,"map action and return position");
        string opening=Read(outerPath[..(outerPath.LastIndexOf('/')+1)]+"Action/100003323.act");
        Require(Normalize(opening)=="[TRIGGER] [ON START MAP] [DO BEHAVIOR] [ME] 0 [/TRIGGER] [BEHAVIOR] [CINEMATIC] 12973 [/BEHAVIOR]","opening");
        var monsters=resources.ReadIndex("monster",Budget).Entries;
        var cast=LocalDungeonCatalog.ParseCombatLayerActors(inner,code=>monsters.ContainsKey(code),null,definition.BasisLevel);
        Require(cast is [{Code:109013004,Type:0,Dummy:false},{Code:75099,Type:0,Dummy:false}]
            &&!inner.Contains("[ai character]",StringComparison.OrdinalIgnoreCase),"inner actors");
        foreach(uint code in room.Monsters.Select(m=>m.Code).Concat(cast.Select(m=>m.Code)).Distinct())
        {
            string monster=Read(monsters[code]);
            if(code is 109012976 or 109013004)
            {
                uint movie=code==109012976?12974u:12975u;
                var death=All(monster,@"^\[die cinematic\]\s*(\d+)\s*\x60stay\x60\s*\[/die cinematic\]");
                Require(death.Count==1&&uint.Parse(death[0].Groups[1].Value)==movie,"death cinematic");
            }
        }

        // 此版完整物件索引另有空路径，不能把所有条目都当作正常资源加载。
        var entry=All(resources.ReadText("list/passiveobject.lst",Budget),@"(?<!\d)109080041\s*\x60([^\x60]+)\x60");
        Require(entry.Count==1,"return object index");
        string passivePath=entry[0].Groups[1].Value.Replace('\\','/');
        string passive=Read(passivePath);
        Require(All(passive,@"^\[basic action\]\s*\x60Action[/\\]Distance\.act\x60").Count==1,"return object action");
        string action=Read(passivePath[..(passivePath.LastIndexOf('/')+1)]+"Action/Distance.act");
        Require(Normalize(action)=="[TRIGGER] [LIMIT] 1 [CHECK TIME] 100 [WHICH] [ALL CHARACTER TEAM] [CHECKUP] [DISTANCE] [<=] [2] [/CHECKUP] "
            +"[DO BEHAVIOR] [ME] 0 [/TRIGGER] [BEHAVIOR] [CINEMATIC] 12976 [/BEHAVIOR]","return distance trigger");

        string Movie(uint id,uint map)
        {
            string text=Read(_movies.Entries[id]);
            var maps=All(text,@"^\[MAP\]\s*(\d+)");
            Require(maps.Count==1&&uint.Parse(maps[0].Groups[1].Value)==map,"cinematic scene");
            return text;
        }
        static bool ChangesTo(string movie,int x,int y)
        {
            var changes=All(movie,@"\[CHANGE MAP\](.*?)\[/CHANGE MAP\]");
            return changes.Count==1&&Normalize(changes[0].Groups[1].Value)==
                $"[X MIN] {x} [X MAX] {x} [Y MIN] {y} [Y MAX] {y} [Z MIN] 0 [Z MAX] 0 [CHARACTER VIEW] 1";
        }
        _=Movie(12973,room.MapId);
        string entryMovie=Movie(12974,room.MapId),returnMovie=Movie(12975,stage.MapId),ending=Movie(12976,room.MapId);
        Require(ChangesTo(entryMovie,137,208)&&ChangesTo(returnMovie,1311,424),"battle transitions");
        Require(DestroyedActors(entryMovie,room).ToArray() is [(5,false,false)],"cinematic proxy");
        var destroyed=DestroyedActors(ending,room).ToArray();
        Require(destroyed.All(r=>r.Hidden&&r.Group)&&destroyed.Select(r=>r.Index).Order().SequenceEqual(new byte[]{0,1,2,3,4,5,6}),
            "return movie group");

        string hash=Hash(string.Join('\n',evidence));
        _transitions[room.MapId]=hash;
        // 12974 已移除 5 号代理，12976 又包含真实首领和代理，不能再给它们记一次死亡。
        var rules=ImmutableArray.CreateBuilder<LocalDungeonCinematicDestroyRule>();
        foreach(byte index in new byte[]{1,2,3,4,6})rules.Add(new(index,12976,0,hash));
        var projected=room with
        {
            Monsters=room.Monsters.SetItem(5,room.Monsters[5] with {BlocksRoom=false}),
            CinematicDestroys=rules.ToImmutable(),TransitionDeaths=[0],
            CinematicLayer=stage with {IndependentStage=true,Monsters=cast.SetItem(1,cast[1] with {BlocksRoom=false})}
        };
        Require(LocalChaosStory.IsRoom(definition,projected),"bound actors");
        return projected;
    }
}
