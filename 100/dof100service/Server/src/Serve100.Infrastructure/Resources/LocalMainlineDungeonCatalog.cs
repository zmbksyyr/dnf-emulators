using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalDungeonResourceIssue(uint Dungeon,int Maze,string Reason);

/// <summary>Resource-owned mainline admission. Worldmap conditions, accepted quest hashes and
/// complete maze resources are independent requirements; a client hint grants none of them.</summary>
internal sealed class LocalMainlineDungeonCatalog
{
    private const int Budget=1024*1024;
    private static readonly JsonSerializerOptions SnapshotJson=new(){IncludeFields=true,MaxDepth=128};
    private sealed record BlockedMaze(uint Dungeon,ushort Quest,string Reason);
    private sealed record PreparedMainline(ImmutableDictionary<int,ImmutableArray<LocalDungeonCatalog.SelectorRow>> Gates,
        ImmutableArray<LocalDungeonDefinition> Definitions,ImmutableArray<LocalDungeonResourceIssue> Issues,
        ImmutableArray<BlockedMaze> Blocked)
    {
        internal LocalMainlineDungeonCatalog Bind(ILocalQuestCatalog quests)
            =>new(quests,Gates,Definitions,Issues,Blocked.ToImmutableDictionary(row=>(row.Dungeon,row.Quest),row=>row.Reason));
    }
    private sealed record CachedMainline([property:JsonConverter(typeof(PreparedMainlineConverter))] PreparedMainline Value);
    private sealed class PreparedMainlineConverter : JsonConverter<PreparedMainline>
    {
        public PreparedMainlineConverter(){ }
        public override PreparedMainline? Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
        {
            var snapshot=JsonSerializer.Deserialize<PreparedMainline>(ref reader,SnapshotJson);
            if(snapshot is null)return null;
            // The ordinary parser shares Start with its room in the grid. Room
            // equality relies on that sharing for immutable monster collections.
            return snapshot with {Definitions=snapshot.Definitions.Select(definition=>definition with
                {Start=definition.Rooms.Single(room=>room.X==definition.Start.X&&room.Y==definition.Start.Y)}).ToImmutableArray()};
        }
        public override void Write(Utf8JsonWriter writer,PreparedMainline value,JsonSerializerOptions options)
            =>JsonSerializer.Serialize(writer,value,SnapshotJson);
    }
    private readonly ILocalQuestCatalog _quests;
    private readonly ImmutableDictionary<int,ImmutableArray<LocalDungeonCatalog.SelectorRow>> _gates;
    private readonly ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>> _dungeons;
    private readonly ImmutableDictionary<ushort,string> _questHashes;
    private readonly ImmutableDictionary<(uint,ushort),string> _blocked;
    internal ImmutableArray<LocalDungeonDefinition> Definitions {get;}
    internal ImmutableArray<LocalDungeonResourceIssue> Issues {get;}
    internal LocalMainlineDungeonCatalog BindCinematics(LocalDungeonCinematicBindings bindings)
        =>new(_quests,_gates,Definitions.Select(bindings.Bind).ToImmutableArray(),Issues,_blocked);
    private LocalMainlineDungeonCatalog(ILocalQuestCatalog quests,
        ImmutableDictionary<int,ImmutableArray<LocalDungeonCatalog.SelectorRow>> gates,
        ImmutableArray<LocalDungeonDefinition> definitions,ImmutableArray<LocalDungeonResourceIssue> issues,
        ImmutableDictionary<(uint,ushort),string> blocked)
    {
        _quests=quests;_gates=gates;Definitions=definitions;Issues=issues;_blocked=blocked;
        _dungeons=definitions.GroupBy(d=>d.Id).ToImmutableDictionary(g=>g.Key,g=>g.OrderBy(d=>d.MazeIndex).ToImmutableArray());
        _questHashes=quests.All.ToImmutableDictionary(q=>q.Id,q=>q.Hash);
    }
    internal bool Contains(int gate,uint id)=>_gates.TryGetValue(gate,out var rows)&&rows.Any(row=>row.Dungeon==id);
    internal bool IsMapDestination(int gate,uint id,LocalQuestDefinition quest)=>
        // 12483 只在 [int data] 写入剧情本号，C16 仍须与本服选图行、迷宫连接同时吻合。
        quest.DestinationDungeons.IsEmpty
        &&(quest is {Grade:"side",Kind:LocalQuestKind.ClearMap}
            ||id==WatcherStory&&quest is {Id:WatcherQuest,Grade:"episode",Kind:LocalQuestKind.ClearCondition,
                Subtype:6,Data:[(int)WatcherStory,-1]})
        &&_questHashes.GetValueOrDefault(quest.Id)==quest.Hash
        &&_gates.TryGetValue(gate,out var rows)&&rows.Any(row=>row.Dungeon==id&&row.InProgress&&row.Quest==quest.Id)
        &&_dungeons.TryGetValue(id,out var mazes)&&mazes.Any(d=>d.QuestConnections.Contains(quest.Id));
    private bool Qualified(ushort id,LocalCharacter character)=>_quests.Get(id) is {} quest
        &&_questHashes.GetValueOrDefault(id)==quest.Hash&&LocalQuestsRules.IsCurrentDungeonCandidate(character,quest,_quests)
        &&(quest is not {Kind:LocalQuestKind.ClearMap,Grade:"episode" or "mission" or "side",Parent:0}
            ||character.Gameplay.Quests.Active[id].Remaining is [1])
        &&(id is not (>=6069 and <=6071)||_dungeons.TryGetValue(100000005,out var stories)
            &&stories.Any(d=>d.MazeIndex==id-6069&&d.Start.CinematicDestroys is [{Index:0,TriggerIndex:null} rule]&&rule.Movie==13705+id-6069));
    private bool GateAllowed(int gate,uint id,LocalCharacter character)=>character.Gameplay.Initialized
        &&_gates.TryGetValue(gate,out var rows)&&rows.Any(row=>row.Dungeon==id&&(row.InProgress
            ?Qualified((ushort)row.Quest,character):row.Quest==-1||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)row.Quest)!=0));
    internal byte? MinimumEntryLevel(int gate,uint id,LocalCharacter character)=>
        !GateAllowed(gate,id,character)||!_dungeons.TryGetValue(id,out var mazes)?null:
        mazes.Where(d=>d.QuestConnections.IsEmpty||d.QuestConnections.Any(q=>Qualified(q,character)))
            .Select(d=>(byte?)d.MinimumLevel).Min();
    internal ImmutableArray<uint> Available(int gate,LocalCharacter character)=>!_gates.TryGetValue(gate,out var rows)?[]:
        rows.Select(row=>row.Dungeon).Distinct().Where(id=>GateAllowed(gate,id,character)&&_dungeons.TryGetValue(id,out var mazes)
            &&mazes.Any(d=>character.Level>=d.MinimumLevel&&(d.QuestConnections.IsEmpty||d.QuestConnections.Any(q=>Qualified(q,character)))))
        .Order().ToImmutableArray();
    internal LocalDungeonDefinition? Get(int gate,uint id,LocalCharacter character,uint hint,ImmutableArray<ushort> eligible)
    {
        if(!GateAllowed(gate,id,character)||!_dungeons.TryGetValue(id,out var mazes))return null;
        if(eligible.IsDefault||hint!=0&&(hint>ushort.MaxValue||!eligible.Contains((ushort)hint)))
            throw new InvalidDataException("Mainline maze hint has no server-qualified accepted quest");
        // The native scenario card can send the parent while the PVF maze is
        // connected to its child. Only already accepted, qualified children
        // may follow that preference; the hint cannot grant child acceptance.
        var candidates=(hint==0?eligible.Distinct().OrderBy(q=>_quests.Get(q)?.Grade=="mission").ThenBy(q=>q):eligible.Where(q=>q==hint||_quests.Get(q)?.Parent==hint)
            .OrderBy(q=>q==hint?0:1).ThenBy(q=>q)).Where(q=>Qualified(q,character));
        foreach(ushort quest in candidates)
        {
            if(_blocked.TryGetValue((id,quest),out string? reason))throw new InvalidDataException("Mainline quest maze unavailable: "+reason);
            var branch=mazes.FirstOrDefault(d=>d.QuestConnections.Contains(quest)&&character.Level>=d.MinimumLevel);
            if(branch is not null)return branch;
        }
        return mazes.FirstOrDefault(d=>d.QuestConnections.IsEmpty&&character.Level>=d.MinimumLevel);
    }
    internal LocalDungeonDefinition? Get(int gate,uint id,LocalCharacter character,uint hint,ImmutableArray<ushort> eligible,byte difficulty,uint seed=0)
    {
        var selected=Get(gate,id,character,hint,eligible);
        if(selected is null)return null;
        if(!selected.QuestConnections.IsEmpty&&selected.SelectableDifficulties.IsEmpty)
            return selected.SelectEnterDifficulty(hint,difficulty);
        if(selected.QuestConnections.IsEmpty&&HasOrdinaryVariants(id))
        {
            var pool=_dungeons[id].Where(d=>d.QuestConnections.IsEmpty&&character.Level>=d.MinimumLevel).ToArray();
            selected=pool[seed%(uint)pool.Length];
        }
        // A quest maze keeps its own fixed difficulty and cannot fall back to
        // an ordinary maze merely because a requested difficulty differs.
        if(selected.SelectableDifficulties.IsEmpty)return selected.Difficulty==difficulty?selected:null;
        return selected.SelectableDifficulties.Contains(difficulty)?selected with {Difficulty=difficulty}:null;
    }
    private static bool HasOrdinaryVariants(uint id)=>id is 50 or 86 or 92 or 291100319;
    private static ImmutableArray<byte> OrdinaryDifficulties(string text)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,"difficulty level");
        if(blocks.Length==0)return [];
        var rows=blocks.Select(LocalGameplayResourceText.Integers).ToArray();
        if(rows.Any(flags=>flags.Length!=5||flags.Any(value=>value is not (0 or 1))))
            throw new InvalidDataException("Mainline ordinary difficulty flags require five native entries");
        var flags=rows[0];
        // Matched dungeon151/291100319 repeat identical flags around their mazes.
        // Preserve that one declaration; contradictory values grant no fallback.
        if(rows.Skip(1).Any(row=>!row.SequenceEqual(flags)))
            throw new InvalidDataException("Mainline ordinary difficulty flags conflict");
        var selected=flags.Select((value,index)=>(value,index)).Where(row=>row.value==1).Select(row=>(byte)row.index).ToImmutableArray();
        if(selected.IsEmpty)throw new InvalidDataException("Mainline ordinary difficulty flags enable no selectable mode");
        return selected;
    }
    internal static LocalMainlineDungeonCatalog Prepare(PvfResourceProvider resources,ILocalQuestCatalog quests,HashSet<uint> legacy)
    {
        var questRows=quests.All;
        if(quests is not LocalQuestCatalog)return PrepareCore(resources,quests,legacy,questRows).Bind(quests);
        // Explicit quest subsets and legacy exclusions change the prepared gates
        // and maze graph even when the archive itself is the same.
        string key=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new {Quests=questRows,Legacy=legacy.Order().ToArray(),WeiyangStory=1,RubyEpisode=1,SoldorosEpisode=1,GhentStory=1,AbaddonStory=1,DarkDimensionStory=1,OrdinaryVariants=1,StormLaneStory=1,WatcherStory=1,StandaloneMazes=2,RidableTeam=1,MonsterLevels=1,StoryLayers=2},SnapshotJson)));
        return resources.Cached("mainline-dungeon-catalog",key,()=>new CachedMainline(PrepareCore(resources,quests,legacy,questRows)))
            .Value.Bind(quests);
    }

    private static PreparedMainline PrepareCore(PvfResourceProvider resources,ILocalQuestCatalog quests,HashSet<uint> legacy,
        ImmutableArray<LocalQuestDefinition> questRows)
    {
        var worlds=resources.ReadIndex("worldmap",Budget);var dungeons=resources.ReadIndex("dungeon",Budget);
        var maps=resources.ReadIndex("map",Budget);var monsters=resources.ReadIndex("monster",Budget);
        var aics=resources.ReadIndex("aicharacter",Budget);
        var mainline=questRows.Where(q=>q.Grade=="epic").SelectMany(q=>q.DestinationDungeons).Select(id=>(uint)id).ToHashSet();
        var mainlineQuests=questRows.Where(q=>q.Grade=="epic").Select(q=>q.Id).ToHashSet();
        // Unsupported() deliberately clears executable metadata. Read only its original grade
        // and destination declarations for coverage reporting, never to grant quest acceptance.
        var questIndex=resources.ReadIndex("quest",Budget);
        foreach(var quest in questRows.Where(q=>q.UnsupportedReason is not null))
        {
            if(!questIndex.Entries.TryGetValue(quest.Id,out string? path))continue;
            string script=resources.ReadText(path,Budget);
            if(!Regex.IsMatch(script,@"(?m)^\[grade\]\s*`\[epic\]`"))continue;
            mainlineQuests.Add(quest.Id);
            foreach(Match block in Regex.Matches(script,@"(?ms)^\[dungeon info\]\s*(.*?)^\[/dungeon info\]"))
            {
                var values=Regex.Matches(block.Groups[1].Value,@"-?\d+").Select(m=>int.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();
                for(int at=0;at+1<values.Length;at+=2)if(values[at]>0)mainline.Add((uint)values[at]);
            }
        }
        // Mainline parents can connect a maze through a non-epic child (3511).
        // Include the prepared dependency closure; never promote arbitrary side quests.
        var pending=new Queue<ushort>(mainlineQuests);
        while(pending.TryDequeue(out ushort id))
        {
            if(quests.Get(id) is not {} quest)continue;
            mainline.UnionWith(quest.DestinationDungeons.Select(value=>(uint)value));
            foreach(ushort dependency in quest.Children.Concat(quest.Required.SelectMany(group=>group)).Concat(quest.Answers.Select(answer=>answer.Quest)))
                if(mainlineQuests.Add(dependency))pending.Enqueue(dependency);
        }
        var worldTexts=worlds.Entries.ToDictionary(row=>checked((int)row.Key),row=>resources.ReadText(row.Value,Budget));
        IncludeWisdomIntroduction(quests,mainline,mainlineQuests);
        // The one-shot Storm Lane episode precedes the 144 repeatable routes.
        if(quests.Get(12171) is {UnsupportedReason:null,Grade:"episode",Kind:LocalQuestKind.ClearMap,
            Subtype:-1,MinimumLevel:96,Data:[100000548],DestinationDungeons:[100000196],Required:[[12170]]})
        {
            mainline.Add(100000196);
            mainlineQuests.Add(12171);
        }
        // 裂缝注视者剧情本：任务 12483 进行中从航线界面进入，与完成后的 100002511/100002512 分开。
        if(quests.Get(WatcherQuest) is {UnsupportedReason:null,Grade:"episode",Kind:LocalQuestKind.ClearCondition,
            Subtype:6,MinimumLevel:100,Data:[(int)WatcherStory,-1],Required:[[12196]]})
        {
            mainline.Add(WatcherStory);
            mainlineQuests.Add(WatcherQuest);
        }
        IncludeRubyEpisode(quests,mainline,mainlineQuests);
        IncludeSoldorosEpisode(quests,mainline,mainlineQuests);
        // The story at gate 187 and the repeatable dungeon at gate 188 share a display name.
        foreach(var row in DarkDimensionStory)
        {
            if(quests.Get(row.Quest) is not {UnsupportedReason:null,Grade:"episode",Kind:LocalQuestKind.ClearMap,
                Subtype:-1,MinimumLevel:100,DestinationDungeons:[var dungeon],Data:[var target],Required:[[var previous]]}
                ||dungeon!=row.Dungeon||target!=row.Target||previous!=row.Quest-1)continue;
            mainline.Add(row.Dungeon);mainlineQuests.Add(row.Quest);
        }
        // Separate story scenes unlock the five prisons only after the last quest is claimed.
        for(ushort id=6069;id<=6071;id++)
        {
            if(quests.Get(id) is not {UnsupportedReason:null,Grade:"episode",Kind:LocalQuestKind.ClearMap,
                Subtype:-1,MinimumLevel:95,DestinationDungeons:[100000005]} task
                ||!task.Data.SequenceEqual([100000155+id-6069])
                ||(id==6069?!task.Required.IsEmpty:task.Required is not [[var previous]]||previous!=id-1))continue;
            mainline.Add(100000005);mainlineQuests.Add(id);
        }
        // 根特城外的八段剧情共用入口；迷宫和目标房分别由地下城、任务资源指定。
        for(ushort id=6371;id<=6378;id++)
        {
            if(quests.Get(id) is not {UnsupportedReason:null,Grade:"episode",Kind:LocalQuestKind.ClearMap,
                MinimumLevel:90,DestinationDungeons:[5107],Required:[[var previous]]} || previous!=id-1)continue;
            mainline.Add(5107);
            mainlineQuests.Add(id);
        }
        // 8720 is a side quest. Its sole world-map selector owns the link;
        // the fixed story maze itself has no [quest connection] block.
        if(quests.Get(LocalWeiyangStory.Quest) is {UnsupportedReason:null,Grade:"side",Kind:LocalQuestKind.ClearMap,
                Subtype:-1,MinimumLevel:100,Hash:LocalWeiyangStory.QuestHash} story
            &&story.Data.SequenceEqual([400000708])&&story.DestinationDungeons.SequenceEqual([400000186])
            &&story.Required.Length==1&&story.Required[0].SequenceEqual(new ushort[]{8719}))
        {
            mainline.Add(LocalWeiyangStory.Dungeon);
            mainlineQuests.Add(story.Id);
        }
        IncludeMissionCollectionSources(worldTexts,quests,mainline,mainlineQuests);
        mainline.ExceptWith(legacy);
        // Native [is clear quest] selector rows are the region's post-clear repeatable loop
        // dungeons (Abnoba 7147 精灵之森 unlocks after epic 3440 is cleared). Include them
        // only for worlds that already own a mainline destination so unrelated hidden
        // dungeons stay outside this admission catalog.
        var optionalLoop=ExpandClearedLoopDungeons(worldTexts,mainline,mainlineQuests,legacy,
            id=>dungeons.Entries.TryGetValue(id,out string? path)?path:null);
        return ParseCore(worldTexts,mainline,mainlineQuests,quests,
            id=>dungeons.Entries.TryGetValue(id,out string? path)?resources.ReadText(path,Budget):throw new InvalidDataException("Mainline dungeon index entry is missing"),
            id=>maps.Entries.TryGetValue(id,out string? path)?resources.ReadDungeonMapText(path,Budget):throw new InvalidDataException("Mainline map index entry is missing: "+id),
            id=>monsters.Entries.ContainsKey(id),id=>aics.Entries.ContainsKey(id),
            new LocalMonsterObjectTypes(resources,monsters.Entries).Lookup,optionalLoop,
            definition=>new LocalDungeonCinematicBindings(resources).BindWeiyang(definition),legacy);
    }
    private static readonly (ushort Quest,uint Dungeon,int Maze,uint Start,uint Target,int Rooms)[] DarkDimensionStory=
    [
        (12213,100000286,0,100000976,100000980,5),
        (12214,100000286,1,100000981,100000987,7),
        (12216,100000287,0,100000988,100000995,6)
    ];
    // Erika's episode takes place in town75. The four single-room story mazes
    // use one selector ID and are outside the epic dependency closure.
    private const uint SoldorosTower=100000004;
    private const uint WatcherStory=100002576;
    private const ushort WatcherQuest=12483;
    private static void IncludeSoldorosEpisode(ILocalQuestCatalog quests,ISet<uint> destinations,ISet<ushort> connections)
    {
        for(ushort id=6062;id<=6065;id++)
        {
            if(quests.Get(id) is not {UnsupportedReason:null,Grade:"episode",Kind:LocalQuestKind.ClearMap,
                Subtype:-1,MinimumLevel:95} quest || !quest.Data.SequenceEqual([100000151+id-6062])
                ||!quest.DestinationDungeons.SequenceEqual([(int)SoldorosTower])
                ||quest.Required.Length!=1||!quest.Required[0].SequenceEqual(new ushort[]{(ushort)(id-1)}))continue;
            destinations.Add(SoldorosTower);connections.Add(id);
        }
    }
    private static void RequireSoldorosEpisode(LocalDungeonDefinition definition,ImmutableArray<LocalDungeonCatalog.SelectorRow> rows)
    {
        int maze=definition.MazeIndex;
        ushort quest=(ushort)(6062+maze);
        if(maze>3||definition.MinimumLevel!=95||definition.BasisLevel!=95||definition.Difficulty!=0
            ||!rows.Any(row=>row.Dungeon==SoldorosTower&&row.InProgress&&row.Quest==quest)
            ||!definition.QuestConnections.SetEquals([quest])||definition.Rooms.Length!=1
            ||definition.Start.MapId!=100000151+maze||definition.BossX!=0||definition.BossY!=0
            ||!definition.Start.Monsters.Any(m=>m is {Type:3,Level:95,AiScriptIndex:not null,Dummy:false}))
            throw new InvalidDataException("Soldoros tower requires its active episode selector, map and boss APC");
    }
    private const uint RubyEpisode=100000655;
    private static void IncludeRubyEpisode(ILocalQuestCatalog quests,ISet<uint> destinations,ISet<ushort> connections)
    {
        // The three world180 in-progress rows are story mazes. They do not
        // grant an ordinary floor, a treasury item or weekly clear progress.
        for(ushort id=12404;id<=12406;id++)
        {
            if(quests.Get(id) is not {UnsupportedReason:null,Grade:"episode",Kind:LocalQuestKind.ClearMap,Subtype:-1,MinimumLevel:100} quest
                ||!quest.Data.SequenceEqual([100002589+4*(id-12404)])||!quest.DestinationDungeons.SequenceEqual([(int)RubyEpisode])
                ||quest.Required.Length!=1||!quest.Required[0].SequenceEqual(new ushort[]{(ushort)(id-1)}))continue;
            destinations.Add(RubyEpisode);connections.Add(id);
        }
    }
    internal static void IncludeWisdomIntroduction(ILocalQuestCatalog quests,ISet<uint> destinations,ISet<ushort> connections)
    {
        // This episode is not in the epic dependency closure. Its native
        // world17 in-progress row and maze connection still own admission.
        foreach(var (id,dungeon,map,previous) in new (ushort,uint,int,ushort)[]{(12174,100000195,100000482,12173),(12176,100000197,100000656,12175)})
        {
            if(quests.Get(id) is not {UnsupportedReason:null,Grade:"episode",Kind:LocalQuestKind.ClearMap,Subtype:-1,MinimumLevel:96} quest
                ||!quest.Data.SequenceEqual([map])||!quest.DestinationDungeons.SequenceEqual([checked((int)dungeon)])
                ||quest.Required.Length!=1||!quest.Required[0].SequenceEqual(new ushort[]{previous}))continue;
            destinations.Add(dungeon);connections.Add(id);
        }
    }
    private static void RequireWisdomIntroduction(LocalDungeonDefinition definition)
    {
        // Keep the resource's level135 actors and disabled drops without
        // opening every high-level episode or adding it to ordinary loot pools.
        bool sequel=definition.Id==100000197;
        uint start=sequel?100000483U:100000480U;
        if(definition.MazeIndex!=0||definition.MinimumLevel!=96||definition.BasisLevel!=135||definition.Difficulty!=0
            ||!definition.QuestConnections.SetEquals([sequel?(ushort)12176:(ushort)12174])||!definition.DisableDrops
            ||definition.Start.MapId!=start||definition.BossX!=2||definition.BossY!=0
            ||!definition.Rooms.OrderBy(room=>room.X).Select(room=>(room.X,room.Y,room.MapId))
                .SequenceEqual(new (byte,byte,uint)[]{(0,0,start),(1,0,start+1),(2,0,start+2)})
            ||sequel&&!LocalWisdomStory.Layer(definition,definition.Rooms.Single(room=>room.X==2))
            ||definition.Rooms.SelectMany(room=>room.Monsters).Any(monster=>monster.Level!=135))
            throw new InvalidDataException("Wisdom introduction quest maze declaration changed");
    }
    internal static void IncludeMissionCollectionSources(IReadOnlyDictionary<int,string> worlds,ILocalQuestCatalog quests,
        ISet<uint> destinations,ISet<ushort> connections)
    {
        // 龙人之塔等普通副本只挂在已完成主线的入口下，任务迷宫与普通迷宫共享该解锁条件。
        var missionMaps=quests.All.Where(q=>q is {Grade:"mission",Kind:LocalQuestKind.ClearMap,UnsupportedReason:null,
            Parent:0,DestinationDungeons:[>0]}).Select(q=>(uint)q.DestinationDungeons[0]).ToHashSet();
        // A prepared ordinary mission may own its own explicit in-progress
        // selector without belonging to an epic dependency tree (6394).
        // Destination metadata alone never grants a new dungeon entrance.
        foreach(string world in worlds.Values)
        {
            ImmutableArray<LocalDungeonCatalog.SelectorRow> rows;
            try{rows=LocalDungeonCatalog.ParseSkySelector(world);}
            catch(InvalidDataException){continue;} // Parse still records unsupported world selectors.
            foreach(var row in rows)
                if(!row.InProgress&&row.Quest>0&&connections.Contains((ushort)row.Quest)&&missionMaps.Contains(row.Dungeon))
                    destinations.Add(row.Dungeon);
            foreach(var row in rows.Where(row=>row.InProgress))
            {
                if(quests.Get((ushort)row.Quest) is not {UnsupportedReason:null,Grade:"mission",Kind:LocalQuestKind.Seeking} quest
                    ||!quest.DestinationDungeons.Contains(checked((int)row.Dungeon))
                    ||!quest.DropRules.Any(source=>source.Dungeon==-1||source.Dungeon==row.Dungeon))continue;
                destinations.Add(row.Dungeon);connections.Add(quest.Id);
            }
        }
    }
    internal static LocalMainlineDungeonCatalog Parse(IReadOnlyDictionary<int,string> worlds,IEnumerable<uint> ids,
        IReadOnlySet<ushort> mainlineQuests,ILocalQuestCatalog quests,Func<uint,string> readDungeon,Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool>? knownAic=null,
        Func<uint,string?>? objectTypes=null,IReadOnlySet<uint>? optionalLoop=null)
        =>ParseCore(worlds,ids,mainlineQuests,quests,readDungeon,readMap,knownMonster,knownAic,objectTypes,optionalLoop).Bind(quests);

    // 独立剧情、使命不一定在 epic 前置树中。共享的普通入口仍遵守原有解锁条件；
    // 新入口必须是对应任务的 [in progress] 行，不能据此开放未绑定的普通迷宫。
    private static bool Standalone(LocalQuestDefinition? quest,uint dungeon)
    {
        if(quest is not {UnsupportedReason:null,Parent:0,Children.IsEmpty:true,AdvancementChain:0,AwakeningAward:null,Subtype:-1})
            return false;
        if(quest is {Grade:"side",Kind:LocalQuestKind.ClearMap,DestinationDungeons.IsEmpty:true})return true;
        if(quest.DestinationDungeons is not [var destination]||destination!=dungeon)return false;
        return quest is {Grade:"episode" or "mission",Kind:LocalQuestKind.ClearMap}
            or {Grade:"mission",Kind:LocalQuestKind.HuntMonster,Data:[_,-1,-1,>0]}
            or {Grade:"mission",Kind:LocalQuestKind.Seeking,DropRules.IsEmpty:false};
    }
    private static PreparedMainline ParseCore(IReadOnlyDictionary<int,string> worlds,IEnumerable<uint> ids,
        IReadOnlySet<ushort> mainlineQuests,ILocalQuestCatalog quests,Func<uint,string> readDungeon,Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool>? knownAic,
        Func<uint,string?>? objectTypes,IReadOnlySet<uint>? optionalLoop,Func<LocalDungeonDefinition,LocalDungeonDefinition>? bindWeiyang=null,
        IReadOnlySet<uint>? reserved=null)
    {
        var wanted=ids.ToHashSet();var gates=ImmutableDictionary.CreateBuilder<int,ImmutableArray<LocalDungeonCatalog.SelectorRow>>();
        var issues=ImmutableArray.CreateBuilder<LocalDungeonResourceIssue>();
        foreach(var (gate,text) in worlds.OrderBy(row=>row.Key))
        {
            if(!Regex.IsMatch(text,@"(?m)^\[dungeon\]"))continue;
            if(Regex.IsMatch(text.Split("[extra map]",StringSplitOptions.None)[0],@"(?ms)^\[dungeon\]\s*^\[/dungeon\]"))continue;
            try
            {
                var rows=LocalDungeonCatalog.ParseSkySelector(text).Where(row=>(wanted.Contains(row.Dungeon)
                    ||row.InProgress&&reserved?.Contains(row.Dungeon)!=true&&Standalone(quests.Get((ushort)row.Quest),row.Dungeon))
                    &&(row.Dungeon!=100000196||gate==LocalStormLaneRules.Gate&&row.InProgress&&row.Quest==12171&&mainlineQuests.Contains(12171))
                    &&(row.Dungeon is not (100000286 or 100000287)||gate==187&&row.InProgress
                        &&DarkDimensionStory.Any(d=>d.Dungeon==row.Dungeon&&d.Quest==row.Quest&&mainlineQuests.Contains(d.Quest)))
                    &&(row.Dungeon!=100000005||gate==100&&row.InProgress&&row.Quest is >=6069 and <=6071&&mainlineQuests.Contains((ushort)row.Quest))
                    &&(row.Dungeon!=5107||gate==12&&row.InProgress&&row.Quest is >=6371 and <=6378
                        &&mainlineQuests.Contains((ushort)row.Quest))
                    &&(row.Dungeon!=SoldorosTower||gate==156&&row.InProgress&&row.Quest is >=6062 and <=6065
                        &&mainlineQuests.Contains((ushort)row.Quest))
                    &&(row.Dungeon!=RubyEpisode||gate==LocalRubyCurse.Gate&&row.InProgress&&row.Quest is >=12404 and <=12406
                        &&mainlineQuests.Contains((ushort)row.Quest))
                    &&(row.Dungeon!=LocalWeiyangStory.Dungeon||gate==246&&row.InProgress&&row.Quest==LocalWeiyangStory.Quest)).ToImmutableArray();
                if(!rows.IsEmpty)gates.Add(gate,rows);
            }
            catch(InvalidDataException e){issues.Add(new(0,-1,"worldmap"+gate+": "+e.Message));}
        }
        var definitions=ImmutableArray.CreateBuilder<LocalDungeonDefinition>();var blocked=ImmutableDictionary.CreateBuilder<(uint,ushort),string>();
        var byDungeon=gates.Values.SelectMany(rows=>rows).ToLookup(row=>row.Dungeon);
        var selected=byDungeon.Select(group=>group.Key).ToHashSet();
        foreach(uint id in wanted.Except(selected).Order())issues.Add(new(id,-1,"Mainline dungeon has no main worldmap selector"));
        foreach(uint id in selected.Order())
        {
            string text;
            try{text=readDungeon(id);}catch(InvalidDataException e){if(optionalLoop?.Contains(id)!=true)issues.Add(new(id,-1,e.Message));continue;}
            var selectors=byDungeon[id];
            var mazes=Regex.Split(text,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();bool ordinary=false;
            for(int maze=0;maze<mazes.Length;maze++)
            {
                string connection=Regex.Match(mazes[maze],@"(?ms)^\[quest connection\]\s*(.*?)(?=^\[|\z)").Groups[1].Value;
                var values=Regex.Matches(connection,@"-?\d+").Select(m=>int.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();
                var linked=values.Skip(1).Where((_,at)=>at%2==0).Where(q=>q is >0 and <30000&&mainlineQuests.Contains((ushort)q)).Select(q=>(ushort)q).ToArray();
                LocalQuestDefinition? standalone=null;
                if(linked.Length==0&&values is [0,>0 and <30000,-1]&&quests.Get((ushort)values[1]) is {} candidate
                    &&Standalone(candidate,id)&&selectors.Any(row=>row.InProgress?row.Quest==candidate.Id:candidate.Grade=="mission"))
                {
                    standalone=candidate;
                    linked=[candidate.Id];
                }
                if(!wanted.Contains(id)&&standalone is null)continue;
                if(values.Length==0&&ordinary&&!HasOrdinaryVariants(id)||values.Length>0&&linked.Length==0)continue;
                try
                {
                    foreach(ushort q in linked)if(quests.Get(q) is not {} task||task.UnsupportedReason is not null)
                        throw new InvalidDataException("Quest"+q+": "+(quests.Get(q)?.UnsupportedReason??"quest is unprepared"));
                    var definition=LocalDungeonCatalog.ParseDefinition(id,text,readMap,knownMonster,maze,mainline:true,knownAic:knownAic,objectTypes:objectTypes)
                        ??throw new InvalidDataException("Mainline maze is missing");
                    if(standalone is not null)
                    {
                        // 部分任务清的是领主房的 layered 地图，而非首个基础地图。
                        if(!definition.QuestConnections.SetEquals([standalone.Id])
                            ||standalone.Kind==LocalQuestKind.ClearMap&&!definition.Rooms.Any(room=>definition.IsBossRoom(room)
                                &&(LocalDungeonCombatRules.RoomMaps(room).Contains((uint)standalone.Data[0])
                                    ||room.CinematicLayer?.MapId==standalone.Data[0])))
                            throw new InvalidDataException("Standalone quest maze does not contain its declared target");
                        definition=definition with {SelectableDifficulties=[]};
                    }
                    if(id==SoldorosTower)RequireSoldorosEpisode(definition,gates[156]);
                    if(id is 100000286 or 100000287)
                    {
                        var story=DarkDimensionStory.SingleOrDefault(d=>d.Dungeon==id&&d.Maze==maze);
                        if(story.Quest==0||definition.MinimumLevel!=96||definition.BasisLevel!=100||definition.Difficulty!=0
                            ||definition.StoryExperience?.BonusPercents.Length!=1
                            ||!gates[187].Any(row=>row.Dungeon==id&&row.Quest==story.Quest)
                            ||!definition.QuestConnections.SetEquals([story.Quest])||definition.Rooms.Length!=story.Rooms
                            ||definition.Start.MapId!=story.Start||!definition.Rooms.Any(room=>room.X==definition.BossX
                                &&room.Y==definition.BossY&&room.MapId==story.Target))
                            throw new InvalidDataException("Dark Dimension episode does not match its selector, quest or target room");
                        // Story mode declares one difficulty. Free-play flags would allow invalid story reward indices.
                        definition=definition with {SelectableDifficulties=[]};
                    }
                    if(id==100000005&&(maze>2||definition.MinimumLevel!=95||definition.Difficulty!=0
                        ||!definition.QuestConnections.SetEquals([(ushort)(6069+maze)])||definition.Rooms.Length!=1
                        ||definition.Start.MapId!=100000155+maze||definition.Start.Monsters is not [{Code:107009972,Type:3,Level:95,Dummy:true,BlocksRoom:true}]))
                        throw new InvalidDataException("Abaddon story maze does not match its quest and cinematic actor");
                    if(id==5107)
                    {
                        if(linked is not [var episode]||!definition.QuestConnections.SetEquals([episode])
                            ||!gates[12].Any(row=>row.Dungeon==id&&row.Quest==episode)
                            ||definition.MinimumLevel!=90||definition.Difficulty!=0
                            ||quests.Get(episode) is not {} quest
                            ||!definition.Rooms.Any(room=>room.X==definition.BossX&&room.Y==definition.BossY&&room.MapId==quest.Data[0])
                            ||quest.Subtype==0&&!definition.Start.Companions.Any(apc=>apc.Code==quest.Data[1]))
                            throw new InvalidDataException("Ghent story maze must match its active selector, quest and target room");
                    }
                    if(id==RubyEpisode&&(maze>2||definition.MinimumLevel!=100||definition.Difficulty!=0
                        ||!definition.QuestConnections.SetEquals([(ushort)(12404+maze)])||definition.Rooms.Length!=4
                        ||!definition.Rooms.Any(room=>room.X==definition.BossX&&room.Y==definition.BossY
                            &&room.MapId==100002589+4*maze&&room.Monsters.Any(m=>m.Type==3))))
                        throw new InvalidDataException("Ruby episode must match its fixed quest and boss room");
                    if(id==LocalWeiyangStory.Dungeon)
                    {
                        if(bindWeiyang is null||!mainlineQuests.Contains(LocalWeiyangStory.Quest)
                            ||!ResourcePins.Matches(quests.Get(LocalWeiyangStory.Quest)?.Hash,LocalWeiyangStory.QuestHash,"quest#8720")||!knownMonster(407000676))
                            throw new InvalidDataException("Weiyang story requires quest8720 and the indexed cinematic boss");
                        definition=bindWeiyang(definition);
                    }
                    RequireReachable(definition);
                    if(definition.Difficulty>4)throw new InvalidDataException("Mainline dungeon difficulty exceeds the native range");
                    if(definition.QuestConnections.IsEmpty&&definition.Difficulty==0)
                        definition=definition with {SelectableDifficulties=OrdinaryDifficulties(text)};
                    // Fixed designated mazes keep their separate clear/card scope.
                    // Ordinary selectable variants use the prepared ordinary owner;
                    // monster drops retain the PVF disable marker in either path.
                    if(definition.Difficulty!=0)
                        definition=definition with {UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=!definition.DisableDrops};
                    if(id is 100000195 or 100000197)RequireWisdomIntroduction(definition);
                    else if(id==100000196)
                    {
                        if(maze!=0||definition.MinimumLevel!=96||definition.BasisLevel!=135||definition.Difficulty!=0
                            ||!definition.QuestConnections.SetEquals([12171])||definition.StoryExperience?.BonusPercents.Length!=1
                            ||definition.Rooms.Length!=3||definition.Start is not {X:0,Y:0,MapId:100000486}
                            ||definition.BossX!=2||definition.BossY!=0
                            ||!definition.Rooms.Any(room=>LocalWisdomStory.StormLayer(definition,room))
                            ||!definition.Rooms.Any(room=>room is {X:2,Y:0,MapId:100000548,Monsters:[{Code:109010261,Type:3,BlocksRoom:true}]})
                            ||definition.Rooms.SelectMany(room=>room.Monsters).Any(monster=>monster.Level!=135))
                            throw new InvalidDataException("Storm Lane introduction requires quest12171, its combat layer and Prion boss");
                        definition=definition with {SelectableDifficulties=[]};
                    }
                    else if(definition.Rooms.SelectMany(r=>r.Monsters).Any(m=>m.Level==0))
                        throw new InvalidDataException("Mainline monster level must be positive");
                    if(definitions.Count>=4096)throw new InvalidDataException("Mainline prepared maze capacity is exceeded");
                    definitions.Add(definition);if(values.Length==0)ordinary=true;
                }
                catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or OverflowException)
                {
                    if(optionalLoop?.Contains(id)!=true)issues.Add(new(id,maze,e.Message));foreach(ushort q in linked)blocked[(id,q)]=e.Message;
                }
            }
        }
        return new(gates.ToImmutable(),definitions.ToImmutable(),issues.ToImmutable(),
            blocked.Select(row=>new BlockedMaze(row.Key.Item1,row.Key.Item2,row.Value)).ToImmutableArray());
    }
    private static ImmutableHashSet<uint> ExpandClearedLoopDungeons(IReadOnlyDictionary<int,string> worlds,HashSet<uint> mainline,
        IReadOnlySet<ushort> mainlineQuests,HashSet<uint> legacy,Func<uint,string?> dungeonPath)
    {
        var added=ImmutableHashSet.CreateBuilder<uint>();
        foreach(string text in worlds.Values)
        {
            ImmutableArray<LocalDungeonCatalog.SelectorRow> rows;
            try{rows=LocalDungeonCatalog.ParseSkySelector(text);}
            catch(InvalidDataException){continue;}
            if(!rows.Any(row=>mainline.Contains(row.Dungeon)))continue;
            foreach(var row in rows)
                if(!row.InProgress&&row.Quest is >0 and <30000&&mainlineQuests.Contains((ushort)row.Quest)&&!legacy.Contains(row.Dungeon)
                    &&dungeonPath(row.Dungeon)?.Contains("RingOfCirculation",StringComparison.OrdinalIgnoreCase)==true
                    &&mainline.Add(row.Dungeon))
                    added.Add(row.Dungeon);
        }
        return added.ToImmutable();
    }
    internal static void RequireReachable(LocalDungeonDefinition definition)
    {
        var rooms=LocalDungeonNavigation.OrderedRooms(definition).ToDictionary(r=>((int)r.X,(int)r.Y));
        var visited=new HashSet<(int,int)>{(definition.Start.X,definition.Start.Y)};var queue=new Queue<LocalDungeonRoom>();queue.Enqueue(definition.Start);
        while(queue.TryDequeue(out var room))
            foreach(var (x,y,exit,entry) in new[]{(1,0,1,4),(0,-1,2,8),(-1,0,4,1),(0,1,8,2)})
            {
                var key=(room.X+x,room.Y+y);
                if((room.Gates&exit)!=0&&rooms.TryGetValue(key,out var target)&&(target.Gates&entry)!=0&&visited.Add(key))queue.Enqueue(target);
            }
        if(visited.Count!=rooms.Count)throw new InvalidDataException("Mainline maze contains rooms unreachable through reciprocal gates");
    }
}
