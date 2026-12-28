using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Gran selector permissions remain ordinary worldmap rows. A supported
/// quest maze requires an accepted server-qualified quest in the same dungeon.</summary>
public sealed partial class LocalDungeonCatalog(PvfResourceProvider resources,ILocalQuestCatalog? quests=null,
    ILocalWisdomEquipmentCatalog? wisdomEquipment=null,LocalPvfItemTemplates? itemTemplates=null,ILocalTutorialCatalog? tutorials=null,LocalTownRoutes? towns=null) : ILocalDungeonCatalog
{
    private const int Budget=1024*1024;
    private const int TrainingGate=102;
    public LocalDungeonDefinition? OzmaGuideEntrance=>OzmaGuideDungeon(LocalOzmaGuide.Entrance);
    public LocalDungeonDefinition? OzmaGuideDungeon(uint id)=>Current().Ozma.GetValueOrDefault(id);
    public LocalDungeonDefinition? OzmaNormalDungeon(uint id)=>Current().NormalOzma.GetValueOrDefault(id);
    private readonly object _gate=new();
    private sealed record SkyBranch(LocalQuestDefinition Quest,LocalDungeonDefinition Dungeon);
    private sealed record Snapshot(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>> Gran,
        ImmutableDictionary<ushort,SkyBranch> Sky)
    {
        public ImmutableDictionary<uint,LocalDungeonDefinition> PassOrdinary {get;init;}=ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
        public LocalMainlineDungeonCatalog? Mainline {get;init;}
        public EntranceDirectory Entrances {get;init;}=EntranceDirectory.Empty;
        public ImmutableArray<AdvancementBranch> Advancement {get;init;}=[];
        public ImmutableArray<FarmingBranch> Farming {get;init;}=[];
        public ImmutableDictionary<uint,LocalDungeonDefinition> LegacyRaids {get;init;}=ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
        public ImmutableDictionary<int,LocalLegacyRoute> OrdinaryRoutes {get;init;}=ImmutableDictionary<int,LocalLegacyRoute>.Empty;
        public ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>> Counted {get;init;}=ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty;
        public ImmutableDictionary<uint,LocalDungeonDefinition> Training {get;init;}=ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
        public ImmutableArray<LocalDungeonDefinition> Wisdom {get;init;}=[];
        public ImmutableArray<(uint Weight,LocalDungeonDefinition Dungeon)> Watcher {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> StormLane {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> Hope {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> Ruby {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> Abaddon {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> ValleyTower {get;init;}=[];
        public ImmutableArray<LocalValleyTowerEntry> ValleyDirectory {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> SpiritHeaven {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> Grief {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> Grave {get;init;}=[];
        public ImmutableDictionary<uint,LocalDungeonDefinition> Ozma {get;init;}=ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
        public ImmutableDictionary<uint,SirocoMaze> Siroco {get;init;}=ImmutableDictionary<uint,SirocoMaze>.Empty;
        public ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>> ClassicRaids {get;init;}=ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty;
        public ImmutableDictionary<uint,LocalDungeonDefinition> NormalOzma {get;init;}=ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
    }
    private sealed record PreparedRuby([property:JsonConverter(typeof(RubyDefinitionsConverter))] ImmutableArray<LocalDungeonDefinition> Values);
    private sealed class RubyDefinitionsConverter : JsonConverter<ImmutableArray<LocalDungeonDefinition>>
    {
        private static readonly JsonSerializerOptions Options=new(){IncludeFields=true,MaxDepth=128};
        private sealed record Row(LocalDungeonDefinition Definition,ImmutableArray<int> Rooms,int Start);
        private sealed record Table(ImmutableArray<LocalDungeonRoom> Rooms,ImmutableArray<Row> Definitions);
        public RubyDefinitionsConverter(){ }
        public override ImmutableArray<LocalDungeonDefinition> Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
        {
            var table=JsonSerializer.Deserialize<Table>(ref reader,Options)??throw new JsonException("Missing Ruby room table");
            return table.Definitions.Select(row=>
            {
                if(row.Rooms.IsDefaultOrEmpty||row.Start<0||row.Start>=row.Rooms.Length
                    ||row.Rooms.Any(index=>index<0||index>=table.Rooms.Length))throw new JsonException("Invalid Ruby room reference");
                var rooms=row.Rooms.Select(index=>table.Rooms[index]).ToImmutableArray();
                return row.Definition with {Rooms=rooms,Start=rooms[row.Start]};
            }).ToImmutableArray();
        }
        public override void Write(Utf8JsonWriter writer,ImmutableArray<LocalDungeonDefinition> value,JsonSerializerOptions options)
        {
            // The 600 floor variants share a few hundred immutable room definitions.
            // Only the cold writer compares complete serialized room contents; no
            // hash-only deduplication or player/run state enters this table.
            var lookup=new Dictionary<string,int>(StringComparer.Ordinal);
            var rooms=ImmutableArray.CreateBuilder<LocalDungeonRoom>();
            var rows=ImmutableArray.CreateBuilder<Row>();
            foreach(var definition in value)
            {
                var indices=ImmutableArray.CreateBuilder<int>();int start=-1;
                foreach(var room in definition.Rooms)
                {
                    string key=JsonSerializer.Serialize(room,Options);
                    if(!lookup.TryGetValue(key,out int index)){index=rooms.Count;lookup.Add(key,index);rooms.Add(room);}
                    if(room.X==definition.Start.X&&room.Y==definition.Start.Y)start=indices.Count;
                    indices.Add(index);
                }
                if(start<0)throw new JsonException("Ruby start room is absent");
                rows.Add(new(definition with {Rooms=[],Start=null!},indices.ToImmutable(),start));
            }
            JsonSerializer.Serialize(writer,new Table(rooms.ToImmutable(),rows.ToImmutable()),Options);
        }
    }
    private Snapshot? _snapshot;
    public LocalRubyResources? RubyResources=>Current().Ruby.FirstOrDefault()?.RubyResources;
    internal sealed record SelectorRow(uint Dungeon,int Quest,bool InProgress);
    public ImmutableArray<LocalDungeonDefinition> PreparedDefinitions()=>Definitions(Current());
    private static ImmutableArray<LocalDungeonDefinition> Definitions(Snapshot snapshot)
    {
        return snapshot.Gran.Values.SelectMany(rows=>rows).Concat(snapshot.Sky.Values.Select(row=>row.Dungeon))
            .Concat(snapshot.PassOrdinary.Values).Concat(snapshot.Advancement.Select(row=>row.Dungeon)).Concat(snapshot.Mainline?.Definitions??[])
            .Concat(snapshot.Farming.Select(row=>row.Dungeon)).Concat(snapshot.Training.Values).Concat(snapshot.LegacyRaids.Values)
            .Concat(snapshot.Counted.Values.SelectMany(rows=>rows))
            .Concat(snapshot.Wisdom).Concat(snapshot.Watcher.Select(row=>row.Dungeon)).Concat(snapshot.StormLane).Concat(snapshot.Hope).Concat(snapshot.Ruby).Concat(snapshot.Abaddon).Concat(snapshot.ValleyTower)
            .Concat(snapshot.SpiritHeaven).Concat(snapshot.Grief).Concat(snapshot.Grave).Concat(snapshot.Entrances.Definitions).ToImmutableArray();
    }
    public ImmutableArray<LocalDungeonResourceIssue> UnavailableMainlineMazes=>Current().Mainline?.Issues??[];
    public ImmutableArray<LocalValleyTowerEntry> ValleyTowerDirectory=>Current().ValleyDirectory;
    public ImmutableArray<uint> Available(int gate,byte level)=>gate==TrainingGate
        ?Current().Training.Values.Where(d=>level>=d.MinimumLevel).OrderBy(d=>d.Id).Select(d=>d.Id).ToImmutableArray()
        :gate==2
        ?Current().Gran.Values.Select(rows=>rows.Single(d=>d.QuestConnections.IsEmpty)).Where(d=>level>=d.MinimumLevel)
            .OrderBy(d=>d.Id).Select(d=>d.Id).ToImmutableArray():[];
    public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==TrainingGate
        ?Current().Training.TryGetValue(id,out var training)&&level>=training.MinimumLevel?training:null
        :gate==LocalValleyTowerRules.Gate
        ?Current().ValleyTower.SingleOrDefault(row=>row.Id==id) is {} tower&&level>=tower.MinimumLevel?tower:null
        :gate==2
        &&Current().Gran.TryGetValue(id,out var rows)&&rows.Single(d=>d.QuestConnections.IsEmpty) is {} value&&level>=value.MinimumLevel?value:null;
    public LocalDungeonDefinition? GraveFloor(int floor)=>Current().Grave.FirstOrDefault(row=>row.GraveFloor==floor);
    public byte? MinimumEntryLevel(int gate,uint id,LocalCharacter character)
    {
        if(gate is >=320 and <=322)return BladeSelectors(gate,character).Contains(id)?(byte)17:null;
        var snapshot=Current();
        if(gate==LocalDarkDimension.Gate&&LocalDarkDimension.Supported(id))return 100;
        if(gate==LocalEmpireArenaRules.Gate&&LocalEmpireArenaRules.Supported(id))return 90;
        if(gate==LocalOperationHope.Gate&&LocalOperationHope.Supported(id)&&!snapshot.Hope.IsEmpty)
            return LocalOperationHope.MinimumLevel;
        if(gate==185 && snapshot.PassOrdinary.TryGetValue(id,out var pass))
            return character.Gameplay.Initialized && character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3167)!=0
                ?pass.MinimumLevel:null;
        if(snapshot.Entrances.Find(gate,id) is {} discovered)
            return discovered.Allowed(character)?discovered.MinimumLevel:null;
        if(snapshot.Counted.TryGetValue(id,out var counted)&&CountedAllowed(gate,id,character))return counted[0].MinimumLevel;
        if(snapshot.Mainline?.Contains(gate,id)==true)return snapshot.Mainline.MinimumEntryLevel(gate,id,character);
        if(snapshot.LegacyRaids.TryGetValue(id,out var raid)&&LegacyRaidGate(id)==gate)return raid.MinimumLevel;
        if(gate==LocalGriefRules.Gate&&LocalGriefRules.Supported(id))return (byte)LocalGriefRules.MinimumLevel;
        if(gate==LocalGraveRules.Gate&&LocalGraveRules.Supported(id))return (byte)LocalGraveRules.MinimumLevel;
        if(gate==LocalValleyTowerRules.Gate&&LocalValleyTowerRules.Altar(id))return LocalValleyTowerRules.MinimumLevel(id);
        // Gran/training ordinary definitions have no separate quest unlock here.
        return Get(gate,id,100)?.MinimumLevel;
    }
    public ImmutableArray<uint> AvailableForCharacter(int gate,LocalCharacter character)
    {
        if(gate is >=320 and <=322)return BladeSelectors(gate,character);
        if(gate==LocalDarkDimension.Gate)return LocalDarkDimension.Allowed(character)?LocalDarkDimension.Dungeons:[];
        if(gate==LocalEmpireArenaRules.Gate)return LocalEmpireArenaRules.Allowed(character)?[320u,336u]:[];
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
        if(snapshot.Entrances.Gates.TryGetValue(gate,out var discovered))
            ids.AddRange(discovered.Values.Where(row=>row.Allowed(character)&&character.Level>=row.MinimumLevel).Select(row=>row.Id));
        ids.AddRange(snapshot.Farming.Where(row=>row.Gate==gate&&FarmingAllowed(row,character)).Select(row=>row.Dungeon.Id));
        ids.AddRange(snapshot.Counted.Keys.Where(id=>CountedAllowed(gate,id,character)));
        if(character.Gameplay.Initialized&&OrdinaryGate(gate,character))
            ids.AddRange(snapshot.LegacyRaids.Values.Where(row=>LegacyRaidGate(row.Id)==gate&&character.Level>=row.MinimumLevel).Select(row=>row.Id));
        if(gate==LocalWisdomRules.Gate&&!snapshot.Wisdom.IsEmpty&&WisdomAllowed(character))ids.Add(LocalWisdomRules.Dungeon);
        if(gate==LocalWisdomRules.Gate&&!snapshot.Watcher.IsEmpty&&WatcherAllowed(character))ids.Add(LocalWisdomRules.Watcher);
        if(gate==LocalStormLaneRules.Gate&&LocalStormLaneRules.Allowed(character))ids.AddRange(snapshot.StormLane.Select(row=>row.Id));
        if(gate==LocalOperationHope.Gate&&!snapshot.Hope.IsEmpty&&LocalOperationHope.Allowed(character))ids.Add(LocalOperationHope.Dungeon);
        if(gate==LocalRubyCurse.Gate&&LocalRubyCurse.Allowed(character))ids.AddRange(snapshot.Ruby.Select(row=>row.Id));
        if(gate==LocalAbaddonRules.Gate)ids.AddRange(snapshot.Abaddon.Where(row=>LocalAbaddonRules.Allowed(character,row.Id)).Select(row=>row.Id));
        if(gate==LocalValleyTowerRules.Gate)ids.AddRange(snapshot.ValleyTower.Where(row=>LocalValleyTowerRules.Allowed(character,row.Id)
            &&character.Level>=row.MinimumLevel).Select(row=>row.Id)
            .Concat(snapshot.ValleyDirectory.Where(row=>LocalValleyTowerRules.Altar(row.Id)&&LocalValleyTowerRules.Allowed(character,row.Id)).Select(row=>row.Id)));
        if(gate==LocalSpiritHeavenRules.Gate)ids.AddRange(snapshot.SpiritHeaven
            .Where(row=>character.Level>=row.MinimumLevel&&LocalSpiritHeavenRules.Allowed(character)).Select(row=>row.Id));
        if(gate==LocalGriefRules.Gate&&!snapshot.Grief.IsEmpty&&LocalGriefRules.Allowed(character,LocalGriefRules.FirstDungeon))ids.Add(LocalGriefRules.FirstDungeon);
        if(gate==LocalGraveRules.Gate&&!snapshot.Grave.IsEmpty&&LocalGraveRules.Allowed(character))ids.Add(LocalGraveRules.Dungeon);
        return ids.Distinct().Order().ToImmutableArray();
    }
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests)
        =>GetForCharacter(gate,id,character,questHint,eligibleQuests,0);
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty)
        =>GetForCharacter(gate,id,character,questHint,eligibleQuests,difficulty,0);
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed)
        =>GetForCharacter(gate,id,character,questHint,eligibleQuests,difficulty,seed,0);
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed,ushort challengeStage)
        =>GetForCharacter(gate,id,character,questHint,eligibleQuests,difficulty,seed,challengeStage,false);
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed,ushort challengeStage,bool doubleEpic)
        =>GetForCharacter(gate,id,character,questHint,eligibleQuests,difficulty,seed,challengeStage,doubleEpic,default(LocalWisdomBuff));
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed,ushort challengeStage,bool doubleEpic,LocalWisdomBuff buff)
    {
        if(gate is >=320 and <=322)return challengeStage==0&&BladeSelectors(gate,character).Contains(id)
            ?BladeArea(id).SelectDifficulty(difficulty):null;
        if(gate==LocalDarkDimension.Gate)return challengeStage==0&&LocalDarkDimension.Allowed(character)?DarkDungeon(id,difficulty,seed):null;
        if(gate==LocalEmpireArenaRules.Gate)
            return challengeStage==0&&LocalEmpireArenaRules.Allowed(character)?EmpireArenaDungeon(id,difficulty,seed):null;
        if(gate==TrainingGate)
            return id==5000&&difficulty==0&&challengeStage==0?Get(gate,id,character.Level):null;
        if(gate==LocalTutorialRules.Gate)return difficulty==0&&challengeStage==0&&LocalTutorialRules.Match(character,tutorials) is {} opening&&opening.Dungeon.Id==id?opening.Dungeon:null;
        if(id==LocalValleyTowerRules.Dazzlement)
        {
            var tower=Current().ValleyTower.SingleOrDefault(row=>row.Id==id);
            return gate==LocalValleyTowerRules.Gate&&tower is not null&&LocalValleyTowerRules.Allowed(character,id)
                &&character.Level>=tower.MinimumLevel&&difficulty==0&&challengeStage==0?tower:null;
        }
        if(LocalAbaddonRules.Supported(id))
        {
            var prison=Current().Abaddon.SingleOrDefault(row=>row.Id==id);
            return gate==LocalAbaddonRules.Gate&&LocalAbaddonRules.Allowed(character,id)
                &&prison?.SelectableDifficulties.Contains(difficulty)==true?prison with {Difficulty=difficulty}:null;
        }
        if(LocalSpiritHeavenRules.Supported(id))
        {
            var tower=Current().SpiritHeaven.SingleOrDefault(row=>row.Id==id);
            if(gate!=LocalSpiritHeavenRules.Gate||character.Level<tower?.MinimumLevel||tower is null
                ||!LocalSpiritHeavenRules.Allowed(character)||!tower.SelectableDifficulties.Contains(difficulty))return null;
            return LocalSpiritHeavenRules.Bind(tower with {Difficulty=difficulty},seed);
        }
        if(LocalGriefRules.Supported(id))
        {
            var floor=Current().Grief.SingleOrDefault(row=>row.Id==id);
            return gate==LocalGriefRules.Gate&&LocalGriefRules.Allowed(character,id)&&difficulty==0&&floor is not null
                ?floor:null;
        }
        if(LocalGraveRules.Supported(id))
        {
            var floor=Current().Grave.FirstOrDefault(row=>row.GraveFloor==1);
            return gate==LocalGraveRules.Gate&&LocalGraveRules.Allowed(character)
                &&difficulty==LocalGraveRules.Difficulty&&challengeStage==0&&floor is not null?floor:null;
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
        if(LocalOperationHope.Supported(id))
            return gate==LocalOperationHope.Gate&&difficulty==LocalOperationHope.Difficulty&&challengeStage==0&&questHint==0
                &&LocalOperationHope.Allowed(character)&&Current().Hope is {Length:5} hope
                ?hope[hope[0].Hope!.MazeIndex(seed)]:null;
        if(id==LocalWisdomRules.Watcher&&gate==LocalWisdomRules.Gate)
            return difficulty==0&&challengeStage==0&&wisdomEquipment is not null&&WatcherAllowed(character)&&!Current().Watcher.IsEmpty
                ?SelectWatcher(Current().Watcher,seed) with {WisdomReward=wisdomEquipment.PlanWatcher(seed,buff,LocalPlayPolicy.Current.Epic,
                    LocalPlayPolicy.Current.Mythic,LocalHotUpdateOverrides.EpicMultiplier(character.Id))}:null;
        if(id==LocalWisdomRules.Dungeon&&gate==LocalWisdomRules.Gate)
        {
            if(!WisdomAllowed(character)||challengeStage!=0||difficulty>1||Current().Wisdom.IsEmpty||wisdomEquipment is null)return null;
            var reward=wisdomEquipment.Plan(seed,doubleEpic,buff,LocalPlayPolicy.Current.Epic,LocalPlayPolicy.Current.Mythic,
                LocalHotUpdateOverrides.EpicMultiplier(character.Id),LocalHotUpdateOverrides.WisdomRatesFor(character.Id));LocalWisdomRules.Validate(reward);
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
        if(Current().Counted.TryGetValue(id,out var pool))
        {
            if(questHint!=0||!CountedAllowed(gate,id,character))return null;
            var selected=pool[(int)(seed%pool.Length)].SelectDifficulty(difficulty);
            return gate!=37||selected is null?selected:GuildOf?.Invoke(character.Id) is >0 and var guild
                ?selected with {GuildOwner=guild}:null;
        }
        if(Current().Entrances.Find(gate,id) is {} discovered)
            return questHint==0&&discovered.Allowed(character)&&character.Level>=discovered.MinimumLevel
                ?SelectDiscoveredVariant(discovered.Variants,seed).SelectDifficulty(difficulty):null;
        if(Current().LegacyRaids.TryGetValue(id,out var raid))
            return gate==LegacyRaidGate(id)&&character.Gameplay.Initialized&&OrdinaryGate(gate,character)&&character.Level>=raid.MinimumLevel
                &&questHint==0&&difficulty==raid.Difficulty?raid:null;
        var advancement=Current().Advancement.Where(row=>row.Gate==gate&&row.Dungeon.Id==id).ToArray();
        if(advancement.Length!=0)
        {
            if(eligibleQuests.IsDefault||questHint!=0&&(questHint>ushort.MaxValue||!eligibleQuests.Contains((ushort)questHint)))
                throw new InvalidDataException("Advancement maze hint is not a current server-qualified quest");
            return advancement.Where(row=>(questHint==0||questHint==row.Quest.Id)&&eligibleQuests.Contains(row.Quest.Id)&&QualifiedAdvancement(row,character))
                .OrderByDescending(row=>questHint==row.Quest.Id).ThenBy(row=>row.Quest.Id).Select(row=>row.Dungeon).FirstOrDefault();
        }
        if(Current().Mainline is {} mainline&&mainline.Contains(gate,id))return mainline.Get(gate,id,character,questHint,eligibleQuests,difficulty,seed);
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
        var candidates=(questHint==0?eligibleQuests:eligibleQuests.Prepend((ushort)questHint)).Distinct();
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
            var objectTypes=new LocalMonsterObjectTypes(resources,monsters.Entries);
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
                    if(connections.IsEmpty&&ordinaryAdded)continue;
                    var parsed=ParseDefinition(id,text,map=>maps.Entries.TryGetValue(map,out var mapPath)
                        ?resources.ReadText(mapPath,Budget):throw new InvalidDataException("Dungeon room resource is missing"),
                        code=>monsters.Entries.ContainsKey(code),maze,objectTypes:objectTypes.Lookup)!;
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
            var legacyRaids=quests is null?ImmutableDictionary<uint,LocalDungeonDefinition>.Empty:
                BuildLegacyRaids(worlds,dungeons,maps,monsters,resources.ReadIndex("aicharacter",Budget),objectTypes);
            var counted=quests is null?ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty:
                BuildCounted(worlds,dungeons,maps,monsters,resources.ReadIndex("aicharacter",Budget),objectTypes);
            var legacy=result.Keys.Concat(sky.Values.Select(row=>row.Dungeon.Id)).Concat(ordinary.Keys).Concat(legacyRaids.Keys)
                .Concat(counted.Keys).Concat(counted.Values.SelectMany(rows=>rows.Select(row=>row.Id)))
                .Concat(advancement.Select(row=>row.Dungeon.Id)).Concat(FarmingIds).Concat(training.Keys)
                .Concat(LocalStormLaneRules.NormalIds).Concat(Enumerable.Range(100000139,12).Select(id=>(uint)id))
                .Append(LocalOperationHope.Dungeon)
                .Concat(LocalRubyCurse.Ids).Concat(Enumerable.Range(100000640,11).Select(id=>(uint)id))
                .Concat(LocalAbaddonRules.Ids)
                .Concat(new uint[]{LocalSpiritHeavenRules.Dungeon})
                .Concat(Enumerable.Range((int)LocalGriefRules.FirstDungeon,LocalGriefRules.TopFloor).Select(id=>(uint)id))
                .Concat(new uint[]{LocalGraveRules.Dungeon})
                .Concat(new uint[]{7123,5100,100000194,100000325,291100433,291100434,100000006,100000156,123,124,LocalWisdomRules.Dungeon,LocalWisdomRules.Watcher}).ToHashSet();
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
            legacyRaids=legacyRaids.ToImmutableDictionary(row=>row.Key,row=>cinematics.Bind(row.Value));
            foreach(uint id in training.Keys.ToArray())training[id]=cinematics.Bind(training[id]);
            var wisdom=wisdomEquipment is null?ImmutableArray<LocalDungeonDefinition>.Empty:
                BuildWisdom(resources.ReadText(worlds.Entries[LocalWisdomRules.Gate],Budget),resources.ReadText(dungeons.Entries[LocalWisdomRules.Dungeon],Budget),
                    resources.ReadText("etc/hellparty.etc",Budget),
                    map=>resources.ReadDungeonMapText(maps.Entries[map],Budget),code=>monsters.Entries.ContainsKey(code),wisdomEquipment.Hash,
                    resources.ReadText("etc/freepassitem.etc",Budget),resources.ReadText("etc/detectionstone.etc",Budget));
            var watcher=wisdomEquipment is null?ImmutableArray<(uint,LocalDungeonDefinition)>.Empty:
                BuildWatcher(resources.ReadText(worlds.Entries[LocalWisdomRules.Gate],Budget),resources.ReadText(dungeons.Entries[LocalWisdomRules.Watcher],Budget),
                    map=>resources.ReadDungeonMapText(maps.Entries[map],Budget),code=>monsters.Entries.ContainsKey(code),wisdomEquipment.Hash,
                    resources.ReadText("etc/freepassitem.etc",Budget),resources.ReadText("etc/detectionstone.etc",Budget),
                    resources.ReadText("contents/2021/thewatcherofcrack/etc/thewatcherofcrack.etc",Budget));
            var storm=quests is null?ImmutableArray<LocalDungeonDefinition>.Empty:
                BuildStormLane(resources.ReadText(worlds.Entries[LocalStormLaneRules.Gate],Budget),resources.ReadText("etc/dungeonetc/stormlane.etc",Budget),
                    id=>resources.ReadText(dungeons.Entries[id],Budget),id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),code=>monsters.Entries.ContainsKey(code),
                    map=>{string path=maps.Entries[map];return resources.ReadText(path[..(path.LastIndexOf('/')+1)]+"Action/Dummy_Boss_Kill.act",Budget);},
                    path=>resources.ReadText(path,Budget));
            var hope=quests is null?ImmutableArray<LocalDungeonDefinition>.Empty:
                BuildOperationHope(resources.ReadText(worlds.Entries[LocalOperationHope.Gate],Budget),
                    resources.ReadText(dungeons.Entries[LocalOperationHope.Dungeon],Budget),
                    resources.ReadText("etc/dungeonetc/operationhopedungeoninfo.etc",Budget),
                    resources.ReadText("etc/dungeonetc/dungeonincountinfo.etc",Budget),
                    id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),code=>monsters.Entries.ContainsKey(code));
            string rubyParameters=quests is null?"":resources.ReadText("etc/curseofbloodyfruit/curseofbloodyfruitparameter.etc",Budget);
            var rubyRules=quests is null?null:ParseRubyRules(rubyParameters);
            var ruby=quests is null?ImmutableArray<LocalDungeonDefinition>.Empty:resources.Cached("ruby-dungeon-catalog","all",()=>new PreparedRuby(
                BuildRuby(resources.ReadText(worlds.Entries[180],Budget),
                    rubyParameters,id=>resources.ReadText(dungeons.Entries[id],Budget),id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),code=>monsters.Entries.ContainsKey(code))
                .AddRange(BuildRubyHidden(rubyParameters,id=>resources.ReadText(dungeons.Entries[id],Budget),id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),code=>monsters.Entries.ContainsKey(code)))
                .ToImmutableArray())).Values.Select(row=>row with {RubyResources=rubyRules}).ToImmutableArray();
            var abaddonItems=itemTemplates??new LocalPvfItemTemplates(resources);
            if(quests is not null)abaddonItems.Prepare([10313060,490014289,10161065,4473]);
            var abaddon=quests is null?ImmutableArray<LocalDungeonDefinition>.Empty:BuildAbaddon(resources.ReadText(worlds.Entries[100],Budget),
                resources.ReadText("etc/abaddonimprisoned/abaddonimprisonedinfo.etc",Budget),id=>resources.ReadText(dungeons.Entries[id],Budget),
                id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),code=>monsters.Entries.ContainsKey(code),
                resources.ReadText("etc/itemdropinfo_clearreward.etc",Budget),abaddonItems.Get);
            var (valleyTower,valleyDirectory)=quests is null?(ImmutableArray<LocalDungeonDefinition>.Empty,ImmutableArray<LocalValleyTowerEntry>.Empty):BuildValleyTowers(resources.ReadText(worlds.Entries[100],Budget),
                resources.ReadText("etc/towerofdazzlement.etc",Budget),maps,id=>resources.ReadText(dungeons.Entries[id],Budget),
                id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),code=>monsters.Entries.ContainsKey(code));
            var spiritHeaven=quests is null||!dungeons.Entries.TryGetValue(LocalSpiritHeavenRules.Dungeon,out var spiritPath)
                ?ImmutableArray<LocalDungeonDefinition>.Empty
                :BuildSpiritHeaven(resources.ReadText(worlds.Entries[100],Budget),
                    resources.ReadText("etc/dungeonetc/bossrushdungeoninfo.etc",Budget),resources.ReadText(spiritPath,Budget),
                    id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),code=>monsters.Entries.ContainsKey(code));
            var grief=quests is null?ImmutableArray<LocalDungeonDefinition>.Empty:BuildGrief(resources.ReadText(worlds.Entries[100],Budget),
                resources.ReadText("etc/towerofgrief.etc",Budget),id=>resources.ReadText(dungeons.Entries[id],Budget),
                id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),maps.Entries,code=>monsters.Entries.ContainsKey(code),
                code=>farmingAics!.Entries.ContainsKey(code),abaddonItems.GriefTables,abaddonItems.Get,
                code=>resources.ReadText(farmingAics!.Entries[code],Budget));
            var grave=quests is null?ImmutableArray<LocalDungeonDefinition>.Empty:BuildGrave(resources.ReadText(worlds.Entries[100],Budget),
                resources.ReadText("etc/dungeonetc/towerofgravedungeoninfo.etc",Budget),id=>resources.ReadText(dungeons.Entries[id],Budget),
                id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),maps.Entries,code=>monsters.Entries.ContainsKey(code),
                code=>farmingAics!.Entries.ContainsKey(code));
            var directory=new Snapshot(result.ToImmutable(),sky){PassOrdinary=ordinary.ToImmutable(),Mainline=mainline,Advancement=advancement,Farming=farming,
                Training=training.ToImmutable(),LegacyRaids=legacyRaids,OrdinaryRoutes=ReadOrdinaryRoutes(legacyRaids),Wisdom=wisdom,Watcher=watcher,StormLane=storm,Hope=hope,Ruby=ruby,Abaddon=abaddon,
                ValleyTower=valleyTower,ValleyDirectory=valleyDirectory,SpiritHeaven=spiritHeaven,Grief=grief,Grave=grave,Counted=counted,
                Siroco=PrepareSiroco(worlds,dungeons,maps,monsters),
                ClassicRaids=PrepareClassicRaids(dungeons,maps,monsters,objectTypes),
                NormalOzma=PrepareNormalOzma(worlds,dungeons,maps,monsters),
                Ozma=PrepareOzmaGuides(()=>resources.ReadText(worlds.Entries[LocalOzmaGuide.Gate],Budget),
                    id=>resources.ReadText(dungeons.Entries[id],Budget),id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),
                    code=>monsters.Entries.ContainsKey(code),PrepareOzmaRewards)};
            if(quests is not null)
                directory=directory with {Entrances=DiscoverEntrances(directory,worlds,dungeons,maps,monsters,farmingAics!,objectTypes,legacy)};
            return _snapshot=directory;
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
    public static LocalDungeonDefinition? ParseDefinition(uint id,string text,Func<uint,string> readMap,Func<uint,bool> knownMonster,int? mazeIndex=null,bool mainline=false,Func<uint,bool>? knownAic=null,Func<uint,string?>? objectTypes=null)
    {
        var mazes=Regex.Split(text,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
        int maze=mazeIndex??Array.FindIndex(mazes,m=>!m.Contains("[quest connection]",StringComparison.OrdinalIgnoreCase));
        if(maze<0)return null;
        if(maze>=mazes.Length)throw new InvalidDataException("Requested maze is absent from the server resource");
        string selected=mazes[maze];
        var materialTable=selected.Contains("[quest connection]",StringComparison.OrdinalIgnoreCase)
            ?null:MaterialTable(text);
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
            // Three Luke rooms contain a single fixed actor with no explicit rank.
            // Keep the native actor and default rank without weakening other maps' grammar.
            if(mainline&&maze==0&&UnrankedLukeActor(id,map,monsterBody))monsterBody+=" `[normal]`";
            // Cosmo maze 5 places its named elite without a separate native rank.
            if(mainline&&id==7191&&map==92684)
                monsterBody=monsterBody.Replace("`[fixed]` `[named]`","`[fixed]` `[normal]`",StringComparison.Ordinal);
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
                // displayhuntdummy 是原生显示用锚点（Boss 血条/登场展示），客户端从不击杀它；
                // 若按阻塞行计算，Boss 房永远清不掉（100000623 map100002318 的 75099）。
                bool displayDummy=mainline&&row.Groups["displaydummy"].Success;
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
                // A monster template that declares [monster object type] is a map object
                // (for example the [ridable object] AT-5T walker). It is never killed, so it
                // must not be required by the room's blocking clear contract.
                var objectType=objectTypes?.Invoke(code);
                bool blocks=!(displayDummy&&id>=100000000)&&objectType is null&&(actors.Count>=teams.Length||teams[actors.Count]!=0);
                // 根特北门的步行者与随行 APC 不同，保留地图原生阵营，不设跟随位。
                byte? ridableTeam=objectType=="[ridable object]"&&actors.Count<teams.Length&&teams[actors.Count] is 0 or 200
                    ?(byte)teams[actors.Count]:null;
                actors.Add(new(code,Width(level<=0?basis:level),type,blocks){Dummy=dummy,RidableTeam=ridableTeam});
            }
            // 中央竞技场(9610/9611) Boss 房的结尾电影 dummy 占位（63821）不参与阻塞：
            // 真 Boss 死亡后客户端播结尾电影、在电影里销毁它，若仍算阻塞则房间永远
            // 清不掉、早到的 C117 无法确认，结算卡死。房间仍保留该生成行（收据/展示
            // 需要），只是不再要求它死亡。
            if(id is 9610 or 9611&&maze==0&&map==(id==9610?655507U:655571U))
                for(int i=0;i<actors.Count;i++)
                    if(actors[i] is {Type:3,Dummy:true,BlocksRoom:true})
                        actors[i]=actors[i] with {BlocksRoom=false};
            if(id==100002476&&maze==0&&map==100003288)
                actors[0]=actors[0] with {BlocksRoom=false};
            // 开场教学不走 mainline 语法，但传入 knownAic 后同样解析地图自带的敌我 APC。
            var companions=mainline||knownAic is not null?MainlineCompanions(mapText,basis,actors,knownAic):SkyCompanions(id,maze,map,mapText,basis);
            if(actors.Count+companions.Length>byte.MaxValue||maze>byte.MaxValue)throw new InvalidDataException("Dungeon projection exceeds native width");
            int x=checked((int)group.Key.X),y=checked((int)group.Key.Y);
            if(x>=width||y>=height)throw new InvalidDataException("Room leaves the ordinary maze grid");
            int at=(y*width+x)*stride;char gate=grid[at];
            if(gate is <'A' or >'P'||stride==2&&grid[at+1]!=gate)throw new InvalidDataException("Unsupported ordinary maze gate shape");
            var aliases=specs.Where(row=>row.Kind=="layered"&&row.X==x&&row.Y==y).Select(row=>row.Map).ToImmutableHashSet();
            LocalDungeonRoom? cinematic=null,prelude=null;
            // 同格剧情层不会创建第二套战斗进度。过场阵容取自对应地图，仅原房间负责战斗。
            if(mainline&&LocalStoryBossLayer.Find(id,maze,map) is {} ending)
            {
                if(!QuestConnections(selected).SetEquals([ending.Quest])
                    ||!aliases.SetEquals(ending.Prelude==0?[ending.FinalMap]:[ending.Prelude,ending.FinalMap])
                    ||ending.Slot>=actors.Count||actors[ending.Slot].Code!=ending.Code||actors[ending.Slot].Type!=3)
                    throw new InvalidDataException($"Story boss placement changed for quest {ending.Quest}");
                if(ending.Prelude!=0)prelude=StoryScene(ending.Prelude,[],[]);
                cinematic=StoryScene(ending.FinalMap,ending.Quest==3581?[ending.Code,65478U]:[ending.Code],
                    [actors[ending.Slot] with {Dummy=false}]);
            }
            // 极昼和长脚罗特斯首房、幽冥监狱和紧急会议的开场电影结束后都退回原房间。
            // 幽灵列车首房 70073 同样为无战斗的独立演出层。
            if(mainline&&(id,maze,map) is (24,2,53480) or (26,3,53530) or (148,3,53654) or (96,0,76114) or (91,0,70072))
            {
                (ushort quest,uint scene,uint[] cast,uint[] friends)=map switch
                {
                    53480=>((ushort)3204,53501U,Array.Empty<uint>(),new uint[]{55423,2010}),
                    53530=>((ushort)3214,53544U,Array.Empty<uint>(),new uint[]{2010,2001}),
                    53654=>((ushort)3444,53662U,new uint[]{65018,107003997,107003997,107003997},Array.Empty<uint>()),
                    76114=>((ushort)3599,76113U,new uint[]{62885,56341,62885,62885,62885,62885,62885,62885,62885},new uint[]{2000}),
                    _=>((ushort)3581,70073U,Array.Empty<uint>(),Array.Empty<uint>())
                };
                if(map!=53480&&!QuestConnections(selected).SetEquals([quest])||!aliases.SetEquals([scene]))
                    throw new InvalidDataException($"Story scene placement changed for quest {quest}");
                cinematic=StoryScene(scene,cast,default);
                if(!cinematic.Companions.Select(c=>c.Code).SequenceEqual(friends))
                    throw new InvalidDataException($"Story scene companions changed for quest {quest}");
                aliases=aliases.Remove(scene);
            }
            LocalDungeonRoom StoryScene(uint scene,uint[] expected,ImmutableArray<LocalDungeonMonster> shared)
            {
                string source=readMap(scene);
                hash.AppendData(BitConverter.GetBytes(scene));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
                var enemies=ImmutableArray.CreateBuilder<LocalDungeonMonster>();
                var friends=MainlineCompanions(source,basis,enemies,knownAic);
                var cast=string.IsNullOrWhiteSpace(Block(source,"monster",optional:true))
                    ?ImmutableArray<LocalDungeonMonster>.Empty:ParseCombatLayerActors(source,knownMonster,objectTypes,basis);
                if(enemies.Count!=0||!cast.Select(m=>m.Code).SequenceEqual(expected)
                    ||shared.IsDefault&&cast.Any(m=>m.Type!=0)
                    ||!shared.IsDefaultOrEmpty&&(cast[0].Type!=3||cast.Skip(1).Any(m=>m.BlocksRoom)))
                    throw new InvalidDataException($"Story scene actors changed for map {scene}");
                return new(Width(x),Width(y),scene,shared.IsDefault?cast.Select(m=>m with {BlocksRoom=false}).ToImmutableArray()
                    :shared.AddRange(cast.Skip(shared.Length)),0)
                    {Companions=friends.Select(c=>c with {CreditsPlayerKills=false}).ToImmutableArray(),
                        PassiveObjectCodes=PassiveObjects(source,allowZero:true),NpcTemplates=UnconditionalNpcs(source)};
            }
            if(mainline&&id==100000196&&maze==0&&map==100000487&&x==1&&y==0)
            {
                // 12171 的中间房切到独立战斗层，五只 1088 不能复用基础层 210 的死亡收据。
                string layerText=readMap(100000488);
                if(!aliases.SetEquals([100000488])||!knownMonster(1088)
                    ||!Regex.IsMatch(Block(layerText,"monster"),@"\A(?:\s*1088\s+1\s+0\s+-?\d+\s+-?\d+\s+-?\d+\s+1\s+1\s+`\[fixed\]`\s+`\[normal\]`){5}\s*\z")
                    ||!string.IsNullOrWhiteSpace(Block(layerText,"ai character",optional:true)))
                    throw new InvalidDataException("Storm Lane introduction combat layer changed");
                hash.AppendData(BitConverter.GetBytes(100000488U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(1,0,100000488,[..Enumerable.Repeat(new LocalDungeonMonster(1088,Width(basis),0),5)],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100000488);
            }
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
            // 疑惑之村(53) room(1,2)：基座76383无怪且无出口，客户端进房后按原生流程
            // MOVE_MAP mode1 切到剧情电影617的舞台层76384；不给 CinematicLayer 就会
            // 拒绝切层，把人锁死在无门基座场景。
            if(mainline&&id==53&&maze==2&&map==76383&&x==1&&y==2)
            {
                if(!aliases.SetEquals(new uint[]{76384}))throw new InvalidDataException("Suspicious Village cinematic layer declaration changed");
                string layerText=readMap(76384);
                hash.AppendData(BitConverter.GetBytes(76384U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                // 舞台层只承载电影617的布景：地图内固定哥布林属场景道具，不当战斗怪下发。
                cinematic=new(Width(x),Width(y),76384,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(76384); // Cinematic loading is not a combat clear fact.
            }
            // 第一次觉醒剧情副本(7123)：房间(3,0)的 layered 层统一是 53663，其 ACT 延迟
            // 5 秒后 MOVE MAP 到(3,1)。不配置 CinematicLayer 就拒绝切层，剧情电影与过场
            // 移动全部卡死（实测 2026-10-27 痛苦之村列瑟芬任务3409）。
            // 注意：(1,0)/map57792 那间由 FirstAwakeningTransfer 统一处理（它会校验
            // 该房间传入时不得已有 CinematicLayer），这里只管 map57792 以外的房间。
            if(id==7123&&(x,y)==(3,0)&&map!=57792&&aliases.Count==1)
            {
                uint layerMap=aliases.Single();
                if(layerMap!=53663)
                    throw new InvalidDataException("First awakening transition layer declaration changed");
                string layerText=readMap(layerMap);
                hash.AppendData(BitConverter.GetBytes(layerMap));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                // 剧情/过场层只承载电影布景与脚本，层地图里的怪物/AI 不采信。
                cinematic=new(Width(x),Width(y),layerMap,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(layerMap); // Cinematic loading is not a combat clear fact.
            }
            // 遗忘之森(7157)：基座 70192 有 4 只 Type0 脚本怪，剧情层 70350 只有一个清场
            // 条件被动对象 69292。客户端不会为这间房发普通 Boss 的 C117，需要服务端
            // 按整间脚本场判定通关。
            if(id==7157&&maze==0&&map==70192&&x==6&&y==0)
            {
                if(!QuestConnections(selected).SetEquals([3449])||!aliases.SetEquals([70350])
                    ||!Numbers(Block(selected,"clear condition")).SequenceEqual(new long[]{69292,1})
                    ||!actors.Select(actor=>actor.Code).SequenceEqual(new uint[]{61251,61254,61253,61252})
                    ||actors.Any(actor=>actor is not {Type:0,Dummy:false,BlocksRoom:true,AiScriptIndex:null}))
                    throw new InvalidDataException("Forgotten Forest terminal declaration changed");
                string layerText=readMap(70350);
                if(!string.IsNullOrWhiteSpace(Block(layerText,"monster",optional:true))
                    ||PassiveObjects(layerText,allowZero:true).Count(code=>code==69292)!=1)
                    throw new InvalidDataException("Forgotten Forest terminal layer declaration changed");
                hash.AppendData(BitConverter.GetBytes(70350U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(6,0,70350,[],0){PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(70350);
            }
            // 能源熔炉(193) maze3 Boss 房(3,1) map70484：钢铁意志-耐梅盖特(70201)死亡后，
            // 客户端按原生流程 MOVE_MAP mode1 切到剧情舞台层70487播放电影2710
            // （quest3858「破坏钢铁意志」[look cinematic]，电影2710 的 [MAP] 即70487）。
            // 不配置 CinematicLayer 就会拒绝切层：电影不播、任务永远差1（I-0122）。
            if(mainline&&id==193&&maze==3&&map==70484&&(x,y)==(3,1))
            {
                if(!QuestConnections(selected).SetEquals([3858])||!aliases.SetEquals([70487])
                    ||actors.Count!=1||actors[0] is not {Code:70201,Type:3,Dummy:false,BlocksRoom:true,AiScriptIndex:null}
                    ||companions.Length!=1||companions[0].Code!=56501)
                    throw new InvalidDataException("Brazier of Salamander cinematic layer declaration changed");
                string layerText=readMap(70487);
                if(!string.IsNullOrWhiteSpace(Block(layerText,"monster",optional:true))
                    ||!PassiveObjects(layerText,allowZero:true).Contains(69292))
                    throw new InvalidDataException("Brazier of Salamander cinematic layer changed");
                hash.AppendData(BitConverter.GetBytes(70487U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                // 舞台层只承载电影2710的布景（基础房AI角色在层内由客户端脚本摆放）。
                cinematic=new(Width(x),Width(y),70487,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(70487);
            }
            // 中央竞技场(9609) quest6302：起始房(1,0) map655500 的 layered 层 655501 是
            // 开场剧情舞台（ACT 里的开场演出）。不配置 CinematicLayer 客户端切层会被
            // 拒绝「No new qualified cinematic layer transition」，剧情不播、无法继续。
            if(id==9609&&maze==0&&map==655500&&(x,y)==(1,0)&&aliases.Contains(655501U))
            {
                string layerText=readMap(655501);
                hash.AppendData(BitConverter.GetBytes(655501U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                // 舞台层只承载开场演出的布景与电影演员，层地图里的战斗怪不采信。
                cinematic=new(Width(x),Width(y),655501,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(655501);
            }
            // 中央竞技场后续副本：Boss 死亡后客户端切到结尾电影舞台层播放结算电影
            // （9610 (1,0) map655507 → 655508；9611 (2,0) map655571 → 655572）。
            // 不配置 CinematicLayer 会被拒「No new qualified cinematic layer transition」，
            // 结尾电影不播、Boss 房的 dummy 占位也不清理，导致不结算。
            uint arenaLayerMap=0;
            if(id==9610&&maze==0&&map==655507&&(x,y)==(1,0)&&aliases.SetEquals(new uint[]{655508U}))arenaLayerMap=655508;
            else if(id==9611&&maze==0&&map==655571&&(x,y)==(2,0)&&aliases.SetEquals(new uint[]{655572U}))arenaLayerMap=655572;
            if(arenaLayerMap!=0)
            {
                string layerText=readMap(arenaLayerMap);
                hash.AppendData(BitConverter.GetBytes(arenaLayerMap));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),arenaLayerMap,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(arenaLayerMap);
            }
            // 天空之城下层(100000326) maze4/maze5 Boss 房：boss 地图带 layered 舞台
            // 100001168 / 100001178（Boss 登场/死亡过场）。不配置 CinematicLayer 时
            // 客户端过场被拒、Boss 无法击杀、房间不开门（任务 无之轨迹）。
            if(id==100000326&&map==100001167&&(x,y)==(0,0)&&aliases.Contains(100001168U))
            {
                string layerText=readMap(100001168);
                hash.AppendData(BitConverter.GetBytes(100001168U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100001168,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100001168);
            }
            if(id==100000326&&map==100001177&&(x,y)==(2,0)&&aliases.Contains(100001178U))
            {
                string layerText=readMap(100001178);
                hash.AppendData(BitConverter.GetBytes(100001178U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100001178,ParseCombatLayerActors(layerText,knownMonster,objectTypes,basis),0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100001178);
            }
            // 100000xxx 新副本的剧情/Boss收尾舞台层统一按地图 [map specification] 的
            // `layered` 行自动配置为过场层（Boss 已在本房正常死亡，层内只播电影）。
            // 12421 的电影 12998 对 100003347 的两名演员依次执行 DESTROY。
            // 不下发演员时客户端只有空的层，不能复用基座 100003309 的演员编号。
            if(mainline&&id==100002482&&maze==0&&map==100003309&&aliases.SetEquals([100003347U])
                &&QuestConnections(selected).SetEquals([12421]))
            {
                cinematic=StoryScene(100003347,[109010981,75099],default);
                aliases=aliases.Remove(100003347);
            }
            // 特例 100000326 颠倒的世界已在上方按战斗层单独配置。
            if(id>=100000326&&cinematic is null)
            {
                var layerMaps=specs.Where(row=>row.Kind=="layered"&&row.X==x&&row.Y==y&&aliases.Contains(row.Map))
                    .Select(row=>row.Map).ToArray();
                if(layerMaps.Length>0)
                {
                    uint value=layerMaps[0];
                    string layerText=readMap(value);
                    hash.AppendData(BitConverter.GetBytes(value));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                    cinematic=new(Width(x),Width(y),value,[],0)
                        {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                    aliases=aliases.Remove(value);
                }
            }            // 巡视者的安息处(100000006) maze3 Boss 房(4,2)：boss 地图 292106929 带
            // layered 舞台 100000295（Boss 登场/死亡过场）。不配置 CinematicLayer 时
            // 客户端过场被拒、Boss 无法进入可击杀流程，任务12165 不结算。
            if(id==100000006&&map==292106929&&(x,y)==(4,2)&&aliases.Contains(100000295U))
            {
                string layerText=readMap(100000295);
                hash.AppendData(BitConverter.GetBytes(100000295U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100000295,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100000295);
            }            // 悲鸣洞穴(291100432) Boss 房(1,2)：boss 地图 292106830 带 layered 舞台
            // Quest3452 蘑菇庄园(156) story maze start room(0,4)=70193 carries two
            // layered cutscene maps (70202/70351). Native client asks MOVE_MAP mode1
            // here; without a CinematicLayer the transition is rejected and the
            // player scene freezes with an invisible character. Both maps are script
            // scenery: merge their frozen passive/NPC declarations and never generate
            // combat actors for the layer.
            if(mainline&&id==156&&maze==1&&map==70193&&(x,y)==(0,4))
            {
                if(!aliases.SetEquals(new uint[]{70202,70351}))
                    throw new InvalidDataException("Mushroom Garden cinematic layer declaration changed");
                var layerPassive=ImmutableHashSet.CreateBuilder<uint>();
                var layerNpcs=ImmutableHashSet.CreateBuilder<uint>();
                foreach(uint layerMap in new uint[]{70202,70351})
                {
                    string layerText=readMap(layerMap);
                    hash.AppendData(BitConverter.GetBytes(layerMap));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                    layerPassive.UnionWith(PassiveObjects(layerText,allowZero:true));
                    layerNpcs.UnionWith(UnconditionalNpcs(layerText));
                }
                cinematic=new(Width(x),Width(y),70202,[],0)
                    {PassiveObjectCodes=layerPassive.Order().ToImmutableArray(),NpcTemplates=layerNpcs.ToImmutable()};
                aliases=aliases.Remove(70202).Remove(70351); // Cinematic loading is not a combat clear fact.
            }
            // 悲鸣洞穴(291100432) Boss 房(1,2)：boss 地图 292106830 带 layered 舞台
            // 100000294（Boss 登场/死亡过场）。不配置 CinematicLayer 时客户端过场被拒、
            // Boss 无法进入可击杀流程，ClearMap 292106830 的任务12147 永远不结算。
            if(id==291100432&&map==292106830&&(x,y)==(1,2)&&aliases.Contains(100000294U))
            {
                string layerText=readMap(100000294);
                hash.AppendData(BitConverter.GetBytes(100000294U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100000294,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100000294);
            }            // 暗黑神殿(291100429) 房间(4,1)：map100000489 带 layered 舞台变体
            // 100000446(_S) / 292106782(_E)（ACT 串联的多段过场）。不配置
            // CinematicLayer 客户端切层被拒、过场中角色消失（任务12139）。
            if(id==291100429&&map==100000489&&(x,y)==(4,1)&&aliases.Contains(100000446U))
            {
                string layerText=readMap(100000446);
                hash.AppendData(BitConverter.GetBytes(100000446U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100000446,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100000446).Remove(292106782);
            }            // 痛苦地下室(291100428) 起始房(0,0) map292106756：layered 变体
            // 100000506(_S) / 100000507(_E) 是同一房间的剧情 Start/End 舞台（ACT
            // 12137_1 / 12137_2 串联）。不配置 CinematicLayer 客户端切层被拒、角色
            // 在过场中消失（实测 07:40:15 op45 被拒）。
            if(id==291100428&&map==292106756&&(x,y)==(0,0)&&aliases.Contains(100000506U))
            {
                string layerText=readMap(100000506);
                hash.AppendData(BitConverter.GetBytes(100000506U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100000506,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100000506).Remove(100000507);
            }            if(specification.Kind=="boss"&&firstSpec.Map!=map)aliases=aliases.Add(firstSpec.Map);
            rooms.Add(new(Width(x),Width(y),map,actors.ToImmutable(),(byte)(gate-'A'))
                {MapAliases=aliases.Remove(map),PassiveObjectCodes=PassiveObjects(mapText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(mapText),
                    SpecialMaterials=MaterialPlacements(mapText,materialTable),
                    Companions=companions,CinematicLayer=cinematic,CinematicPrelude=prelude});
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
        var connections=QuestConnections(selected,mainline&&id==100000196&&maze==0);
        var definition=new LocalDungeonDefinition(id,Width(Scalar(text,"minimum required level",1)),(byte)maze,Width(boss[0]),Width(boss[1]),first)
            {Rooms=rooms.ToImmutable(),ExperienceMultiplier=multiplier,ResourceHash=Convert.ToHexString(hash.GetHashAndReset()),QuestConnections=connections,
                BasisLevel=Width(basis),Difficulty=Width(Scalar(text,"designate dungeon difficulty",0)),SelectableDifficulties=selectableDifficulties,
                StoryExperience=ParseStoryExperience(text,connections),
                NamedMonsterCodes=ParseNamedMonsters(text,knownMonster),
                DisableDrops=Match(text,@"^\[disable drop item\]").Success,
                DisableClearReward=Match(text,@"^\[disable clear reward\]").Success,
                DisableExperience=Match(text,@"^\[no experience monster and result\]").Success,
                HellDungeon=HellDungeonFlag(text),
                EventDungeon=Scalar(text,"event dungeon",0)==1||Scalar(text,"event dungeon chn",0)==1,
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
        // 流放者山脉终图（100000381/386、100002668）同样省略难度声明，按原文给出五行完整掉落表。
        if(enabled.Length==0&&Match(text,@"^`(?:Mt range of exile|the night of revelation)`").Success&&LocalGameplayResourceText.Blocks(body,"item info").Length==5)
            enabled=[1,1,1,1,1];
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
    // 天空之城下层剧情舞台层（颠倒的世界 100001178 等）是真实战斗地图：
    // 客户端进入后按服务器下发的 actor 生成怪物，必须把层地图的怪物行解析出来，
    // 否则层内无 actor、无法击杀/结算。team 值 0 保留为非阻塞。
    private static ImmutableArray<LocalDungeonMonster> ParseCombatLayerActors(string mapText,
        Func<uint,bool> knownMonster,Func<uint,string?>? objectTypes,long basis)
    {
        var actors=ImmutableArray.CreateBuilder<LocalDungeonMonster>();
        long[] teams=Numbers(Section(mapText,"monster team",optional:true));
        string body=Block(mapText,"monster",optional:true);
        string row="(\\d+)\\s+(\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(\\d+)\\s+(\\d+)\\s+";
        string tail=@"`\[fixed\]`\s+(?:`\[NPC\]`\s+\d+\s+)?(?:`\[dummy\]`\s+)?(?:`\[displayhuntdummy\]`\s+)?`(?<rank>\[(?:normal|boss)\])`\s*";
        foreach(Match match in Regex.Matches(body,row+tail))
        {
            uint code=checked((uint)Number(match.Groups[1].Value));
            if(!knownMonster(code))throw new InvalidDataException("Dungeon story-layer actor code is not in the server monster index");
            long level=Number(match.Groups[3].Value)+(Number(match.Groups[2].Value)==0?0:basis);
            string tag=match.Groups["rank"].Value.Trim('[',']');
            int index=actors.Count;
            bool blocks=objectTypes?.Invoke(code) is null&&(index>=teams.Length||teams[index]!=0);
            actors.Add(new(code,checked((byte)level),(byte)(tag=="boss"?3:0),blocks));
        }
        if(actors.Count==0)throw new InvalidDataException("Dungeon story layer has no monsters");
        return actors.ToImmutable();
    }    private static long Number(string value)=>long.Parse(value,CultureInfo.InvariantCulture);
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
    private static ImmutableHashSet<ushort> QuestConnections(string maze,bool stormIntroduction=false)
    {
        string section=Section(maze,"quest connection",optional:true);
        if(string.IsNullOrWhiteSpace(section))return ImmutableHashSet<ushort>.Empty;
        long[] values=Numbers(section);
        if(stormIntroduction)
        {
            if(values is not [0,12171,0])throw new InvalidDataException("Storm Lane introduction requires its first quest objective");
            return [12171];
        }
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
    private static readonly ResourceReadCache<string,Regex> GrammarPatterns=new(128,128,4,static _=>1);
    private static Regex Grammar(string expression)=>GrammarPatterns.Get(expression,()=>new Regex(expression,
        RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)));
    private static Match Match(string text,string expression)=>Grammar(expression).Match(text);
    private static IEnumerable<Match> Matches(string text,string expression)=>Grammar(expression).Matches(text).Cast<Match>();
}
