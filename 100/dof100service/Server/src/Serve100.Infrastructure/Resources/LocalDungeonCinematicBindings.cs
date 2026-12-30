using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Startup-only resource preparation. This recognizes explicit ACT triggers,
// not a general ACT interpreter or a permission inferred from off-screen positions.
internal sealed partial class LocalDungeonCinematicBindings(PvfResourceProvider resources,ILocalQuestCatalog? quests=null)
{
    private const int Budget=1048576;
    private readonly Dictionary<(uint Map,bool UpperTerminal),ImmutableArray<LocalDungeonCinematicDestroyRule>> _maps=[];
    private readonly Dictionary<uint,string> _transitions=[];
    private readonly HashSet<(uint Map,byte Slot)> _endingActors=[];
    private readonly ResourceIndex _index=resources.ReadIndex("map",Budget),_movies=resources.ReadIndex("cinematic",Budget);
    private static MatchCollection All(string text,string pattern)=>Regex.Matches(text,pattern,RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2));
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static int? FirstAwakeningEntryBehavior(uint map,string text)
    {
        if(map is not (57791 or 57792))return null;
        var match=All(text,@"\A\s*\[ON START MAP\]\s*\[LIMIT\]\s*1\s*\[WHICH\]\s*\[CHARACTER\]\s*\[DO BEHAVIOR\]\s*\[CHECKUP OBJECT\]\s*(\d+)\s*\z");
        return match.Count==1&&int.TryParse(match[0].Groups[1].Value,out int behavior)?behavior:null;
    }
    internal static int? DelayedEntryBehavior(string text)
    {
        var match=All(text,@"\A\s*\[LIMIT\]\s*1\s*\[DELAY DO BEHAVIOR\]\s*\[ME\]\s*(\d+)\s+100\s*\z");
        return match.Count==1&&int.TryParse(match[0].Groups[1].Value,out int behavior)?behavior:null;
    }
    internal LocalDungeonDefinition BindWeiyang(LocalDungeonDefinition definition)
    {
        // This digest covers the fixed DGN, all nine maps and the extra layer.
        // The sole [monster] on 400000708 is 407000676 1 0 ... [fixed] [boss].
        if(definition is not {Id:LocalWeiyangStory.Dungeon,MazeIndex:0,MinimumLevel:95,BasisLevel:95,Difficulty:1,
                Start.MapId:400000710,Rooms.Length:9,QuestConnections.Count:0,
                ResourceHash:"2B99A8BDFE5D8975CD202E53AAA0D7791A473D0180C494D95B712AF3B131FA91"}
            ||definition.Rooms.SingleOrDefault(r=>r.MapId==400000709) is not {CinematicLayer:{MapId:400000708} scene} room)
            throw new InvalidDataException("Weiyang story maze declaration changed");
        string mapPath=_index.Entries[room.MapId];
        string action=resources.ReadText(mapPath[..(mapPath.LastIndexOf('/')+1)]+"Action/Story_CMT_01_03.act",Budget);
        string transition=resources.ReadText(_movies.Entries[400000064],Budget);
        string ending=resources.ReadText(_movies.Entries[400000065],Budget);
        // 03 issues CHANGE MAP. The last scene in 04 destroys monster 0
        // without SHOW DIE or REWARD. Do not accept generic combat instead.
        if(!Serve100.Game.ResourcePins.Matches(Hash(action),"523A09531D81965D29F44107DD7BFDE7D77FBFEB39EEE3E0B6236677E231E56A","weiyang-movie-action")
            ||!Serve100.Game.ResourcePins.Matches(Hash(transition),"DE5C7B4DB753796C007DFD91061E1E80E9FFC5EB0B833AD5B9D9421B60D18704","weiyang-movie-400000064")
            ||!Serve100.Game.ResourcePins.Matches(Hash(ending),"840E70CC0EF2A3E9D6F20CC86FA5374EED37CFEEF9920C5D5D8BDB7F0EB9C245","weiyang-movie-400000065"))
            throw new InvalidDataException("Weiyang story movie transition or destruction changed");
        scene=scene with {Monsters=[new(407000676,definition.BasisLevel,3)]};
        scene=scene with {CinematicDestroys=Prepare(scene,false)};
        var boss=room with {CinematicLayer=scene};
        var story=definition with {Rooms=definition.Rooms.Replace(room,boss),QuestConnections=[LocalWeiyangStory.Quest]};
        if(!LocalWeiyangStory.Layer(story,boss))throw new InvalidDataException("Weiyang movie lacks its sole boss destruction");
        return story with {ResourceHash=Hash(string.Join('\n',definition.ResourceHash,Hash(action),Hash(transition),scene.CinematicDestroys[0].Hash))};
    }
    public LocalDungeonDefinition Bind(LocalDungeonDefinition definition)
    {
        if(definition.QuestConnections.IsEmpty||definition.Id is 100000194 or 100000325)return definition;
        var route=StoryRouteTable.Find(definition.Id,definition.MazeIndex,definition.QuestConnections,definition.Start.MapId);
        var rooms=definition.Rooms.Select(room=>
        {
            if(definition.Id==LocalChaosStory.Dungeon&&room.MapId==LocalChaosStory.Outer)
                return BindChaos(definition,room);
            if(definition.Id==100000005&&definition.MazeIndex<=2&&room.MapId==100000155+definition.MazeIndex
                &&definition.QuestConnections.SetEquals([(ushort)(6069+definition.MazeIndex)]))
                return room with {CinematicDestroys=Prepare(room,false,13705u+definition.MazeIndex)};
            if(definition.Id==21&&definition.MazeIndex==2&&definition.QuestConnections.SetEquals([3198])
                &&room.MapId==53363&&room.X==3&&room.Y==0)
                return CaptiveBeliever(room);
            if(LocalNoireCinematic.SharedLayer(definition,room))
            {
                var noireBindings=Prepare(room.CinematicLayer!,false);
                if(noireBindings.Length!=1||noireBindings[0] is not {Index:0,Movie:426,TriggerIndex:null})
                    throw new InvalidDataException("Noire layer lacks its final movie426 destruction");
                return room with {CinematicDestroys=noireBindings};
            }
            // 3508 的末场只销毁被动物件，3984 是 ACT 直接退场。其余五场由
            // 末层电影销毁第 0 行，永久收据仍属于原战斗房的那个生成位。
            if(LocalStoryBossLayer.Binding(definition,room) is {Quest:not (3508 or 3984)} ending)
            {
                var scene=room.CinematicLayer!;
                var rule=Prepare(scene,false).Single(r=>r.Index==0&&r.Movie==ending.Movie&&r.TriggerIndex is null);
                return room with {CinematicDestroys=[rule with {Index=ending.Slot}]};
            }
            if(route is not null)
            {
                room=StoryRouteTable.ProjectFriends(route,room);
                if(BindStageChain(definition,room,route) is {} chain)return chain;
                if(room.CinematicLayer is {IndependentStage:true} battle)
                    return room with {CinematicLayer=StoryRouteTable.ProjectFriends(route,battle)};
                if(quests?.Get(route.Quest) is {} quest&&LocalQuestRoute.MatchesClearMap(quest,definition.Id,route.Target))
                {
                    if(room.CinematicLayer is {PresentationOnly:true} opening&&route.First==room.MapId&&route.HasLayer(room.MapId,opening.MapId))
                        return BindOpeningStage(room,opening,route);
                    if(room.CinematicLayer is {Monsters.IsEmpty:true} stage&&stage.MapId==route.Target
                        &&route.HasLayer(room.MapId,stage.MapId))
                    {
                        if(definition.IsBossRoom(room)&&route.Boss==room.MapId)
                            return BindStage(definition,room,stage,route);
                        if(route.Boss==stage.MapId&&definition.Rooms.SingleOrDefault(r=>r.MapId==stage.MapId&&definition.IsBossRoom(r)) is {} shared)
                            return room with {CinematicLayer=stage with {SharedDestination=true,Monsters=shared.Monsters}};
                    }
                    if(definition.IsBossRoom(room)&&room.MapId==route.Target&&room.CinematicLayer is null)
                    {
                        if(definition.Rooms.Any(r=>r.CinematicLayer?.MapId==room.MapId&&route.HasLayer(r.MapId,room.MapId)))
                            return BindStageActions(room,route);
                        if(room.Monsters.Any(m=>m is {Dummy:true,Type:3}))return BindEnding(room,route);
                    }
                }
            }
            if(room.Monsters.IsEmpty||!room.MapAliases.IsEmpty||room.CinematicLayer is not null&&room.ScriptTransfer is null
                ||room.Monsters.Any(m=>m.Code==107000909))return room;
            bool upperTerminal=definition.Id==100000175&&definition.MazeIndex==1
                &&definition.QuestConnections.SetEquals([6413])&&room.MapId==100000443&&room.X==0&&room.Y==0;
            var bindings=Rules(room,upperTerminal);
            return bindings.IsEmpty?room:room with {CinematicDestroys=bindings};
        }).ToImmutableArray();
        if(rooms.SequenceEqual(definition.Rooms))return definition;
        var rules=rooms.SelectMany(r=>r.CinematicDestroys.Select(rule=>$"{r.X},{r.Y},{r.MapId}:{rule}"));
        var stages=rooms.Where(r=>r.CinematicLayer is {IndependentStage:true} or {SharedDestination:true}).Select(r=>
            $"{r.MapId}>{r.CinematicLayer!.MapId}:{_transitions.GetValueOrDefault(r.MapId)}:{string.Join(',',r.TransitionDeaths)}:{string.Join(',',r.CinematicLayer.CinematicDestroys)}"
            +string.Concat(LocalDungeonNavigation.Stages(r.CinematicLayer).Skip(1).Select(s=>$">{s.MapId}:{_transitions.GetValueOrDefault(s.MapId)}:{string.Join(',',s.CinematicDestroys)}")));
        return definition with {Rooms=rooms,Start=rooms.Single(r=>r.X==definition.Start.X&&r.Y==definition.Start.Y),
            ResourceHash=Hash(definition.ResourceHash+"\n"+string.Join('\n',rules.Concat(stages)))};
    }

    private ImmutableArray<LocalDungeonCinematicDestroyRule> Rules(LocalDungeonRoom room,bool upperTerminal=false)
    {
        var key=(room.MapId,upperTerminal);
        if(!_maps.TryGetValue(key,out var bindings))_maps.Add(key,bindings=Prepare(room,upperTerminal));
        return bindings;
    }

    private LocalDungeonRoom BindEnding(LocalDungeonRoom room,StoryRoute route)
    {
        var rules=Rules(room);
        if(rules.IsEmpty)return room;
        room=room with {CinematicDestroys=rules};
        if(_transitions.ContainsKey(room.MapId)||room.Monsters.Count(m=>m.Type==3)!=1
            ||!StoryRouteTable.Matches(room.MapId,room.Monsters,out var cast))return room;
        foreach(var rule in rules)
        {
            byte slot=rule.Index;
            if(!_endingActors.Contains((room.MapId,slot))||cast[slot][2]!=1
                ||room.Monsters[slot] is not {Type:3,Dummy:true} actor)continue;
            return StoryRouteTable.ProjectFriends(route,room with {MovieTerminal=slot,
                Monsters=room.Monsters.SetItem(slot,actor with {BlocksRoom=true})});
        }
        return room;
    }
    private LocalDungeonRoom CaptiveBeliever(LocalDungeonRoom room)
    {
        if(room.Monsters.Length!=10||room.Monsters[9] is not {Code:61103,Type:0,Dummy:false,AiScriptIndex:null})return room;
        string mapPath=_index.Entries[room.MapId],map=resources.ReadDungeonMapText(mapPath,Budget);
        var reference=All(map,@"^\[basic action\]\s*`([^`]+)`");
        if(reference.Count!=1||reference[0].Groups[1].Value.Replace('\\','/')!="Action/53363.act")return room;
        string actionPath=mapPath[..(mapPath.LastIndexOf('/')+1)]+"Action/53363.act";
        string action=resources.ReadText(actionPath,Budget);
        const string expected="[TRIGGER] [LIMIT] 1 [DELAY DO BEHAVIOR] [ME] 0 100 [/TRIGGER] "
            +"[BEHAVIOR] [CINEMATIC] 202 [/BEHAVIOR] [TRIGGER] [ON END CINEMATIC] 202 "
            +"[WHICH] [MONSTER] [CHECKUP] [IS INDEX] 61103 [/IS INDEX] [/CHECKUP] "
            +"[DO BEHAVIOR] [CHECKUP OBJECT] 1 [/TRIGGER] [BEHAVIOR] [DESTROY] [/BEHAVIOR]";
        if(Regex.Replace(action,@"\s+"," ",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2)).Trim()!=expected)return room;
        string moviePath=_movies.Entries[202],movie=resources.ReadText(moviePath,Budget);
        // This destruction belongs to the ACT's movie-end trigger, rather than
        // a DESTROY inside the movie. Freeze that exact chain; reason7 alone
        // never authorizes an ordinary monster's removal.
        var rule=new LocalDungeonCinematicDestroyRule(9,202,null,
            Hash(string.Join('\n',mapPath,Hash(map),actionPath,Hash(action),moviePath,Hash(movie))));
        return room with {CinematicDestroys=[rule]};
    }
    private ImmutableArray<LocalDungeonCinematicDestroyRule> Prepare(LocalDungeonRoom room,bool upperTerminal,uint? abaddonMovie=null,StoryRoute? route=null)
    {
        string mapPath=_index.Entries[room.MapId],map=resources.ReadDungeonMapText(mapPath,Budget);
        var reference=All(map,@"^\[basic action\]\s*`([^`]+)`");
        if(reference.Count!=1)return [];
        string relative=reference[0].Groups[1].Value.Replace('\\','/');
        if(relative.StartsWith('/')||relative.Split('/').Any(p=>p is ".." or "." or "")||relative.Contains(':'))return [];
        string actionPath=mapPath[..(mapPath.LastIndexOf('/')+1)]+relative;
        string action;
        try{action=resources.ReadText(actionPath,Budget);}catch(FileNotFoundException){return [];}
        var behaviors=All(action,@"^\[BEHAVIOR\]\s*(.*?)^\[/BEHAVIOR\]");
        var placements=All(map,@"^\[monster\]\s*(.*?)^\[/monster\]");
        if(placements.Count>1)return [];
        var rows=All(placements.Count==0?"":placements[0].Groups[1].Value,@"(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(\d+)\s+(\d+)\s+(?:`[^`]+`\s*)+");
        if(rows.Count!=room.Monsters.Count(m=>m.AiScriptIndex is null))return [];
        var rules=new Dictionary<byte,LocalDungeonCinematicDestroyRule>();var ambiguous=new HashSet<byte>();
        foreach(Match trigger in All(action,@"^\[TRIGGER\]\s*(.*?)^\[/TRIGGER\]"))
        {
            string text=trigger.Groups[1].Value;
            var start=All(text,@"\A\s*(?:\[LIMIT\]\s*1\s*)?\[ON START MAP\]\s*\[DO BEHAVIOR\]\s*\[ME\]\s*(\d+)\s*\z");
            // ON START MAP 的延时只改变播放时机。和立即播放一样，电影可按生成行
            // 显式销毁可见演员。没有 ON START MAP 的 LIMIT 延时仍只接隐藏销毁。
            if(start.Count==0)
                start=All(text,@"\A\s*(?:\[LIMIT\]\s*1\s*)?\[ON START MAP\]\s*\[DELAY DO BEHAVIOR\]\s*\[ME\]\s*(\d+)\s+\d+\s*\z");
            if(start.Count==0&&route is not null&&room.IndependentStage)
            {
                var escort=All(text,@"\A\s*\[ON START MAP\]\s*\[WHICH\]\s*\[MONSTER\]\s*\[CHECKUP\]\s*\[IS INDEX\]\s*(\d+)\s*\[/IS INDEX\]\s*\[/CHECKUP\]\s*\[DO BEHAVIOR\]\s*\[ME\]\s*(\d+)\s*\[DO BEHAVIOR\]\s*\[CHECKUP OBJECT\]\s*\d+\s*\z");
                if(escort.Count==1&&StoryRouteTable.Friendly(route.First,uint.Parse(escort[0].Groups[1].Value)))
                    start=All(escort[0].Groups[2].Value,@"(\d+)");
            }
            var dead=All(text,@"\A\s*(?:\[LIMIT\]\s*1\s*)?\[WHICH\]\s*\[MONSTER\]\s*\[CHECKUP\]\s*\[IS INDEX\]\s*(\d+)\s*\[/IS INDEX\]\s*\[HP\]\s*\[=\]\s*0\s*\[%\]\s*\[/CHECKUP\]\s*\[DO BEHAVIOR\]\s*\[ME\]\s*(\d+)\s*\z");
            int? characterEntry=FirstAwakeningEntryBehavior(room.MapId,text);
            int? delayedEntry=DelayedEntryBehavior(text);
            // 剧情房开场电影：ON START MAP -> [LIMIT] 1 -> CINEMATIC，电影结尾用
            // GROUP DESTROY 销毁整房对象（如斯卡萨之巢 3327 电影544）。
            var startCinematic=All(text,@"\A\s*\[ON START MAP\]\s*\[LIMIT\]\s*1\s*\[WHICH\]\s*\[CHARACTER\]\s*\[DO BEHAVIOR\]\s*\[ME\]\s*(\d+)\s*\z");
            // HP 阈值触发：某只怪血量降到 N POINT 以下时播电影（如 AT-5T 56021
            // HP<=10 触发电影2211），电影结尾同样是 GROUP DESTROY。
            var hpCinematic=All(text,@"\A\s*(?:\[LIMIT\]\s*1\s*)?\[WHICH\]\s*\[MONSTER\]\s*\[CHECKUP\]\s*\[IS INDEX\]\s*(\d+)\s*\[/IS INDEX\]\s*\[HP\]\s*\[<=\]\s*(\d+)\s*\[POINT\]\s*\[/CHECKUP\]\s*\[DO BEHAVIOR\]\s*\[ME\]\s*(\d+)\s*\z");
            if(start.Count+dead.Count+(characterEntry is null?0:1)+(delayedEntry is null?0:1)+startCinematic.Count+hpCinematic.Count!=1)continue;
            bool groupTrigger=startCinematic.Count==1||hpCinematic.Count==1;
            byte? dependency=null;
            int behavior;
            if(dead.Count==1)
            {
                uint code=uint.Parse(dead[0].Groups[1].Value);
                var targets=room.Monsters.Select((m,i)=>(m,i)).Where(r=>r.m.Code==code&&r.m is {Type:3,Dummy:false,AiScriptIndex:null}).ToArray();
                if(targets.Length!=1)continue;
                dependency=checked((byte)targets[0].i);
                behavior=int.Parse(dead[0].Groups[2].Value);
            }
            else if(hpCinematic.Count==1)
            {
                if(!uint.TryParse(hpCinematic[0].Groups[1].Value,out uint code)
                    ||!room.Monsters.Any(m=>m.Code==code&&m.AiScriptIndex is null))continue;
                behavior=int.Parse(hpCinematic[0].Groups[3].Value);
            }
            else if(startCinematic.Count==1)behavior=int.Parse(startCinematic[0].Groups[1].Value);
            else if((characterEntry??delayedEntry) is {} entry)behavior=entry;
            else if(!int.TryParse(start[0].Groups[1].Value,out behavior))continue;
            if(behavior>=behaviors.Count)continue;
            string pattern=characterEntry is not null
                ?@"\A\s*\[CINEMATIC\]\s*(\d+)\s*\[NAME HIDE ON\]\s*\z"
                :groupTrigger?@"\A\s*\[CINEMATIC\]\s*(\d+)\s*\z"
                :@"\A\s*(?:\[GATE ENABLE\]\s*-1\s+-1\s+0\s*\[LEFT\]\s*\[RIGHT\]\s*\[UP\]\s*\[DOWN\]\s*\[/GATE ENABLE\]\s*)?\[CINEMATIC\]\s*(\d+)\s*(?:\[KILL ALL MONSTER NOT BOSS\]\s*)?\z";
            var movieRef=All(behaviors[behavior].Groups[1].Value,pattern);
            if(movieRef.Count!=1||!uint.TryParse(movieRef[0].Groups[1].Value,out uint movieId)||movieId==0||!_movies.Entries.TryGetValue(movieId,out string? moviePath))continue;
            string movie=resources.ReadText(moviePath,Budget);
            var movieMaps=All(movie,@"^\[MAP\]\s*(\d+)\s*");
            if(movieMaps.Count!=1||uint.Parse(movieMaps[0].Groups[1].Value)!=room.MapId)continue;
            string hash=Hash(string.Join('\n',mapPath,Hash(map),actionPath,Hash(action),moviePath,Hash(movie)));
            if(start.Count==1&&movie.Contains("[CHANGE MAP]",StringComparison.Ordinal))_transitions[room.MapId]=hash;
            foreach(var (index,hidden,group) in DestroyedActors(movie,room))
            {
                if(index>=rows.Count||index==dependency||room.Monsters[index].AiScriptIndex is not null
                    ||room.Monsters[index].Code==107000909||rows[index].Groups[1].Value!=room.Monsters[index].Code.ToString())continue;
                bool display=rows[index].Value.Contains("`[displayhuntdummy]`",StringComparison.Ordinal);
                // Bind grouped slots only for group triggers or an explicit movie terminal. Scenery
                // and ordinary SHOW DIE kills stay on their existing native combat paths.
                if(group&&!groupTrigger&&!(start.Count==1&&display)
                    ||!hidden&&(group||groupTrigger||characterEntry is not null||delayedEntry is not null))continue;
                if(room.Monsters[index].Code==107009972&&!(movieId==abaddonMovie&&index==0&&dependency is null&&hidden
                    &&room.Monsters[index] is {Level:95,Type:3,Dummy:true,BlocksRoom:true})&&!(upperTerminal&&index==0&&movieId==13803&&dependency is null
                    &&room.Monsters[index] is {Level:100,Type:3,Dummy:true,BlocksRoom:true}))continue;
                bool soleDummy=room.Monsters is [{Dummy:true,Type:3,BlocksRoom:true}];
                if(start.Count==1&&hidden&&(soleDummy||display&&LocalGameplayResourceText.Integers(
                    LocalGameplayResourceText.Section(map,"monster team")).ElementAtOrDefault(index)>0))
                    _endingActors.Add((room.MapId,index));
                var rule=new LocalDungeonCinematicDestroyRule(index,movieId,dependency,hash);
                if(rules.TryGetValue(index,out var prior)&&prior!=rule)ambiguous.Add(index);else rules[index]=rule;
            }
        }
        return rules.Where(pair=>!ambiguous.Contains(pair.Key)).OrderBy(pair=>pair.Key).Select(pair=>pair.Value).ToImmutableArray();
    }

    // A DESTROY belongs to one behavior. Never match a group from one scene to another scene's death.
    internal static IEnumerable<(byte Index,bool Hidden,bool Group)> DestroyedActors(string movie,LocalDungeonRoom room)
    {
        foreach(Match action in All(movie,@"\[BEHAVIOR\](.*?)\[/BEHAVIOR\]"))
        {
            var destroy=All(action.Groups[1].Value,@"\[ACTOR\]\s*\[TYPE\]\s*\[(GROUP|MONSTER|MONSTER INDEX)\](.*?)\[/ACTOR\]\s*\[DESTROY\]\s*\[IS SHOW DIE\]\s*([01])\s*(?:\[IS REWARD\]\s*[01]\s*)?\[/DESTROY\]");
            foreach(Match entry in destroy)
            {
                bool hidden=entry.Groups[3].Value=="0";
                string body=entry.Groups[2].Value;
                if(entry.Groups[1].Value=="GROUP")
                {
                    var groups=All(body,@"\[GROUP INFO\](.*?)\[/GROUP INFO\]");
                    if(groups.Count!=1)continue;
                    foreach(Match member in All(groups[0].Groups[1].Value,@"\[ACTOR\]\s*\[TYPE\]\s*\[MONSTER\]\s*\[INDEX\]\s*(\d+)"))
                        if(byte.TryParse(member.Groups[1].Value,out byte memberIndex))yield return(memberIndex,hidden,true);
                }
                else
                {
                    var single=All(body,@"\A\s*\[INDEX\]\s*(\d+)\s*\[POS\]\s*-?\d+\s+-?\d+\s*\z");
                    if(single.Count!=1)continue;
                    string value=single[0].Groups[1].Value;
                    if(entry.Groups[1].Value=="MONSTER INDEX")
                    {
                        // This operand is a template, not a spawn slot. Resolve only an unambiguous movie controller.
                        if(!hidden||!room.IndependentStage&&room.Monsters is not [{Dummy:true,Type:3}]
                            ||!uint.TryParse(value,out uint code))continue;
                        var matches=room.Monsters.Select((actor,slot)=>(actor,slot)).Where(pair=>pair.actor.Code==code).ToArray();
                        if(matches.Length==1&&matches[0].actor.Dummy)yield return(checked((byte)matches[0].slot),true,false);
                    }
                    else if(byte.TryParse(value,out byte index))yield return(index,hidden,false);
                }
            }
        }
    }
}
