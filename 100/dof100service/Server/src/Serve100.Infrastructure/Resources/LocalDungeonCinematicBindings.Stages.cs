using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class LocalDungeonCinematicBindings
{
    private readonly ResourceIndex _actors=resources.ReadIndex("monster",Budget);
    private readonly ResourceIndex _aics=resources.ReadIndex("aicharacter",Budget);

    private string? ActionText(string path,string source,string tag)
    {
        var refs=All(source,@"^\["+tag+@"\]\s*\x60([^\x60]+)\x60");
        if(refs.Count!=1)return null;
        string relative=refs[0].Groups[1].Value.Replace('\\','/');
        if(relative.Contains(':')||relative.Split('/').Any(s=>s is "" or "." or ".."))return null;
        return resources.ReadText(path[..(path.LastIndexOf('/')+1)]+relative,Budget);
    }

    // 同一格连续换三、四层：每一层都由自己的开场电影切到下一层，末层才是任务目标或出口。
    // 单层换图、通关后才播的死亡演出和首领过场仍走各自的绑定。
    private LocalDungeonRoom? BindStageChain(LocalDungeonDefinition definition,LocalDungeonRoom room,StoryRoute route)
    {
        var maps=StoryRouteTable.Layers(route,room.MapId);
        if(maps.Length<2||room.CinematicPrelude is not null||LocalDungeonNavigation.Stages(room).Any(stage=>stage.MapId==maps[^1])
            ||Transition(room) is not {Deaths.IsEmpty:true} opening)return null;
        var stages=new List<LocalDungeonRoom>();
        foreach(uint id in maps)
        {
            string map=resources.ReadDungeonMapText(_index.Entries[id],Budget);
            var cast=(All(map,@"^\[monster\]\s*\d").Any()
                ?LocalDungeonCatalog.ParseCombatLayerActors(map,c=>_actors.Entries.ContainsKey(c),null,definition.BasisLevel):[]).ToBuilder();
            var companions=LocalDungeonCatalog.MainlineCompanions(map,definition.BasisLevel,cast,c=>_aics.Entries.ContainsKey(c))
                .Select(c=>c with {CreditsPlayerKills=false}).ToImmutableArray();
            if(!companions.Select(c=>c.Code).SequenceEqual(StoryRouteTable.Companions(id))
                ||StoryRouteTable.StageActors(id)&&!StoryRouteTable.Matches(id,cast.ToImmutable(),out _))
                throw new InvalidDataException($"Quest stage {id} differs from its story route");
            var stage=new LocalDungeonRoom(room.X,room.Y,id,cast.ToImmutable(),room.Gates){Companions=companions,IndependentStage=true,
                PassiveObjectCodes=LocalDungeonCatalog.PassiveObjects(map,allowZero:true),NpcTemplates=LocalDungeonCatalog.UnconditionalNpcs(map)};
            if(id==maps[^1])stage=BindStageActions(stage,route);
            else
            {
                if(Transition(stage) is not {Deaths.IsEmpty:true} next)return null;
                _transitions[id]=next.Hash;
                stage=stage with {Monsters=stage.Monsters.Select(m=>m with {BlocksRoom=false}).ToImmutableArray()};
            }
            stages.Add(stage);
        }
        _transitions[room.MapId]=opening.Hash;
        LocalDungeonRoom? layer=null;
        foreach(var stage in Enumerable.Reverse(stages))layer=stage with {CinematicLayer=layer};
        // 底图和中间层的演员只供电影使用，打死它们也不能代替末层的目标。
        return room with {CinematicLayer=layer,MapAliases=room.MapAliases.Except(maps),
            Monsters=room.Monsters.Select(m=>m with {BlocksRoom=false}).ToImmutableArray()};
    }

    private LocalDungeonRoom BindStage(LocalDungeonDefinition definition,LocalDungeonRoom room,LocalDungeonRoom stage,StoryRoute route)
    {
        if(!StoryRouteTable.StageActors(stage.MapId))
            return BindApcBoss(definition,room,stage);
        string map=resources.ReadDungeonMapText(_index.Entries[stage.MapId],Budget);
        if(!All(map,@"^\[monster\]\s*\d").Any())return room;
        var cast=LocalDungeonCatalog.ParseCombatLayerActors(map,c=>_actors.Entries.ContainsKey(c),null,definition.BasisLevel);
        if(!StoryRouteTable.Matches(stage.MapId,cast,out var rows)||!rows.Any(m=>m[2]==1))return room;
        var transition=Transition(room);
        if(transition is null)return room;
        var actors=cast.ToBuilder();
        var companions=LocalDungeonCatalog.MainlineCompanions(map,definition.BasisLevel,actors,c=>_aics.Entries.ContainsKey(c))
            .Select(c=>c with {CreditsPlayerKills=false}).ToImmutableArray();
        if(!companions.Select(c=>c.Code).SequenceEqual(StoryRouteTable.Companions(stage.MapId)))
            throw new InvalidDataException($"Quest stage {stage.MapId} differs from its companion table");
        stage=stage with {Monsters=actors.ToImmutable(),Companions=companions,IndependentStage=true};
        var target=BindStageActions(stage,route);
        _transitions[room.MapId]=transition.Value.Hash;
        var source=Rules(room);
        var baseActors=room.Monsters;
        for(int i=0;i<baseActors.Length;i++)
        {
            // A dummy repeated by the final movie belongs to that layer. A boss triggering
            // the transition must still die on the base map even if it uses the same code.
            var actor=baseActors[i];
            if(actor is {Dummy:true,Type:3,BlocksRoom:true}&&!transition.Value.Deaths.Contains((byte)i)
                &&target.CinematicDestroys.Any(rule=>target.Monsters[rule.Index].Code==actor.Code))
                baseActors=baseActors.SetItem(i,actor with {BlocksRoom=false});
        }
        return room with {Monsters=baseActors,CinematicLayer=target,TransitionDeaths=transition.Value.Deaths,CinematicDestroys=source};
    }

    // 台湾表的 Companions 记录全部 AIC 行。阵营和类别仍由本版 [ai character] 决定。
    private LocalDungeonRoom BindApcBoss(LocalDungeonDefinition definition,LocalDungeonRoom room,LocalDungeonRoom stage)
    {
        if(StoryRouteTable.Companions(stage.MapId) is not [var code]
            ||!StoryRouteTable.Matches(stage.MapId,[],out _))return room;
        string map=resources.ReadDungeonMapText(_index.Entries[stage.MapId],Budget);
        if(All(map,@"^\[monster\]\s*\d").Any())return room;
        var cast=ImmutableArray.CreateBuilder<LocalDungeonMonster>();
        var companions=LocalDungeonCatalog.MainlineCompanions(map,definition.BasisLevel,cast,c=>_aics.Entries.ContainsKey(c));
        if(!companions.IsEmpty||cast.Count!=1||cast[0] is not {AiScriptIndex:0,Type:3,BlocksRoom:true}
            ||cast[0].Code!=code||Transition(room) is not {} change)return room;
        _transitions[room.MapId]=change.Hash;
        return room with {CinematicLayer=stage with {Monsters=cast.ToImmutable(),IndependentStage=true},
            TransitionDeaths=change.Deaths,CinematicDestroys=Rules(room)};
    }

    // 首房普通敌人全灭后，ACT 切换到同格的第二批敌人。过场解析时清掉的阻塞标志须从地图重读。
    private LocalDungeonRoom BindOpeningStage(LocalDungeonRoom room,LocalDungeonRoom stage,StoryRoute route)
    {
        if(room.MapId==route.Boss||stage.MapId==route.Target||stage.Monsters.IsEmpty||!stage.Companions.IsEmpty
            ||!StoryRouteTable.Matches(stage.MapId,stage.Monsters,out var rows)||rows.Any(row=>row[1]!=0||row[2]!=1)
            ||!StoryRouteTable.Matches(room.MapId,room.Monsters,out var source)
            ||Transition(room) is not {} change||change.Deaths.IsEmpty
            ||!change.Deaths.SequenceEqual(Enumerable.Range(0,source.Length).Where(i=>source[i][2]==1).Select(i=>(byte)i)))
            return room;
        string map=resources.ReadDungeonMapText(_index.Entries[stage.MapId],Budget);
        if(All(map,@"^\[monster team\]").Any()||stage.Monsters.Any(m=>m.Dummy||m.AiScriptIndex.HasValue))return room;
        var actors=stage.Monsters.Select(m=>m with {BlocksRoom=true}).ToImmutableArray();
        _transitions[room.MapId]=change.Hash;
        return room with {CinematicLayer=stage with {PresentationOnly=false,IndependentStage=true,Gates=room.Gates,Monsters=actors},
            TransitionDeaths=change.Deaths,CinematicDestroys=Rules(room)};
    }

    // Qualify a transition using the linked map action or an actual resident's death movie.
    // A kill counter in the action applies only to its selected actors, not every prop on the map.
    private (string Hash,ImmutableArray<byte> Deaths)? Transition(LocalDungeonRoom room)
    {
        string path=_index.Entries[room.MapId];
        string map=resources.ReadDungeonMapText(path,Budget);
        string action=ActionText(path,map,"basic action")??"";
        string? ChangeMovie(string id)
        {
            if(!uint.TryParse(id,out uint movie)||movie==0||!_movies.Entries.TryGetValue(movie,out string? name))return null;
            string text=resources.ReadText(name,Budget);
            var declared=All(text,@"^\[MAP\]\s*(\d+)");
            return declared.Count==1&&uint.Parse(declared[0].Groups[1].Value)==room.MapId
                &&text.Contains("[CHANGE MAP]",StringComparison.Ordinal)?Hash(text):null;
        }
        var behaviors=All(action,@"^\[BEHAVIOR\]\s*(.*?)^\[/BEHAVIOR\]");
        var slots=room.Monsters.Select((m,i)=>(m,i:checked((byte)i))).ToArray();
        foreach(Match trigger in All(action,@"^\[TRIGGER\]\s*(.*?)^\[/TRIGGER\]"))
        {
            string text=trigger.Groups[1].Value;
            var call=All(text,@"\[DO BEHAVIOR\]\s*\[ME\]\s*(\d+)");
            if(call.Count!=1||!int.TryParse(call[0].Groups[1].Value,out int index)||index>=behaviors.Count)continue;
            var movies=All(behaviors[index].Groups[1].Value,@"\[CINEMATIC\]\s*(\d+)");
            if(movies.Count!=1||ChangeMovie(movies[0].Groups[1].Value) is not {} digest)continue;
            ImmutableArray<byte> deaths=[];
            if(!text.Contains("[ON START MAP]",StringComparison.Ordinal))
            {
                var check=All(text,@"\[IS INDEX\]\s*([\d\s]+)\[/IS INDEX\]");
                if(check.Count!=1||!Regex.IsMatch(text,@"\[(?:CHECKED NO|HP)\]\s*(?:\[(?:<=|=)\]\s*0\b|\[<\]\s*1\b)"))continue;
                var codes=All(check[0].Groups[1].Value,@"\d+").Select(m=>uint.Parse(m.Value)).ToHashSet();
                deaths=slots.Where(s=>codes.Contains(s.m.Code)).Select(s=>s.i).ToImmutableArray();
                if(deaths.IsEmpty)continue;
            }
            return (Hash(string.Join('\n',map,action,digest)),deaths);
        }
        foreach(uint code in room.Monsters.Where(m=>m.Type==3&&m.AiScriptIndex==null).Select(m=>m.Code).Distinct())
        {
            string mob=resources.ReadText(_actors.Entries[code],Budget);
            foreach(Match list in All(mob,@"^\[die cinematic\]\s*([^\[]+)"))
            foreach(Match id in All(list.Groups[1].Value,@"\b\d+\b"))
                if(ChangeMovie(id.Value) is {} digest)
                    return (Hash(string.Join('\n',map,mob,digest)),slots.Where(s=>s.m.Code==code).Select(s=>s.i).ToImmutableArray());
        }
        return null;
    }

    private LocalDungeonRoom BindStageActions(LocalDungeonRoom room,StoryRoute route)
    {
        if(!StoryRouteTable.Matches(room.MapId,room.Monsters,out var rows))return room;
        room=StoryRouteTable.ProjectFriends(route,room);
        var rules=Prepare(room,false,route:route).ToBuilder();
        string path=_index.Entries[room.MapId],map=resources.ReadDungeonMapText(path,Budget);
        string action=ActionText(path,map,"basic action")??"";
        var behaviors=All(action,@"^\[BEHAVIOR\]\s*(.*?)^\[/BEHAVIOR\]");
        foreach(Match trigger in All(action,@"^\[TRIGGER\]\s*(.*?)^\[/TRIGGER\]"))
        {
            var match=All(trigger.Groups[1].Value,@"\A\s*(?:\[ON START MAP\]\s*)?\[WHICH\]\s*\[MONSTER\]\s*\[CHECKUP\]\s*\[IS INDEX\]\s*(\d+)\s*\[/IS INDEX\]\s*\[/CHECKUP\]\s*(?:\[CHECKED NO\]\s*\[>=\]\s*1\s*)?\[DO BEHAVIOR\]\s*\[CHECKUP OBJECT\]\s*(\d+)\s*\z");
            if(match.Count!=1||!int.TryParse(match[0].Groups[2].Value,out int behavior)||behavior>=behaviors.Count
                ||behaviors[behavior].Groups[1].Value.Trim()!="[DESTROY]")continue;
            uint code=uint.Parse(match[0].Groups[1].Value);
            int slot=Array.FindIndex(rows,r=>r[0]==code);
            if(slot<0||rows[slot][2]!=1||rows.Count(r=>r[0]==code)!=1||!room.Monsters[slot].Dummy)continue;
            rules.Add(new(checked((byte)slot),0,null,Hash(map+"\n"+action)){ActionTarget=code});
        }
        // A map with a single enemy can delegate its removal to the controller's own ACT.
        // The client must still report that exact actor. No server timer synthesizes a death.
        if(rules.Count==0&&rows.Count(r=>r[2]==1)==1&&room.Monsters.Any(m=>m.BlocksRoom&&(m.Dummy||m.Type==0)))
        {
            int slot=Array.FindIndex(rows,r=>r[2]==1);
            uint code=rows[slot][0];
            string mobPath=_actors.Entries[code],mob=resources.ReadText(mobPath,Budget);
            string? act=ActionText(mobPath,mob,"waiting action");
            if(act is null||!Regex.IsMatch(act,@"\[ON SET ACTION\].*?\[GET TIME\].*?\[IF\].*?\[GET TIME\].*?\[/IF\]\s*\[DO BEHAVIOR\]\s*\[ME\]\s*1\s*\[/TRIGGER\]\s*\[BEHAVIOR\]\s*\[DESTROY\]\s*\[/BEHAVIOR\]",RegexOptions.Singleline))
            {
                act=ActionText(mobPath,mob,"proc action");
                if(act is null||!Regex.IsMatch(act,@"\[WHICH\]\s*\[PLAYER\]\s*\[CHECKED NO\]\s*\[>\]\s*0\s*\[DELAY DO BEHAVIOR\]\s*\[ME\]\s*0\s+\d+\s*\[/TRIGGER\]\s*\[BEHAVIOR\]\s*\[DESTROY\]\s*\[/BEHAVIOR\]"))act=null;
            }
            if(act is not null)rules.Add(new(checked((byte)slot),0,null,Hash(string.Join('\n',map,mob,act))){ActionTarget=code});
        }
        var terminal=rules.Where(rule=>room.Monsters[rule.Index].BlocksRoom&&room.Monsters[rule.Index].Type==3)
            .Select(rule=>(byte?)rule.Index).FirstOrDefault();
        return room with {CinematicDestroys=rules.ToImmutable(),MovieTerminal=terminal};
    }
}
