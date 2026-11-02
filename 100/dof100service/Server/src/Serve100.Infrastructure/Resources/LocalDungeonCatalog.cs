using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Gran selector permissions remain ordinary worldmap rows. A supported
/// quest maze requires an accepted server-qualified quest in the same dungeon.</summary>
public sealed partial class LocalDungeonCatalog(PvfResourceProvider resources,ILocalQuestCatalog? quests=null,
    ILocalWisdomEquipmentCatalog? wisdomEquipment=null,LocalPvfItemTemplates? itemTemplates=null,ILocalTutorialCatalog? tutorials=null) : ILocalDungeonCatalog
{
    private const int Budget=1024*1024;
    private const int TrainingGate=102;
    private readonly object _gate=new();
    private sealed record SkyBranch(LocalQuestDefinition Quest,LocalDungeonDefinition Dungeon);
    private sealed record Snapshot(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>> Gran,
        ImmutableDictionary<ushort,SkyBranch> Sky)
    {
        public ImmutableDictionary<uint,LocalDungeonDefinition> PassOrdinary {get;init;}=ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
        public LocalMainlineDungeonCatalog? Mainline {get;init;}
        public ImmutableArray<AdvancementBranch> Advancement {get;init;}=[];
        public ImmutableArray<FarmingBranch> Farming {get;init;}=[];
        public ImmutableDictionary<uint,LocalDungeonDefinition> Training {get;init;}=ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
        public ImmutableArray<LocalDungeonDefinition> Wisdom {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> StormLane {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> Ruby {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> Abaddon {get;init;}=[];
    }
    private Snapshot? _snapshot;
    public LocalRubyResources? RubyResources=>Current().Ruby.FirstOrDefault()?.RubyResources;
    internal sealed record SelectorRow(uint Dungeon,int Quest,bool InProgress);
    private static readonly ImmutableHashSet<ushort> UnsupportedAdventureQuests=[7939,7940];
    public ImmutableArray<LocalDungeonDefinition> PreparedDefinitions()
    {
        var snapshot=Current();
        return snapshot.Gran.Values.SelectMany(rows=>rows).Concat(snapshot.Sky.Values.Select(row=>row.Dungeon))
            .Concat(snapshot.PassOrdinary.Values).Concat(snapshot.Advancement.Select(row=>row.Dungeon)).Concat(snapshot.Mainline?.Definitions??[])
            .Concat(snapshot.Farming.Select(row=>row.Dungeon)).Concat(snapshot.Training.Values)
            .Concat(snapshot.Wisdom).Concat(snapshot.StormLane).Concat(snapshot.Ruby).Concat(snapshot.Abaddon).ToImmutableArray();
    }
    public ImmutableArray<LocalDungeonResourceIssue> UnavailableMainlineMazes=>Current().Mainline?.Issues??[];
    public ImmutableArray<uint> Available(int gate,byte level)=>gate==TrainingGate
        ?Current().Training.Values.Where(d=>level>=d.MinimumLevel).OrderBy(d=>d.Id).Select(d=>d.Id).ToImmutableArray()
        :gate==2
        ?Current().Gran.Values.Select(rows=>rows.Single(d=>d.QuestConnections.IsEmpty)).Where(d=>level>=d.MinimumLevel)
            .OrderBy(d=>d.Id).Select(d=>d.Id).ToImmutableArray():[];
    public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==TrainingGate
        ?Current().Training.TryGetValue(id,out var training)&&level>=training.MinimumLevel?training:null
        :gate==2
        &&Current().Gran.TryGetValue(id,out var rows)&&rows.Single(d=>d.QuestConnections.IsEmpty) is {} value&&level>=value.MinimumLevel?value:null;
    public byte? MinimumEntryLevel(int gate,uint id,LocalCharacter character)
    {
        var snapshot=Current();
        if(gate==185 && snapshot.PassOrdinary.TryGetValue(id,out var pass))
            return character.Gameplay.Initialized && character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3167)!=0
                ?pass.MinimumLevel:null;
        if(snapshot.Mainline?.Contains(gate,id)==true)return snapshot.Mainline.MinimumEntryLevel(gate,id,character);
        // Gran/training ordinary definitions have no separate quest unlock here.
        return Get(gate,id,100)?.MinimumLevel;
    }
    public ImmutableArray<uint> AvailableForCharacter(int gate,LocalCharacter character)
    {
        if(gate==LocalTutorialRules.Gate)return LocalTutorialRules.Match(character,tutorials) is {} opening?[opening.Dungeon.Id]:[];
        var snapshot=Current();
        var ids=Available(gate,character.Level).ToBuilder();
        if(gate==185)
        {
            if(snapshot.Sky.Any(row=>row.Value.Dungeon.Id==11&&QualifiedSky(snapshot,row.Key,character)))ids.Add(11);
            foreach(uint id in snapshot.PassOrdinary.Keys.Order())if(PassAllowed(snapshot,id,character))ids.Add(id);
        }
        ids.AddRange(snapshot.Advancement.Where(row=>row.Gate==gate&&QualifiedAdvancement(row,character)).Select(row=>row.Dungeon.Id));
        ids.AddRange(snapshot.Mainline?.Available(gate,character)??[]);
        ids.AddRange(snapshot.Farming.Where(row=>row.Gate==gate&&FarmingAllowed(row,character)).Select(row=>row.Dungeon.Id));
        if(gate==LocalWisdomRules.Gate&&!snapshot.Wisdom.IsEmpty&&WisdomAllowed(character))ids.Add(LocalWisdomRules.Dungeon);
        if(gate==LocalStormLaneRules.Gate&&LocalStormLaneRules.Allowed(character))ids.AddRange(snapshot.StormLane.Select(row=>row.Id));
        if(gate==LocalRubyCurse.Gate&&LocalRubyCurse.Allowed(character))ids.AddRange(snapshot.Ruby.Select(row=>row.Id));
        if(gate==LocalAbaddonRules.Gate)ids.AddRange(snapshot.Abaddon.Where(row=>LocalAbaddonRules.Allowed(character,row.Id)).Select(row=>row.Id));
        return ids.Distinct().Order().ToImmutableArray();
    }
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests)
        =>GetForCharacter(gate,id,character,questHint,eligibleQuests,0);
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty)
        =>GetForCharacter(gate,id,character,questHint,eligibleQuests,difficulty,0);
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed)
        =>GetForCharacter(gate,id,character,questHint,eligibleQuests,difficulty,seed,0);
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed,ushort challengeStage)
    {
        if(gate==LocalTutorialRules.Gate)return difficulty==0&&challengeStage==0&&LocalTutorialRules.Match(character,tutorials) is {} opening&&opening.Dungeon.Id==id?opening.Dungeon:null;
        if(LocalAbaddonRules.Supported(id))
        {
            var prison=Current().Abaddon.SingleOrDefault(row=>row.Id==id);
            return gate==LocalAbaddonRules.Gate&&LocalAbaddonRules.Allowed(character,id)
                &&prison?.SelectableDifficulties.Contains(difficulty)==true?prison with {Difficulty=difficulty}:null;
        }
        if(LocalRubyCurse.Supported(id))
        {
            var floors=Current().Ruby.Where(row=>row.Id==id).ToArray();
            return gate==LocalRubyCurse.Gate&&LocalRubyCurse.Allowed(character)&&difficulty==2&&floors.Length!=0
                ?floors[seed%(uint)floors.Length]:null;
        }
        if(LocalStormLaneRules.Supported(id))
            return gate==LocalStormLaneRules.Gate&&LocalStormLaneRules.Allowed(character)&&difficulty==4
                ?Current().StormLane.SingleOrDefault(row=>row.Id==id):null;
        if(id==LocalWisdomRules.Dungeon&&gate==LocalWisdomRules.Gate)
        {
            if(!WisdomAllowed(character)||challengeStage!=0||difficulty>1||Current().Wisdom.IsEmpty||wisdomEquipment is null)return null;
            var reward=wisdomEquipment.Plan(seed);LocalWisdomRules.Validate(reward);
            var variants=Current().Wisdom.Where(row=>row.Rooms.SelectMany(room=>room.Monsters)
                .Any(monster=>monster.HellPhase==3&&monster.Code==(reward.Pool==3?109010633U:109010632U))).ToArray();
            return variants[seed%(uint)variants.Length] with {Difficulty=difficulty,WisdomReward=reward};
        }
        var farmingRows=Current().Farming.Where(row=>row.Gate==gate&&row.Dungeon.Id==id).ToArray();
        if(farmingRows.Length!=0)
        {
            var farming=farmingRows[seed%(uint)farmingRows.Length];
            return FarmingAllowed(farming,character)
                &&farming.Dungeon.SelectableDifficulties.Contains(difficulty)
                &&(farming.Dungeon.ChallengeStages.IsEmpty?challengeStage==0:farming.Dungeon.ChallengeStages.Contains(challengeStage))
                ?farming.Dungeon with {Difficulty=difficulty,ChallengeStage=challengeStage}:null;
        }
        if(challengeStage!=0)return null;
        var advancement=Current().Advancement.Where(row=>row.Gate==gate&&row.Dungeon.Id==id).ToArray();
        if(advancement.Length!=0)
        {
            if(eligibleQuests.IsDefault||questHint!=0&&(questHint>ushort.MaxValue||!eligibleQuests.Contains((ushort)questHint)))
                throw new InvalidDataException("Advancement maze hint is not a current server-qualified quest");
            return advancement.Where(row=>(questHint==0||questHint==row.Quest.Id)&&eligibleQuests.Contains(row.Quest.Id)&&QualifiedAdvancement(row,character))
                .OrderByDescending(row=>questHint==row.Quest.Id).ThenBy(row=>row.Quest.Id).Select(row=>row.Dungeon).FirstOrDefault();
        }
        if(Current().Mainline is {} mainline&&mainline.Contains(gate,id))return mainline.Get(gate,id,character,questHint,eligibleQuests,difficulty);
        if(gate==185)
        {
            if(id is not (11 or 12 or 13))return null;
            var snapshot=Current();
            if(id!=11&&!PassAllowed(snapshot,id,character))return null;
            if(eligibleQuests.IsDefault||questHint!=0&&(questHint>ushort.MaxValue||!eligibleQuests.Contains((ushort)questHint)))
                throw new InvalidDataException("Sky quest hint is not in the current server-qualified selection");
            var skyCandidates=questHint==0?eligibleQuests.Distinct().Order():Enumerable.Repeat((ushort)questHint,1);
            foreach(ushort quest in skyCandidates)
                if(snapshot.Sky.TryGetValue(quest,out var branch)&&branch.Dungeon.Id==id&&QualifiedSky(snapshot,quest,character))return branch.Dungeon;
            return snapshot.PassOrdinary.GetValueOrDefault(id);
        }
        if(gate!=2||!Current().Gran.TryGetValue(id,out var rows))return null;
        if(eligibleQuests.IsDefault||questHint!=0&&(questHint>ushort.MaxValue||!eligibleQuests.Contains((ushort)questHint)))
            throw new InvalidDataException("Quest maze selection has no current server-qualified quest");
        if(questHint!=0&&UnsupportedAdventureQuests.Contains((ushort)questHint))
            throw new InvalidDataException("The optional adventure quest maze is not supported");
        var candidates=(questHint==0?eligibleQuests:eligibleQuests.Prepend((ushort)questHint)).Distinct().Where(q=>!UnsupportedAdventureQuests.Contains(q));
        foreach(ushort quest in candidates)
        {var branch=rows.FirstOrDefault(d=>d.QuestConnections.Contains(quest));if(branch is not null)return character.Level>=branch.MinimumLevel?branch:null;}
        return Get(gate,id,character.Level);
    }
    private static bool PassAllowed(Snapshot snapshot,uint id,LocalCharacter character)=>snapshot.PassOrdinary.TryGetValue(id,out var ordinary)
        &&character.Gameplay.Initialized&&character.Level>=ordinary.MinimumLevel&&character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3167)!=0;
    private bool QualifiedSky(Snapshot snapshot,ushort id,LocalCharacter character)
    {
        if(quests is null||!snapshot.Sky.TryGetValue(id,out var branch)||quests.Get(id)!=branch.Quest
            ||character.Gameplay.Quests.Active.Count>20||character.Level<branch.Dungeon.MinimumLevel
            ||!character.Gameplay.Quests.Active.TryGetValue(id,out var active)||active.ObjectiveHash!=branch.Quest.Hash
            ||active.Remaining.IsDefault||active.Remaining.Length!=1||active.Remaining[0]>1||active.Receipts is null)
            return false;
        return LocalQuestsRules.AcceptanceIssue(character,branch.Quest,quests) is null;
    }
    private Snapshot Current()
    {
        lock(_gate)
        {
            if(_snapshot is not null)return _snapshot;
            var worlds=resources.ReadIndex("worldmap",Budget);
            if(!worlds.Entries.TryGetValue(2,out var worldPath))throw new InvalidDataException("Gran worldmap2 is missing");
            string world=resources.ReadText(worldPath,Budget);
            long[] values=Numbers(Block(world,"dungeon").Split("[in progress]",StringSplitOptions.None)[0]);
            var ids=values.Chunk(2).Where(r=>r.Length==2&&r[0]>0&&r[0]<=int.MaxValue&&r[1]==-1)
                .Select(r=>(uint)r[0]).Distinct().ToArray();
            if(ids.Length==0)throw new InvalidDataException("Gran worldmap has no ordinary dungeon entries");
            var dungeons=resources.ReadIndex("dungeon",Budget);var maps=resources.ReadIndex("map",Budget);
            var monsters=resources.ReadIndex("monster",Budget);
            var result=ImmutableDictionary.CreateBuilder<uint,ImmutableArray<LocalDungeonDefinition>>();
            foreach(uint id in ids)
            {
                if(!dungeons.Entries.TryGetValue(id,out var path))throw new InvalidDataException("Gran dungeon definition is missing");
                string text=resources.ReadText(path,Budget);
                var mazes=Regex.Split(text,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
                var branches=ImmutableArray.CreateBuilder<LocalDungeonDefinition>();
                bool ordinaryAdded=false;
                for(int maze=0;maze<mazes.Length;maze++)
                {
                    var connections=QuestConnections(mazes[maze]);
                    if(connections.IsEmpty&&ordinaryAdded||!connections.IsEmpty&&connections.All(UnsupportedAdventureQuests.Contains))continue;
                    var parsed=ParseDefinition(id,text,map=>maps.Entries.TryGetValue(map,out var mapPath)
                        ?resources.ReadText(mapPath,Budget):throw new InvalidDataException("Dungeon room resource is missing"),
                        code=>monsters.Entries.ContainsKey(code),maze)!;
                    parsed=PrepareFrostGate(resources,parsed,maps,monsters);
                    branches.Add(parsed);if(connections.IsEmpty)ordinaryAdded=true;
                }
                if(ordinaryAdded)result.Add(id,branches.ToImmutable());
            }
            var sky=ImmutableDictionary<ushort,SkyBranch>.Empty;
            var ordinary=ImmutableDictionary.CreateBuilder<uint,LocalDungeonDefinition>();
            if(quests is not null)
            {
                if(!worlds.Entries.TryGetValue(185,out var skyWorld)||!dungeons.Entries.TryGetValue(11,out var skyDungeon))
                    throw new InvalidDataException("Sky gate185 worldmap or dungeon11 is missing");
                sky=BuildSky(resources.ReadText(skyWorld,Budget),resources.ReadText(skyDungeon,Budget),
                    map=>maps.Entries.TryGetValue(map,out var mapPath)?resources.ReadText(mapPath,Budget)
                        :throw new InvalidDataException("Sky quest room resource is missing"),code=>monsters.Entries.ContainsKey(code),quests);
                foreach(uint id in new uint[]{12,13})
                {
                    if(!dungeons.Entries.TryGetValue(id,out var path))throw new InvalidDataException("Pass-qualified Sky dungeon is missing");
                    var prepared=BuildPassDungeon(id,resources.ReadText(skyWorld,Budget),resources.ReadText(path,Budget),
                        map=>maps.Entries.TryGetValue(map,out var mapPath)?resources.ReadText(mapPath,Budget)
                            :throw new InvalidDataException("Pass-qualified Sky room resource is missing"),code=>monsters.Entries.ContainsKey(code),quests);
                    ordinary.Add(id,prepared.Ordinary);sky=sky.AddRange(prepared.Quests);
                }
            }
            var advancement=quests is null?ImmutableArray<AdvancementBranch>.Empty:BuildAdvancement(worlds,dungeons,maps,monsters);
            if(quests is not null)advancement=advancement.AddRange(BuildTournament(worlds,dungeons,maps,monsters)
                .Select(row=>new AdvancementBranch(row.Gate,row.Quest,row.Dungeon with {Tournament=row.Tournament})));
            var training=ImmutableDictionary.CreateBuilder<uint,LocalDungeonDefinition>();
            if(worlds.Entries.TryGetValue(TrainingGate,out var trainingWorld))
                foreach(uint id in Numbers(Block(resources.ReadText(trainingWorld,Budget),"dungeon")
                    .Split("[in progress]",StringSplitOptions.None)[0]).Chunk(2)
                    .Where(row=>row.Length==2&&row[0]>0&&row[0]<=int.MaxValue&&row[1]==-1).Select(row=>(uint)row[0]).Distinct())
                {
                    if(!dungeons.Entries.TryGetValue(id,out var trainingDungeon))
                        throw new InvalidDataException("Training dungeon definition is missing");
                    var parsed=ParseDefinition(id,resources.ReadText(trainingDungeon,Budget),
                        map=>maps.Entries.TryGetValue(map,out var mapPath)?resources.ReadText(mapPath,Budget)
                            :throw new InvalidDataException("Training room resource is missing"),
                        code=>monsters.Entries.ContainsKey(code),0)!;
                    training.Add(id,parsed with {EntryFatigueCost=0,RoomFatigueCost=0,DisableDrops=true,
                        DisableClearReward=true,DisableExperience=true,UsesOrdinaryRewards=false,ExperienceMultiplier=0});
                }
            var legacy=result.Keys.Concat(sky.Values.Select(row=>row.Dungeon.Id)).Concat(ordinary.Keys)
                .Concat(advancement.Select(row=>row.Dungeon.Id)).Concat(FarmingIds).Concat(training.Keys)
                .Concat(LocalStormLaneRules.NormalIds).Concat(Enumerable.Range(100000139,12).Select(id=>(uint)id))
                .Concat(LocalRubyCurse.Ids).Concat(Enumerable.Range(100000640,11).Select(id=>(uint)id))
                .Concat(LocalAbaddonRules.Ids)
                .Concat(new uint[]{7123,5100,100000194,100000325,291100433,291100434,100000006,100000156,123,124,LocalWisdomRules.Dungeon}).ToHashSet();
            var mainline=quests is null?null:LocalMainlineDungeonCatalog.Prepare(resources,quests,legacy);
            var farmingAics=quests is null?null:resources.ReadIndex("aicharacter",Budget);
            var farming=ImmutableArray<FarmingBranch>.Empty;
            if(quests is not null)
                foreach(uint id in FarmingIds)
                {
                    int gate=LocalFarmingDungeonRules.Gate(id);
                    farming=farming.AddRange(BuildFarming(resources.ReadText(worlds.Entries[gate],Budget),
                        resources.ReadText("etc/guidesystem/100lvfarmingguideregulartab.etc",Budget),
                        resources.ReadText(dungeons.Entries[id],Budget),
                        map=>maps.Entries.TryGetValue(map,out string? path)?resources.ReadDungeonMapText(path,Budget)
                            :throw new InvalidDataException("Farming map index entry is missing"),
                        code=>monsters.Entries.ContainsKey(code),code=>farmingAics!.Entries.ContainsKey(code),id,gate));
                }
            var cinematics=new LocalDungeonCinematicBindings(resources);
            foreach(uint id in result.Keys.ToArray())result[id]=result[id].Select(cinematics.Bind).ToImmutableArray();
            sky=sky.ToImmutableDictionary(pair=>pair.Key,pair=>pair.Value with {Dungeon=cinematics.Bind(pair.Value.Dungeon)});
            foreach(uint id in ordinary.Keys.ToArray())ordinary[id]=cinematics.Bind(ordinary[id]);
            advancement=advancement.Select(row=>row with {Dungeon=cinematics.Bind(row.Dungeon)}).ToImmutableArray();
            mainline=mainline?.BindCinematics(cinematics);
            farming=farming.Select(row=>row with {Dungeon=cinematics.Bind(row.Dungeon)}).ToImmutableArray();
            foreach(uint id in training.Keys.ToArray())training[id]=cinematics.Bind(training[id]);
            var wisdom=wisdomEquipment is null?ImmutableArray<LocalDungeonDefinition>.Empty:
                BuildWisdom(resources.ReadText(worlds.Entries[LocalWisdomRules.Gate],Budget),resources.ReadText(dungeons.Entries[LocalWisdomRules.Dungeon],Budget),
                    resources.ReadText("etc/hellparty.etc",Budget),
                    map=>resources.ReadDungeonMapText(maps.Entries[map],Budget),code=>monsters.Entries.ContainsKey(code),wisdomEquipment.Hash,
                    resources.ReadText("etc/freepassitem.etc",Budget));
            var storm=quests is null?ImmutableArray<LocalDungeonDefinition>.Empty:
                BuildStormLane(resources.ReadText(worlds.Entries[LocalStormLaneRules.Gate],Budget),resources.ReadText("etc/dungeonetc/stormlane.etc",Budget),
                    id=>resources.ReadText(dungeons.Entries[id],Budget),id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),code=>monsters.Entries.ContainsKey(code),
                    map=>{string path=maps.Entries[map];return resources.ReadText(path[..(path.LastIndexOf('/')+1)]+"Action/Dummy_Boss_Kill.act",Budget);},
                    path=>resources.ReadText(path,Budget));
            string rubyParameters=quests is null?"":resources.ReadText("etc/curseofbloodyfruit/curseofbloodyfruitparameter.etc",Budget);
            var rubyRules=quests is null?null:ParseRubyRules(rubyParameters);
            var ruby=quests is null?ImmutableArray<LocalDungeonDefinition>.Empty:BuildRuby(resources.ReadText(worlds.Entries[180],Budget),
                rubyParameters,id=>resources.ReadText(dungeons.Entries[id],Budget),id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),code=>monsters.Entries.ContainsKey(code))
                .AddRange(BuildRubyHidden(rubyParameters,id=>resources.ReadText(dungeons.Entries[id],Budget),id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),code=>monsters.Entries.ContainsKey(code)))
                .Select(row=>row with {RubyResources=rubyRules}).ToImmutableArray();
            var abaddonItems=itemTemplates??new LocalPvfItemTemplates(resources);
            if(quests is not null)abaddonItems.Prepare([10313060,490014289]);
            var abaddon=quests is null?ImmutableArray<LocalDungeonDefinition>.Empty:BuildAbaddon(resources.ReadText(worlds.Entries[100],Budget),
                resources.ReadText("etc/abaddonimprisoned/abaddonimprisonedinfo.etc",Budget),id=>resources.ReadText(dungeons.Entries[id],Budget),
                id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),code=>monsters.Entries.ContainsKey(code),
                resources.ReadText("etc/itemdropinfo_clearreward.etc",Budget),abaddonItems.Get);
            _snapshot=new(result.ToImmutable(),sky){PassOrdinary=ordinary.ToImmutable(),Mainline=mainline,Advancement=advancement,Farming=farming,
                Training=training.ToImmutable(),Wisdom=wisdom,StormLane=storm,Ruby=ruby,Abaddon=abaddon};return _snapshot;
        }
    }
    internal static ImmutableArray<SelectorRow> ParseSkySelector(string text)
    {
        if(text.Length>Budget)throw new InvalidDataException("Sky worldmap exceeds its parser budget");
        // Extra maps have a separate selector owner; only the main world185 block qualifies this gate.
        var extra=Match(text,@"^\[extra map\]");string main=extra.Success?text[..extra.Index]:text;
        var blocks=Matches(main,@"^\[dungeon\]\s*(.*?)^\[/dungeon\]").ToArray();
        if(blocks.Length!=1||Matches(main,@"^\[dungeon\]").Count()!=1||Matches(main,@"^\[/dungeon\]").Count()!=1)
            throw new InvalidDataException("Sky worldmap requires one complete main dungeon block");
        string body=blocks[0].Groups[1].Value;
        var tokens=Regex.Matches(body,@"\G\s*(?<token>\[in progress\]|\[is clear quest\]|-?\d+)\s*",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(tokens.Count==0||tokens[^1].Index+tokens[^1].Length!=body.Length)
            throw new InvalidDataException("Sky worldmap contains unsupported selector syntax");
        var rows=ImmutableArray.CreateBuilder<SelectorRow>();int at=0;
        long Integer()=>at<tokens.Count&&long.TryParse(tokens[at++].Groups["token"].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long value)
            ?value:throw new InvalidDataException("Sky selector requires complete integer qualification rows");
        while(at<tokens.Count)
        {
            long dungeon=Integer();bool inProgress=at<tokens.Count&&tokens[at].Groups["token"].Value.Equals("[in progress]",StringComparison.OrdinalIgnoreCase);
            bool explicitClear=at<tokens.Count&&tokens[at].Groups["token"].Value.Equals("[is clear quest]",StringComparison.OrdinalIgnoreCase);
            if(inProgress||explicitClear)at++;
            long quest=Integer();
            if(dungeon is <=0 or >int.MaxValue||quest is < -1 or 0 or >=30000||(inProgress||explicitClear)&&quest==-1)
                throw new InvalidDataException("Sky selector dungeon or quest qualification is out of range");
            rows.Add(new((uint)dungeon,(int)quest,inProgress));
        }
        return rows.ToImmutable();
    }
    private static ImmutableDictionary<ushort,SkyBranch> BuildSky(string world,string dungeon,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,ILocalQuestCatalog quests)
    {
        var selectors=ParseSkySelector(world);
        var result=ImmutableDictionary.CreateBuilder<ushort,SkyBranch>();
        foreach(var (id,maze,start,boss,count,prerequisite) in new (ushort,int,uint,uint,int,ushort)[]
            {(3163,2,57879,57887,9,3162),(3164,3,57888,57894,7,3163)})
        {
            if(selectors.Count(row=>row.Dungeon==11&&row.InProgress&&row.Quest==id)!=1)
                throw new InvalidDataException("Sky world185 requires one exact in-progress qualification for quest"+id);
            var quest=quests.Get(id)??throw new InvalidDataException("Sky task has no prepared quest definition");
            if(quest.UnsupportedReason is not null||quest.Kind!=LocalQuestKind.ClearMap||quest.Subtype!=-1||quest.Grade!="epic"
                ||quest.MinimumLevel!=17||quest.Data.IsDefault||!quest.Data.SequenceEqual(new[]{checked((int)boss)})
                ||quest.DestinationDungeons.IsDefault||!quest.DestinationDungeons.SequenceEqual(new[]{11})
                ||quest.Required.IsDefault||quest.Required.Length!=1||quest.Required[0].IsDefault||!quest.Required[0].SequenceEqual(new[]{prerequisite})
                ||quest.Hash is not {Length:64}||!quest.Hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Sky task metadata differs from the confirmed quest maze");
            var definition=ParseDefinition(11,dungeon,readMap,knownMonster,maze)
                ??throw new InvalidDataException("Sky task maze is missing");
            if(definition.MinimumLevel!=17||definition.Start.MapId!=start||definition.Rooms.Length!=count
                ||!definition.QuestConnections.SetEquals(new[]{id})
                ||definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY).MapId!=boss
                ||!definition.Rooms.Select(room=>room.MapId).Order().SequenceEqual(Enumerable.Range((int)start,count).Select(map=>(uint)map)))
                throw new InvalidDataException("Sky task maze does not contain the complete confirmed start and objective rooms");
            result.Add(id,new(quest,definition));
        }
        return result.ToImmutable();
    }
    internal static LocalDungeonCatalog ParseSkyResources(string world,string dungeon,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,ILocalQuestCatalog quests,IEnumerable<LocalDungeonDefinition>? gran=null)
    {
        var catalog=new LocalDungeonCatalog(null!,quests);
        catalog._snapshot=new((gran??[]).GroupBy(row=>row.Id).ToImmutableDictionary(group=>group.Key,group=>group.ToImmutableArray()),
            BuildSky(world,dungeon,readMap,knownMonster,quests));
        return catalog;
    }
    private static (LocalDungeonDefinition Ordinary,ImmutableDictionary<ushort,SkyBranch> Quests) BuildPassDungeon(
        uint dungeonId,string world,string dungeon,Func<uint,string> readMap,Func<uint,bool> knownMonster,ILocalQuestCatalog quests)
    {
        if(ParseSkySelector(world).Count(row=>row.Dungeon==dungeonId&&!row.InProgress&&row.Quest==3167)!=1)
            throw new InvalidDataException("Sky entrance requires the completed quest3167 selector row");
        byte minimum=dungeonId==12?(byte)19:(byte)20;
        (ushort Id,int Maze,uint Start,uint Boss,int Count)[] expected=dungeonId switch
        {
            12=>[(0,0,58606,58613,8),(3168,3,57895,57901,7),(3169,4,57903,57911,9)],
            13=>[(0,0,58614,58630,9),(3170,2,57912,57918,7),(3171,3,57919,57926,8)],
            _=>throw new InvalidDataException("Unsupported pass-qualified Sky dungeon")
        };
        var branches=ImmutableDictionary.CreateBuilder<ushort,SkyBranch>();
        LocalDungeonDefinition? ordinary=null;
        foreach(var (id,maze,start,boss,count) in expected)
        {
            var definition=ParseDefinition(dungeonId,dungeon,readMap,knownMonster,maze)
                ??throw new InvalidDataException("Pass-qualified Sky maze is missing");
            var expectedMaps=dungeonId==13&&id==0?Enumerable.Range(58614,8).Select(map=>(uint)map).Append(58630U)
                :Enumerable.Range((int)start,count).Select(map=>(uint)map);
            if(definition.MinimumLevel!=minimum||definition.Start.MapId!=start||definition.Rooms.Length!=count
                ||!definition.QuestConnections.SetEquals(id==0?Array.Empty<ushort>():new[]{id})
                ||definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY).MapId!=boss
                ||!definition.Rooms.Select(room=>room.MapId).Order().SequenceEqual(expectedMaps))
                throw new InvalidDataException("Pass-qualified Sky maze differs from its complete confirmed room graph");
            if(id==0){ordinary=definition;continue;}
            var quest=quests.Get(id)??throw new InvalidDataException("Sky task has no prepared definition");
            if(quest.UnsupportedReason is not null||quest.Kind!=LocalQuestKind.ClearMap||quest.Subtype!=-1||quest.Grade!="epic"
                ||quest.MinimumLevel!=minimum||quest.Data.IsDefault||!quest.Data.SequenceEqual(new[]{checked((int)boss)})
                ||quest.DestinationDungeons.IsDefault||!quest.DestinationDungeons.SequenceEqual(new[]{(int)dungeonId})
                ||quest.Required.IsDefault||quest.Required.Length!=1||quest.Required[0].IsDefault||!quest.Required[0].SequenceEqual(new[]{(ushort)(id-1)})
                ||quest.Hash is not {Length:64}||!quest.Hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Sky task metadata differs from its confirmed maze");
            branches.Add(id,new(quest,definition));
        }
        return (ordinary!,branches.ToImmutable());
    }
    internal static LocalDungeonCatalog ParsePuppetResources(string world,string dungeon,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,ILocalQuestCatalog quests)
        =>ParsePassResources(12,world,dungeon,readMap,knownMonster,quests);
    internal static LocalDungeonCatalog ParsePassResources(uint id,string world,string dungeon,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,ILocalQuestCatalog quests)
    {
        var prepared=BuildPassDungeon(id,world,dungeon,readMap,knownMonster,quests);
        return new(null!,quests){_snapshot=new(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty,prepared.Quests)
            {PassOrdinary=ImmutableDictionary<uint,LocalDungeonDefinition>.Empty.Add(id,prepared.Ordinary)}};
    }
    // Pure parser shares the production grammar with independent synthetic tests.
    public static LocalDungeonDefinition? ParseDefinition(uint id,string text,Func<uint,string> readMap,Func<uint,bool> knownMonster,int? mazeIndex=null,bool mainline=false,Func<uint,bool>? knownAic=null)
    {
        var mazes=Regex.Split(text,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
        int maze=mazeIndex??Array.FindIndex(mazes,m=>!m.Contains("[quest connection]",StringComparison.OrdinalIgnoreCase));
        if(maze<0)return null;
        if(maze>=mazes.Length)throw new InvalidDataException("Requested maze is absent from the server resource");
        string selected=mazes[maze];
        long[] start=Numbers(Block(selected,"start map")),boss=Numbers(Block(selected,"boss map"));
        if((mainline?(start.Length<2||start.Length%2!=0||boss.Length<2||boss.Length%2!=0):(start.Length!=2||boss.Length!=2))
            ||id is 0 or >int.MaxValue)throw new InvalidDataException("Invalid ordinary maze identity");
        // Explicit local deterministic placement policy: use the first listed start/boss pair.
        // Additional native random candidates are not additional simultaneous bosses.
        // A layered placement lists every alias after X/Y. Map/boss alternatives
        // retain the existing deterministic first-map policy.
        var specs=Matches(Block(selected,"map specification"),"`(map|boss|layered)`\\s+(\\d+)\\s+(\\d+)\\s+(\\d+(?:\\s+\\d+)*)")
            .SelectMany(m=>Numbers(m.Groups[4].Value).Take(m.Groups[1].Value=="layered"?int.MaxValue:1)
                .Select(map=>(Kind:m.Groups[1].Value,X:Number(m.Groups[2].Value),Y:Number(m.Groups[3].Value),Map:checked((uint)map)))).ToArray();
        var groups=specs.Where(row=>row.Kind!="layered").GroupBy(row=>(row.X,row.Y)).ToArray();
        if(groups.Length is 0 or >256)throw new InvalidDataException("Dungeon room count exceeds capacity");
        if(specs.Any(row=>row.Kind=="layered"&&!groups.Any(g=>g.Key==(row.X,row.Y))))
            throw new InvalidDataException("Layered map has no materialized room");
        long[] size=Numbers(Section(selected,"size"));string grid=Regex.Replace(Section(selected,"greed"),@"[\s`,]","");
        if(size.Length<2||size[0]<=0||size[1]<=0||size[0]*size[1]>65536)throw new InvalidDataException("Invalid ordinary maze size");
        int width=checked((int)size[0]),height=checked((int)size[1]);int stride=grid.Length==width*height*2?2:1;
        if(grid.Length!=width*height*stride)throw new InvalidDataException("Invalid ordinary maze gates");
        int basis=checked((int)Scalar(text,"basis level",1));decimal multiplier=DecimalScalar(text,"experience increasing point",1);
        // Native [difficulty level] declares which of the five difficulty slots
        // this dungeon exposes (1=enabled). Ordinary free entry uses these flags.
        var difficultyFlags=Numbers(Section(text,"difficulty level",optional:true));
        if(difficultyFlags.Length!=0&&(difficultyFlags.Length!=5||difficultyFlags.Any(value=>value is not (0 or 1))))
            throw new InvalidDataException("Dungeon difficulty flags require five native entries");
        var selectableDifficulties=difficultyFlags.Length==0?ImmutableArray<byte>.Empty
            :Enumerable.Range(0,5).Where(index=>difficultyFlags[index]==1).Select(index=>(byte)index).ToImmutableArray();
        if(multiplier<0)throw new InvalidDataException("Negative dungeon experience multiplier");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var rooms=ImmutableArray.CreateBuilder<LocalDungeonRoom>();
        foreach(var group in groups)
        {
            var firstSpec=group.First();var specification=firstSpec;
            if(group.Key.X==boss[0]&&group.Key.Y==boss[1])
            {var bosses=group.Where(row=>row.Kind=="boss").ToArray();if(bosses.Length>0)specification=bosses[^1];}
            uint map=specification.Map;string mapText=readMap(map);
            hash.AppendData(BitConverter.GetBytes(map));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(mapText)));
            var actors=ImmutableArray.CreateBuilder<LocalDungeonMonster>();long[] teams=Numbers(Section(mapText,"monster team",optional:true));
            string monsterBody=Block(mapText,"monster",optional:true);
            string numericRow="(\\d+)\\s+(\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(\\d+)\\s+(\\d+)\\s+";
            // Map-owned modifiers precede rank and do not change the network category.
            // Only the zero-effect champion form is implemented; unknown effects fail closed.
            string nativeTail=@"`\[fixed\]`\s+(?:`\[NPC\]`\s+(?<npc>\d+)\s+)?(?<dummy>`\[dummy\]`\s+)?(?<displaydummy>`\[displayhuntdummy\]`\s+)?"
                +@"(?:`(?<rank>\[(?:normal|boss)\])`|`(?<rank>\[(?:champion|super champion)\])`\s+0(?=\s|\z))\s*";
            var monsterRows=Matches(monsterBody,mainline?@"\G\s*"+numericRow+nativeTail
                :numericRow+"`([^`]+)`\\s+`([^`]+)`(?:\\s+`([^`]+)`)?").ToArray();
            if(mainline&&!string.IsNullOrWhiteSpace(monsterBody[(monsterRows.Length==0?0:monsterRows[^1].Index+monsterRows[^1].Length)..]))
                throw new InvalidDataException("Mainline monster placement has unsupported conditional syntax");
            foreach(Match row in monsterRows)
            {
                if(mainline&&row.Groups["npc"].Success&&!int.TryParse(row.Groups["npc"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out _))
                    throw new InvalidDataException("Map monster NPC reference exceeds native integer width");
                uint code=checked((uint)Number(row.Groups[1].Value));
                if(!knownMonster(code))throw new InvalidDataException("Dungeon actor code is not in the server monster index");
                long level=Number(row.Groups[3].Value)+(Number(row.Groups[2].Value)==0?0:basis);
                string tag=(mainline?row.Groups["rank"]:row.Groups[10]).Value.Trim('[',']');
                bool dummy=mainline?row.Groups["dummy"].Success||row.Groups["displaydummy"].Success:tag=="dummy";
                if(!mainline)
                {
                    if(dummy)
                    {
                        tag=row.Groups[11].Value.Trim('[',']');
                        if(tag is not ("normal" or "boss" or "champion" or "super champion"))
                            throw new InvalidDataException("Dummy monster lacks its native classification tail");
                    }
                    else if(row.Groups[11].Success)throw new InvalidDataException("Monster has an unsupported trailing classification");
                }
                byte type=tag switch {"boss"=>3,"champion"=>1,"super champion"=>2,_=>0};
                bool blocks=actors.Count>=teams.Length||teams[actors.Count]!=0;
                actors.Add(new(code,Width(level<=0?basis:level),type,blocks){Dummy=dummy});
            }
            var companions=mainline?MainlineCompanions(mapText,basis,actors,knownAic):SkyCompanions(id,maze,map,mapText,basis);
            if(actors.Count+companions.Length>byte.MaxValue||maze>byte.MaxValue)throw new InvalidDataException("Dungeon projection exceeds native width");
            int x=checked((int)group.Key.X),y=checked((int)group.Key.Y);
            if(x>=width||y>=height)throw new InvalidDataException("Room leaves the ordinary maze grid");
            int at=(y*width+x)*stride;char gate=grid[at];
            if(gate is <'A' or >'P'||stride==2&&grid[at+1]!=gate)throw new InvalidDataException("Unsupported ordinary maze gate shape");
            var aliases=specs.Where(row=>row.Kind=="layered"&&row.X==x&&row.Y==y).Select(row=>row.Map).ToImmutableHashSet();
            LocalDungeonRoom? cinematic=null;
            if(mainline&&id==100000197&&maze==0&&map==100000485&&x==2&&y==0)
            {
                if(!aliases.SetEquals([100000656])||actors.Count!=1||actors[0] is not {Code:109011083,Level:135,Type:0,Dummy:false})
                    throw new InvalidDataException("Wisdom story battle declaration changed");
                string layerText=readMap(100000656);
                if(!knownMonster(107002770)||!Regex.IsMatch(Block(layerText,"monster"),@"\A\s*107002770\s+1\s+0\s+-?\d+\s+-?\d+\s+-?\d+\s+1\s+1\s+`\[fixed\]`\s+`\[dummy\]`\s+`\[boss\]`\s*\z")
                    ||!string.IsNullOrWhiteSpace(Block(layerText,"ai character",optional:true)))
                    throw new InvalidDataException("Wisdom story layer terminal declaration changed");
                hash.AppendData(BitConverter.GetBytes(100000656U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100000656,[new(107002770,135,3){Dummy=true}],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100000656);
            }
            if(mainline&&id==239&&maze==2&&map==70168&&x==5&&y==0)
            {
                if(!aliases.SetEquals([70171])||actors.Count!=1
                    ||actors[0] is not {Code:70150,Type:3,Dummy:true,BlocksRoom:true,AiScriptIndex:null})
                    throw new InvalidDataException("Noire cinematic base actor declaration changed");
                string layerText=readMap(70171);
                if(Regex.Matches(layerText,@"(?m)^\[/?monster\]\s*$").Count!=2
                    ||!Regex.IsMatch(Block(layerText,"monster"),@"\A\s*70150\s+1\s+0\s+-?\d+\s+-?\d+\s+-?\d+\s+1\s+1\s+`\[fixed\]`\s+`\[boss\]`\s*\z"))
                    throw new InvalidDataException("Noire layer must contain its shared Direzie actor");
                var layerActors=ImmutableArray.CreateBuilder<LocalDungeonMonster>();
                var layerCompanions=MainlineCompanions(layerText,basis,layerActors,knownAic);
                if(layerActors.Count!=0||layerCompanions.Length!=1||layerCompanions[0].Code!=6517)
                    throw new InvalidDataException("Noire layer companion declaration changed");
                hash.AppendData(BitConverter.GetBytes(70171U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),70171,[actors[0] with {Dummy=false}],0)
                    {Companions=layerCompanions.Select(c=>c with {CreditsPlayerKills=false}).ToImmutableArray(),
                        PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
            }
            if(id==100000194&&maze==0&&map==100000355&&x==1&&y==0)
            {
                if(!aliases.SetEquals([100000442])||actors.Count!=1
                    ||actors[0] is not {Code:107009972,Level:100,Type:3,Dummy:true,BlocksRoom:true})
                    throw new InvalidDataException("Awakening layer terminal declaration changed");
                string layerText=readMap(100000442);
                if(Regex.Matches(layerText,@"(?m)^\[/?monster\]\s*$").Count!=2
                    ||!Regex.IsMatch(Block(layerText,"monster"),@"\A\s*107009972\s+1\s+0\s+-?\d+\s+-?\d+\s+-?\d+\s+1\s+1\s+`\[fixed\]`\s+`\[dummy\]`\s+`\[boss\]`\s*\z")
                    ||!string.IsNullOrWhiteSpace(Block(layerText,"ai character",optional:true)))
                    throw new InvalidDataException("Awakening layer must contain only the shared script terminal");
                hash.AppendData(BitConverter.GetBytes(100000442U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100000442,[actors[0]],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
            }
            // Matched White Night quest3204: CHANGE MAP enters53501 then returns
            // to the cached53480. Other layered combat/script rules remain unsupported.
            if(mainline&&id==24&&maze==2&&map==53480)
            {
                if(!aliases.SetEquals(new uint[]{53501}))throw new InvalidDataException("White Night cinematic layer declaration changed");
                string layerText=readMap(53501);
                hash.AppendData(BitConverter.GetBytes(53501U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                var layerActors=ImmutableArray.CreateBuilder<LocalDungeonMonster>();
                var layerCompanions=MainlineCompanions(layerText,basis,layerActors,knownAic);
                if(!string.IsNullOrWhiteSpace(Block(layerText,"monster",optional:true))||layerActors.Count!=0
                    ||!layerCompanions.Select(c=>c.Code).SequenceEqual(new uint[]{55423,2010}))
                    throw new InvalidDataException("White Night cinematic must contain only its two friendly APCs");
                cinematic=new(Width(x),Width(y),53501,[],0)
                    {Companions=layerCompanions.Select(c=>c with {CreditsPlayerKills=false}).ToImmutableArray(),
                        PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(53501); // Cinematic loading is not a combat clear fact.
            }
            if(specification.Kind=="boss"&&firstSpec.Map!=map)aliases=aliases.Add(firstSpec.Map);
            rooms.Add(new(Width(x),Width(y),map,actors.ToImmutable(),(byte)(gate-'A'))
                {MapAliases=aliases.Remove(map),PassiveObjectCodes=PassiveObjects(mapText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(mapText),
                    Companions=companions,CinematicLayer=cinematic});
        }
        var first=rooms.SingleOrDefault(r=>r.X==start[0]&&r.Y==start[1])??throw new InvalidDataException("Ordinary dungeon start map is missing");
        if(!rooms.Any(r=>r.X==boss[0]&&r.Y==boss[1]))throw new InvalidDataException("Ordinary dungeon boss room is missing");
        ushort entryFatigue=1,roomFatigue=1;
        if(Match(text,@"^\[use fatigue only start dungeon\]").Success)
        {
            long[] costs=Numbers(Block(text,"use fatigue only start dungeon"));
            if(costs.Length!=1||costs[0] is <0 or >ushort.MaxValue)
                throw new InvalidDataException("Entry-only dungeon fatigue cost is invalid");
            entryFatigue=(ushort)costs[0];roomFatigue=0;
        }
        var definition=new LocalDungeonDefinition(id,Width(Scalar(text,"minimum required level",1)),(byte)maze,Width(boss[0]),Width(boss[1]),first)
            {Rooms=rooms.ToImmutable(),ExperienceMultiplier=multiplier,ResourceHash=Convert.ToHexString(hash.GetHashAndReset()),QuestConnections=QuestConnections(selected),
                BasisLevel=Width(basis),Difficulty=Width(Scalar(text,"designate dungeon difficulty",0)),SelectableDifficulties=selectableDifficulties,
                StoryExperience=ParseStoryExperience(text,QuestConnections(selected)),
                NamedMonsterCodes=ParseNamedMonsters(text,knownMonster),
                DisableDrops=Match(text,@"^\[disable drop item\]").Success,
                DisableClearReward=Match(text,@"^\[disable clear reward\]").Success,
                DisableExperience=Match(text,@"^\[no experience monster and result\]").Success,
                HellDungeon=HellDungeonFlag(text),
                TowerOfGrief=Match(text,@"(?im)^\[(?:tower of grief|towerofgrief)\]").Success
                    ||text.Contains("tower of grief",StringComparison.OrdinalIgnoreCase),
                EntryFatigueCost=entryFatigue,RoomFatigueCost=roomFatigue,
                DifficultyDropItems=DifficultyDropItems(text)};
        LocalDungeonNavigation.OrderedRooms(definition);return definition;
    }
    private static bool HellDungeonFlag(string text)
    {
        // Native 0580E50D..0580E529 reads I32, compares with zero and writes
        // the original dungeon resource at +594. It is a global resource
        // field even when declared between maze sections; later values win.
        bool enabled=false;
        foreach(var declaration in Matches(text,@"^\[hell dungeon\]\s*(.*?)(?=^\[|\z)"))
        {
            if(!int.TryParse(declaration.Groups[1].Value.Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int value))
                throw new InvalidDataException("Dungeon hell capability requires one native integer");
            enabled=value!=0;
        }
        return enabled;
    }
    private static ImmutableArray<ImmutableArray<uint>> DifficultyDropItems(string text)
    {
        string body=Block(text,"difficulty dropitem list",optional:true);
        if(string.IsNullOrWhiteSpace(body))return [];
        long[] enabled=Numbers(Section(text,"difficulty level",optional:true));
        // These two fixed-difficulty PVF families carry an item-info row but
        // omit the generic five-slot difficulty-level declaration. Preserve
        // that native slot selection without inventing a probability rule.
        if(enabled.Length==0&&Match(text,@"^\[storm lane dungeon\]").Success&&Scalar(text,"designate dungeon difficulty",-1)==4)
            enabled=[0,0,0,0,1];
        if(enabled.Length==0&&Match(text,@"^\[curse of bloodyfruit dungeon\]").Success&&Scalar(text,"designate dungeon difficulty",-1)==2)
            enabled=[0,0,1,0,0];
        if(enabled.Length!=5||enabled.Any(value=>value is not (0 or 1)))
            throw new InvalidDataException("Dungeon difficulty drop list requires five native difficulty flags");
        var rows=LocalGameplayResourceText.Blocks(body,"item info");
        int expected=enabled.Count(value=>value==1);
        if(rows.Length!=expected||rows.Length>5)
            throw new InvalidDataException("Dungeon difficulty drop list rows do not match enabled difficulties");
        var result=Enumerable.Range(0,5).Select(_=>ImmutableArray<uint>.Empty).ToArray();
        int rowIndex=0;
        for(int difficulty=0;difficulty<enabled.Length;difficulty++)
        {
            if(enabled[difficulty]==0)continue;
            var values=LocalGameplayResourceText.Integers(rows[rowIndex++]);
            if(values.IsEmpty||values.Length>256||values.Any(value=>value<=0))
                throw new InvalidDataException("Dungeon difficulty drop list contains an invalid item row");
            var items=values.Select(value=>checked((uint)value)).ToImmutableArray();
            if(items.Distinct().Count()!=items.Length)
                throw new InvalidDataException("Dungeon difficulty drop list repeats an item");
            result[difficulty]=items;
        }
        return result.ToImmutableArray();
    }
    internal static LocalDungeonStoryExperience? ParseStoryExperience(string text,ImmutableHashSet<ushort> connections)
    {
        string story=Block(text,"story mode",optional:true);
        if(story.Length==0||connections.IsEmpty)return null;
        long[] quests=Numbers(Block(story,"quest list",optional:true));
        if(!quests.Any(id=>id is >0 and <30000&&connections.Contains((ushort)id)))return null;
        long size=Scalar(story,"difficulty size",0);
        long[] rates=LocalGameplayResourceText.Integers(Section(story,"increase exp rate")).Select(n=>(long)n).ToArray();
        if(size is <1 or >5||rates.Length<size||rates.Length>size+1||rates.Any(n=>n is <0 or >100000))
            throw new InvalidDataException("Invalid story experience difficulty/rate table");
        return new(rates.Take((int)size).Select(n=>(uint)n).ToImmutableArray());
    }
    internal static ImmutableArray<uint>? ParseNamedMonsters(string text,Func<uint,bool> knownMonster)
    {
        var ids=LocalGameplayResourceText.Integers(Section(text,"named monster",optional:true));
        if(ids.Length==0)return null;
        if(ids.Length>256||ids.Any(n=>n<=0||!knownMonster((uint)n))||ids.Distinct().Count()!=ids.Length)
            throw new InvalidDataException("Invalid named monster declaration");
        return ids.Select(n=>(uint)n).Order().ToImmutableArray();
    }
    private static byte Width(long value)=>value is >=0 and <=byte.MaxValue?(byte)value:throw new InvalidDataException("Dungeon value exceeds native U8");
    private static ImmutableArray<LocalDungeonCompanion> MainlineCompanions(string text,int basis,
        ImmutableArray<LocalDungeonMonster>.Builder actors,Func<uint,bool>? knownAic)
    {
        if(!Match(text,@"^\[ai character\]").Success)return [];
        var blocks=Matches(text,@"^\[ai character\]\s*(.*?)^\[/ai character\]").ToArray();
        if(blocks.Length!=1||Matches(text,@"^\[ai character\]").Count()!=1||Matches(text,@"^\[/ai character\]").Count()!=1)
            throw new InvalidDataException("Mainline AIC requires one complete placement block");
        var body=blocks[0].Groups[1].Value;
        if(string.IsNullOrWhiteSpace(body))return [];
        var rows=Matches(body,@"\G\s*(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+`\[(character|monster)\]`\s+`\[(normal|boss)\]`\s+(-?\d+)\s+(-?\d+)\s*").ToArray();
        if(rows.Length is 0 or >64||rows[^1].Index+rows[^1].Length!=body.Length)
            throw new InvalidDataException("Mainline AIC has unsupported placement semantics");
        if(basis is <1 or >255)throw new InvalidDataException("Mainline AIC level is invalid");
        var companions=ImmutableArray.CreateBuilder<LocalDungeonCompanion>();
        for(int index=0;index<rows.Length;index++)
        {
            var row=rows[index];
            if(!uint.TryParse(row.Groups[1].Value,out uint code)||code==0||knownAic?.Invoke(code)!=true
                ||Enumerable.Range(2,3).Any(group=>!int.TryParse(row.Groups[group].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))
                ||Enumerable.Range(7,2).Any(group=>!byte.TryParse(row.Groups[group].Value,NumberStyles.None,CultureInfo.InvariantCulture,out _)))
                throw new InvalidDataException("Mainline AIC identity, coordinates or native byte fields are invalid");
            // Native map parser stores team separately from category. The two trailing
            // bytes remain map-owned: creation reads this original 128-byte AIC row.
            bool enemy=row.Groups[5].Value=="monster",boss=row.Groups[6].Value=="boss";
            if(enemy)actors.Add(new(code,(byte)basis,boss?(byte)3:(byte)0){AiScriptIndex=(byte)index});
            else if(boss)throw new InvalidDataException("Friendly boss AIC semantics are not supported");
            else companions.Add(new(code,(byte)basis,5,(byte)index){CreditsPlayerKills=true});
        }
        return companions.ToImmutable();
    }
    private static long Number(string value)=>long.Parse(value,CultureInfo.InvariantCulture);
    private static long[] Numbers(string value)=>Matches(value,@"-?\d+").Select(m=>Number(m.Value)).ToArray();
    private static long Scalar(string value,string tag,long fallback)
    {var m=Match(value,@"^\["+Regex.Escape(tag)+@"\]\s*(-?\d+)");return m.Success?Number(m.Groups[1].Value):fallback;}
    private static decimal DecimalScalar(string value,string tag,decimal fallback)
    {var m=Match(value,@"^\["+Regex.Escape(tag)+@"\]\s*(-?\d+(?:\.\d+)?)");return m.Success?decimal.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture):fallback;}
    private static ImmutableArray<LocalDungeonCompanion> SkyCompanions(uint dungeon,int maze,uint map,string text,int basis)
    {
        ImmutableArray<uint> codes=(dungeon,maze,map) switch
        {
            (11,2,57879) or (11,3,57894)=>[65006],(12,4,57911)=>[55417],
            (13,2,57912) or (13,2,57918)=>[2012],(13,3,57926)=>[6114,2012],_=>[]
        };
        if(codes.IsEmpty)return [];
        RequireSkyCompanions(text,codes);
        if(basis is <1 or >byte.MaxValue)throw new InvalidDataException("Sky companion basis level exceeds its positive native width");
        // LocalDungeonBasisLevel/v1: this server generates the appearance level
        // from the frozen dungeon basis. This is not the native APC level algorithm.
        return codes.Select((code,index)=>new LocalDungeonCompanion(code,(byte)basis,5,checked((byte)index))).ToImmutableArray();
    }
    private static void RequireSkyCompanions(string map,ImmutableArray<uint> codes)
    {
        var blocks=Matches(map,@"^\[ai character\]\s*(.*?)^\[/ai character\]").ToArray();
        if(blocks.Length!=1||Matches(map,@"^\[ai character\]").Count()!=1||Matches(map,@"^\[/ai character\]").Count()!=1)
            throw new InvalidDataException("Sky companion requires one complete explicit AIC placement block");
        string body=blocks[0].Groups[1].Value;
        var rows=Matches(body,@"\G\s*(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+`\[character\]`\s+`\[normal\]`\s+0\s+0\s*").ToArray();
        if(rows.Length!=codes.Length||rows[^1].Index+rows[^1].Length!=body.Length
            ||rows.Where((row,index)=>row.Groups[1].Value!=codes[index].ToString(CultureInfo.InvariantCulture)
                ||Enumerable.Range(2,3).Any(group=>!int.TryParse(row.Groups[group].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))).Any())
            throw new InvalidDataException("Sky AIC rows must match the confirmed unconditional normal templates and script order");
    }
    private static ImmutableHashSet<ushort> QuestConnections(string maze)
    {
        string section=Section(maze,"quest connection",optional:true);
        if(string.IsNullOrWhiteSpace(section))return ImmutableHashSet<ushort>.Empty;
        long[] values=Numbers(section);
        if(values.Length<3||values[0]!=0||(values.Length-1)%2!=0
            ||values.Skip(1).Chunk(2).Any(row=>row[0] is <=0 or >=30000||row[1]!=-1))
            throw new InvalidDataException("Unsupported quest-maze connection qualification");
        return values.Skip(1).Chunk(2).Select(row=>(ushort)row[0]).ToImmutableHashSet();
    }
    private static ImmutableArray<uint> PassiveObjects(string map,bool allowZero=false)
    {
        bool declared=Match(map,@"^\[passive object\]").Success;
        string[] tokens=Block(map,"passive object",optional:!declared).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length%4!=0||tokens.Length>4*1024)
            throw new InvalidDataException("Passive objects require complete bounded code/x/y/z rows");
        var codes=ImmutableArray.CreateBuilder<uint>(tokens.Length/4);
        for(int at=0;at<tokens.Length;at+=4)
        {
            if(!uint.TryParse(tokens[at],NumberStyles.None,CultureInfo.InvariantCulture,out uint code)||code==0&&!allowZero
                ||!int.TryParse(tokens[at+1],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _)
                ||!int.TryParse(tokens[at+2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _)
                ||!int.TryParse(tokens[at+3],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))
                throw new InvalidDataException("Passive object identity or coordinate exceeds its integer range");
            // Multiple decorations can share a template code. Retain each
            // declaration in order so event owners can reject ambiguous targets.
            codes.Add(code);
        }
        return codes.MoveToImmutable();
    }
    private static ImmutableHashSet<uint> UnconditionalNpcs(string map)
    {
        var blocks=Regex.Matches(map,@"^\[NPC\]\s*(.*?)^\[/NPC\]",RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(blocks.Count!=1)return ImmutableHashSet<uint>.Empty;
        string block=blocks[0].Groups[1].Value;
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+`\[(?:left|right)\]`\s+-?\d+\s+-?\d+\s+-?\d+",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        // A conditional/unknown placement is not permission to interact with a shop.
        if(!string.IsNullOrWhiteSpace(block[consumed..]))return ImmutableHashSet<uint>.Empty;
        return rows.Cast<Match>().Select(row=>uint.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture)).ToImmutableHashSet();
    }
    private static string Section(string text,string tag,bool optional=false)
    {var m=Match(text,@"^\["+Regex.Escape(tag)+@"\]\s*(.*?)(?=^\[|\z)");return m.Success?m.Groups[1].Value:optional?"":throw new InvalidDataException("Maze section missing: "+tag);}
    private static string Block(string text,string tag,bool optional=false)
    {var m=Match(text,@"^\["+Regex.Escape(tag)+@"\]\s*(.*?)^\[/"+Regex.Escape(tag)+@"\]");return m.Success?m.Groups[1].Value:optional?"":throw new InvalidDataException("Dungeon resource block is missing: "+tag);}
    private static Match Match(string text,string expression)=>Regex.Match(text,expression,
        RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    private static IEnumerable<Match> Matches(string text,string expression)=>Regex.Matches(text,expression,
        RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)).Cast<Match>();
}
