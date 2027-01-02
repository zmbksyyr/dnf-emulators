using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public enum LocalDungeonPhase { Idle, Selecting, Loading, Ready }
internal sealed record LocalDungeonVisitorPlacement(LocalDungeonRoom NativeStart,ImmutableArray<LocalDungeonRoom> NativeRooms,
    LocalDungeonRoom Start,ImmutableArray<LocalDungeonRoom> Rooms);
public sealed record LocalDungeonMonster(uint Code, byte Level, byte Type,bool BlocksRoom=true)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool EndGuideGuest {get;init;}
    // A hostile map APC shares the run's combat owner, while its native spawn
    // uses the AIC script row and category5/8 rather than the monster catalog.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public byte? AiScriptIndex {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public uint? NativeSpawnIndex {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public byte? JoustAnchor {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public byte? RidableTeam {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Dummy {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool StoryFriend {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool ElevatorController {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort HellPhase {get;init;}
}
public sealed record LocalDungeonCompanion(uint Code,byte Level,byte Type,byte ScriptIndex)
{
    public bool CreditsPlayerKills {get;init;}
}
public sealed record LocalDungeonRoom(byte X, byte Y, uint MapId, ImmutableArray<LocalDungeonMonster> Monsters, byte Gates=15)
{
    public LocalDungeonScriptTransfer? ScriptTransfer {get;init;}
    public LocalStormLaneCleanupRule? StormCleanup {get;init;}
    public LocalStormLaneArrivalRule? StormArrival {get;init;}
    public ImmutableArray<LocalDungeonCinematicDestroyRule> CinematicDestroys {get;init;}=[];
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public byte? MovieTerminal {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool IndependentStage {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool SharedDestination {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool PresentationOnly {get;init;}
    public ImmutableArray<byte> TransitionDeaths {get;init;}=[];
    // A separately cached, noncombat cinematic scene at the same grid cell.
    public LocalDungeonRoom? CinematicLayer { get; init; }
    // 部分首领死亡演出在同一格连续经过两层。第一层只播放过场，末层才有首领。
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonRoom? CinematicPrelude { get; init; }
    public ImmutableHashSet<uint> MapAliases { get; init; }=ImmutableHashSet<uint>.Empty;
    public ImmutableArray<uint> PassiveObjectCodes { get; init; }=[];
    public ImmutableArray<LocalDungeonMaterialSource> SpecialMaterials {get;init;}=[];
    public ImmutableHashSet<uint> NpcTemplates { get; init; }=ImmutableHashSet<uint>.Empty;
    public ImmutableArray<LocalDungeonCompanion> Companions { get; init; }=[];
}
public sealed record LocalDungeonDefinition(uint Id, byte MinimumLevel, byte MazeIndex, byte BossX, byte BossY, LocalDungeonRoom Start)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAeternaEncounter? Aeterna {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonStoryExperience? StoryExperience {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<uint>? NamedMonsterCodes {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<uint> BladeEquipment {get;init;}
    // PVF dungeon basis, separate from admission, player and generated monster
    // levels. Zero retains compatibility for definitions without this source.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte BasisLevel { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte DimensionCoinLimit {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public byte StormGoldBasisLevel {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public byte StormHiddenRate {get;init;}
    public ImmutableArray<LocalDungeonRoom> Rooms { get; init; }=[];
    public decimal ExperienceMultiplier { get; init; }=1;
    public string ResourceHash { get; init; }="";
    public ImmutableHashSet<ushort> QuestConnections { get; init; }=ImmutableHashSet<ushort>.Empty;
    public byte Difficulty { get; init; }
    public bool DisableDrops { get; init; }
    public bool DisableClearReward { get; init; }
    public bool DisableExperience { get; init; }
    // Native resource selectors for the secondary PVF drop grammars.  These
    // flags are frozen from the dungeon text; they are not inferred from the
    // requested difficulty or from a server-owned dungeon id list.
    public bool HellDungeon { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool EventDungeon {get;init;}
    public bool TowerOfGrief { get; init; }
    public uint ResourceVariant {get;init;}
    public uint EntryTicketCount {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint EntryMaterialId {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint EntryMaterialCount {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonEntryOptions? EntryOptions {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool DiscoveredOrdinary {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte PartyLimit {get;init;}
    public LocalWisdomReward? WisdomReward {get;init;}
    [JsonIgnore] public LocalWeiyangDropTable? WeiyangDrops {get;init;}
    [JsonIgnore] public ulong WeiyangOptions {get;init;}
    [JsonIgnore] public LocalClassicPrize? ClassicReward {get;init;}
    [JsonIgnore] public LocalRaidRewards? SirocoRewards {get;init;}
    [JsonIgnore] public LocalLegacyStage? LegacyStage {get;init;}
    [JsonIgnore] public uint GuildOwner {get;init;}
    [JsonIgnore] public ImmutableArray<(LocalItemTemplate Box,int Weight)> RevelationRewards {get;init;}=[];
    [JsonIgnore] public LocalOzmaRewards? OzmaRewards {get;init;}
    public ImmutableArray<LocalWisdomPass> WisdomPasses {get;init;}=[];
    public ImmutableDictionary<uint,int> WatcherPoints {get;init;}=ImmutableDictionary<uint,int>.Empty;
    public int WatcherCap {get;init;}
    public int WatcherGaugeCost {get;init;}
    public ImmutableArray<uint> WisdomStones {get;init;}=[];
    // Local reward-owner scope for completion, card and quest reward pools,
    // independent of the PVF monster ground-drop qualification below.
    public bool UsesOrdinaryRewards { get; init; }=true;
    // Monster ground drops have a separate PVF qualification.  A dungeon can
    // retain its native monster drops while its clear/card rewards remain
    // disabled (for example a designated-difficulty quest maze).
    public bool UsesOrdinaryMonsterDrops { get; init; }=true;
    // 半团本节点（魔界、流放、黑鸦）不在普通掉落目录里：小怪、物件、世界材料和付费翻牌都不走普通池，只出专项掉落。
    public bool DedicatedDropsOnly { get; init; }
    public bool AllowsOrdinaryMonsterDrops
        =>!DisableDrops&&UsesOrdinaryMonsterDrops&&(UsesOrdinaryRewards||Difficulty!=0);
    public ushort EntryFatigueCost { get; init; }=1;
    public ushort RoomFatigueCost { get; init; }=1;
    public ImmutableArray<byte> SelectableDifficulties { get; init; }=[];
    // PVF's [difficulty dropitem list] is a five-slot table.  Empty slots are
    // retained so the selected native difficulty can be checked without
    // inferring a row from its position in a shortened guide table.
    public ImmutableArray<ImmutableArray<uint>> DifficultyDropItems { get; init; }=[];
    public ImmutableArray<ushort> ChallengeStages {get;init;}=[];
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort ChallengeStage {get;init;}
    public LocalTournamentDefinition? Tournament {get;init;}
    public LocalRubyFloor? RubyFloor {get;init;}
    public LocalRubyResources? RubyResources {get;init;}
    public bool Abaddon {get;init;}
    public LocalAbaddonFixedReward? AbaddonReward {get;init;}
    public int GriefFloor {get;init;}
    [JsonIgnore] public string? GriefMasterName {get;init;}
    public ImmutableArray<LocalGriefTicket> GriefTickets {get;init;}=[];
    public string GriefRewardTable {get;init;}="";
    [JsonIgnore] public ImmutableArray<LocalGriefSlot> GriefRewardSlots {get;init;}=[];
    public int GraveFloor {get;init;}
    public LocalAbaddonMechanics? AbaddonMechanics {get;init;}
    public ImmutableArray<LocalAbaddonMailReward> AbaddonMailRewards {get;init;}=[];
    public LocalSpiritHeaven? SpiritHeaven {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalOperationHopeMaze? Hope {get;init;}
    // 代号希望的 [boss map] 是占位房；只有走到本迷宫 [clear map] 指定的终点才结算。
    public bool IsBossRoom(LocalDungeonRoom room)=>LocalOperationHope.Supported(Id)
        ?Hope is not null&&LocalOperationHope.Terminal(this,room):room.X==BossX&&room.Y==BossY;
    public ImmutableArray<LocalDungeonWarp> Warps {get;init;}=[];
    // Ordinary fallback mazes (no accepted quest branch) may be entered at any
    // difficulty enabled by the native [difficulty level] flags. Quest-designated
    // mazes keep their frozen difficulty; the story-mode exp table only covers
    // its declared slots, so it is cleared for the free difficulty selection.
    public LocalDungeonDefinition? SelectDifficulty(byte difficulty)=>Difficulty==difficulty?this
        :QuestConnections.IsEmpty&&SelectableDifficulties.Contains(difficulty)
            ?this with {Difficulty=difficulty,StoryExperience=null}:null;
    // 剧情/任务固定难度迷宫（如安徒恩心脏 233 剧情迷宫，PVF 固定难度2）在客户端没有
    // 难度选择，原生入场包发送 difficulty=0；仅当 quest hint 命中该固定迷宫声明的
    // 任务连接时按定义难度进入，其余请求仍按原规则拒绝。
    public LocalDungeonDefinition? SelectEnterDifficulty(uint hint,byte difficulty)
        =>SelectDifficulty(difficulty) is {} selected?selected
            :difficulty==0&&!QuestConnections.IsEmpty&&SelectableDifficulties.IsEmpty
                &&hint is >0 and <=ushort.MaxValue&&QuestConnections.Contains((ushort)hint)
                ?this:null;
    // Only the immutable room pair produced by the visitor planner may be
    // projected back to the prepared PVF layout. All other fields stay intact.
    [JsonIgnore] internal LocalDungeonVisitorPlacement? VisitorPlacement {get;init;}
    internal LocalDungeonDefinition WithVisitor(LocalDungeonRoom room,LocalDungeonMonster visitor)
    {
        if(VisitorPlacement!=null||!Rooms.Contains(room))throw new InvalidDataException("Invalid dungeon visitor placement");
        var modified=room with {Monsters=room.Monsters.Add(visitor)};
        var start=room==Start?modified:Start;
        var updated=Rooms.Replace(room,modified);
        return this with {Start=start,Rooms=updated,VisitorPlacement=new(Start,Rooms,start,updated)};
    }
    public LocalDungeonDefinition PvfSource()
        =>VisitorPlacement is {} placement&&ReferenceEquals(Start,placement.Start)&&Rooms==placement.Rooms
            ?this with {Start=placement.NativeStart,Rooms=placement.NativeRooms,VisitorPlacement=null}:this;
    public bool MatchesPreparedVariant(LocalDungeonDefinition candidate)
    {
        candidate=candidate.PvfSource();
        return candidate==this||SelectableDifficulties.Contains(candidate.Difficulty)
            &&(ChallengeStages.IsEmpty?candidate.ChallengeStage==ChallengeStage:ChallengeStages.Contains(candidate.ChallengeStage))
            &&(candidate with {Difficulty=Difficulty,ChallengeStage=ChallengeStage,LegacyStage=LegacyStage,GuildOwner=GuildOwner,
                WisdomReward=LocalWisdomRules.Supported(Id)?WisdomReward:candidate.WisdomReward})==this;
    }
}
public sealed record LocalDungeonStoryExperience(ImmutableArray<uint> BonusPercents);
public interface ILocalDungeonCatalog
{
    LocalDungeonDefinition? SoloArena(uint id)=>null;
    // An isolated guide run never grants a town selector permission.
    LocalDungeonDefinition? ClassicRaidDungeon(uint id,uint seed=0)=>null;
    LocalClassicPrize? ClassicPrize(bool prey,bool single)=>null;
    LocalDungeonDefinition? SirocoDungeon(uint id,uint seed=0)=>null;
    LocalDungeonDefinition? OzmaGuideEntrance=>null;
    LocalDungeonDefinition? OzmaGuideDungeon(uint id)=>id==LocalOzmaGuide.Entrance?OzmaGuideEntrance:null;
    LocalDungeonDefinition? OzmaNormalDungeon(uint id)=>null;
    LocalRubyResources? RubyResources=>null;
    // 冥灵之塔只有一个世界地图入口，实际层由永久通关收据选择。
    LocalDungeonDefinition? GraveFloor(int floor)=>null;
    // Diagnostic metadata only; never grants selector or entry permission.
    byte? MinimumEntryLevel(int gate,uint id,LocalCharacter character)=>null;
    ImmutableArray<uint> Available(int gate, byte level);
    ImmutableArray<uint> AvailableForCharacter(int gate,LocalCharacter character)=>Available(gate,character.Level);
    LocalLegacyRoute? OrdinaryRoute(int gate)=>null;
    LocalDungeonDefinition? Get(int gate, uint id, byte level);
    LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests)
        =>Get(gate,id,character.Level);
    LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty)
        =>GetForCharacter(gate,id,character,questHint,eligibleQuests);
    LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed)
        =>GetForCharacter(gate,id,character,questHint,eligibleQuests,difficulty);
    LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed,ushort challengeStage)
        =>challengeStage==0?GetForCharacter(gate,id,character,questHint,eligibleQuests,difficulty,seed):null;
    LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed,ushort challengeStage,bool doubleEpic)
        =>doubleEpic?null:GetForCharacter(gate,id,character,questHint,eligibleQuests,difficulty,seed,challengeStage);
    LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed,ushort challengeStage,bool doubleEpic,LocalWisdomBuff buff)
        =>buff.Kind!=0?null:GetForCharacter(gate,id,character,questHint,eligibleQuests,difficulty,seed,challengeStage,doubleEpic);
    LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed,ushort challengeStage,bool doubleEpic,LocalWisdomBuff buff,uint pursuitBonus)
        =>pursuitBonus!=0?null:GetForCharacter(gate,id,character,questHint,eligibleQuests,difficulty,seed,challengeStage,doubleEpic,buff);
    bool IsQuestDestination(int gate,uint dungeon,LocalQuestDefinition quest)=>quest.DestinationDungeons.Contains(checked((int)dungeon));
}
/// <summary>独立入场从 402 分配，局内动态召唤和续进从已有对象之后继续分配。</summary>
public sealed record LocalDungeonActorSpace(Guid Owner,int NextActor=402) : IModuleState
{
    public (ushort First,LocalDungeonActorSpace Next) Reserve(Guid owner,LocalDungeonDefinition definition,int? dynamicCount=null)
        =>ReserveFrom(owner,definition,dynamicCount,dynamicCount is null?402:NextActor);

    // 续进仍在同一次入场内，旧场景的对象编号可能出现在迟到的死亡包中。
    internal (ushort First,LocalDungeonActorSpace Next) ReserveContinuation(Guid owner,LocalDungeonDefinition definition)
        =>ReserveFrom(owner,definition,null,NextActor);

    private (ushort First,LocalDungeonActorSpace Next) ReserveFrom(Guid owner,LocalDungeonDefinition definition,int? dynamicCount,int first)
    {
        if(Owner!=owner || NextActor is <402 or >ushort.MaxValue)
            throw new InvalidDataException("Dungeon actor allocator does not belong to this connection");
        var rooms=LocalDungeonNavigation.OrderedRooms(definition);
        var scenes=LocalDungeonNavigation.Scenes(rooms).ToArray();
        int count=dynamicCount??Math.Max(1,scenes.Sum(r=>r.Monsters.Length+r.Companions.Length));
        if(count<1)throw new InvalidDataException("Actor reservation must be positive");
        // Native passive deaths use their template code in the same notice key
        // space as generated actors. Keep the entire run's contiguous allocation
        // clear of those keys, including later rooms and companions.
        foreach(uint code in scenes.SelectMany(r=>r.PassiveObjectCodes)
            .Concat(scenes.SelectMany(r=>r.SpecialMaterials).Select(obj=>obj.Code)).Distinct().Order())
        {
            if(code<(uint)first)continue;
            if(code>=(long)first+count)break;
            first=checked((int)code+1);
        }
        if((long)first+count>ushort.MaxValue)
            throw new InvalidDataException("This connection has exhausted its dungeon actor identities");
        return(checked((ushort)first),this with {NextActor=checked(first+count)});
    }
}
public sealed record LocalDungeonState(Guid Owner, long Epoch, ushort CharacterId, LocalDungeonPhase Phase,
    int Gate, ImmutableArray<uint> Permissions, LocalDungeonDefinition? Definition=null, uint Seed=0) : IModuleState
{
    public static LocalDungeonState Empty { get; } = new(Guid.Empty,0,0,LocalDungeonPhase.Idle,-1,[]);
    [JsonIgnore] public MonsterMockBattleCN.Run? MockBattle {get;init;}
    [JsonIgnore] public bool BurningFatigue {get;init;}
    [JsonIgnore] public int PcRoomExpPercent {get;init;}
    public Guid RunId { get; init; }
    /// <summary>本局开始时的掉率设置，中途修改不影响已开的局。</summary>
    public LocalPlayPolicy Policy {get;init;}=LocalPlayPolicy.Current;
    public uint RequestedDungeon {get;init;}
    public uint SirocoDamage {get;init;}
    public Guid SirocoGuardianRun {get;init;}
    [JsonIgnore] public Guid WeddingTrialRun {get;init;}
    public LocalFiendPlanet? FiendPlanet {get;init;}
    [JsonIgnore] public LocalClassicRaidRun.Wave? FiendWave {get;init;}
    [JsonIgnore] public LocalBlackCrowEliteTeam? TraceTeam {get;init;}
    [JsonIgnore] public LocalCompanionTeam? Companions {get;init;}
    [JsonIgnore] public (byte X,byte Y)? OzmaEgoOrigin {get;init;}
    [JsonIgnore] public LocalRaidSquadEntry? RaidSquad {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool TitleGmKill {get;init;}
    public LocalDungeonDeathCommand? PendingSirocoDeath {get;init;}
    public LocalDungeonSummonState? NativeSummon { get; init; }
    public LocalCargoOwl? CargoOwl {get;init;}
    public ImmutableArray<LocalGmApcSpawn> GmApcs {get;init;}=[];
    public ushort ActorFirst { get; init; }=402;
    public byte RewardLevel { get; init; }
    // Native monster-drop tables select the party column from the entry party
    // size. Ordinary local runs are single-player; Oculus carries its armed
    // party size into the same run state.
    public byte PartyMemberCount { get; init; }=1;
    // 普通组队副本本局全部队员的 actor：客户端上报的击杀归属可以是任一队员。
    public ImmutableHashSet<ushort> PartyActors { get; init; }=ImmutableHashSet<ushort>.Empty;
    public long StartedAtTimestamp { get; init; }
    public ImmutableHashSet<ushort> DeadActors { get; init; }=ImmutableHashSet<ushort>.Empty;
    public ImmutableDictionary<ushort,LocalDungeonPendingCleanup> PendingBossCleanup {get;init;}=ImmutableDictionary<ushort,LocalDungeonPendingCleanup>.Empty;
    public ImmutableHashSet<(byte X,byte Y,uint Code)> DeadPassiveObjects { get; init; }=ImmutableHashSet<(byte,byte,uint)>.Empty;
    public ImmutableDictionary<uint,LocalDungeonGroundDrop> GroundDrops { get; init; }=ImmutableDictionary<uint,LocalDungeonGroundDrop>.Empty;
    public int NextGroundSlot { get; init; }=1;
    public ImmutableHashSet<(byte X,byte Y)> ClearedRooms { get; init; }=ImmutableHashSet<(byte,byte)>.Empty;
    public bool DungeonCleared { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public LocalSoloLesson? SoloLesson {get;init;}
    public bool SoloLessonInvalid {get;init;}
    [System.Text.Json.Serialization.JsonIgnore] public LocalSoloSkills? SoloSkills {get;init;}
    public LocalTutorialScene? TutorialScene {get;init;}
    public LocalRubyEntry? RubyEntry {get;init;}
    public LocalOculusPeriods? HopePeriod {get;init;}
    public LocalSirocoAttempt? SirocoAttempt {get;init;}
    public LocalAbaddonEntry? AbaddonEntry {get;init;}
    public LocalGriefEntry? GriefEntry {get;init;}
    public LocalGraveEntry? GraveEntry {get;init;}
    public LocalAbaddonRoomClock? AbaddonClock {get;init;}
    public byte AbaddonSymbols {get;init;}
    // Spirit Heaven starts its fixed timeout clock on the first committed room
    // load and advances once per changed remaining second. The clock never
    // creates a clear or reward fact; rank completion remains a separate
    // state protocol that this build does not synthesize without evidence.
    public long SpiritLoadedAtTimestamp {get;init;}
    public uint SpiritRemainingSeconds {get;init;}
    public bool SpiritTimedOut {get;init;}
    public long RubyViewWeek {get;init;}
    // One displayed snapshot per session, bounded by the native100-box list.
    public LocalRubyTreasury? RubyTreasureView {get;init;}
    public uint ClearElapsedMilliseconds { get; init; }
    public ImmutableArray<uint> MonsterExperienceTotals { get; init; }=[0,0,0,0];
    // Only runs crossing level 100 need a split. The reward basis remains the full committed amount.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonProficiencyKills? ProficiencyKills {get;init;}
    public LocalDungeonRoom? Room { get; init; }
    public LocalPlayerDeath? Death { get; init; }
    public uint DeathCycle { get; init; }
    public bool LastRevived { get; init; }
    public ImmutableHashSet<(byte X,byte Y)> Visited { get; init; }=ImmutableHashSet<(byte,byte)>.Empty;
    // Native START_MAP restores the client's cached scene after the first
    // confirmed load. A visit alone does not prove that the scene was created.
    public ImmutableHashSet<(byte X,byte Y)> InitializedRooms { get; init; }=ImmutableHashSet<(byte,byte)>.Empty;
    public bool InCinematicLayer { get; init; }
    public bool InCinematicPrelude { get; init; }
    // 结算和死亡电影可以交错。等待末层 C37 时战斗房仍然处于 Ready。
    public bool AwaitingEndingLoad { get; init; }
    public bool EndingActorRemoved { get; init; }
    internal string? PassiveClearReceiptKey {get;init;}
    public byte TransitionMode { get; init; }
    public ushort? LastLayerSequence { get; init; }
    public LocalDungeonMoveCommand? PendingWisdomLayer { get; init; }
    public ImmutableHashSet<(byte X,byte Y)> InitializedLayers { get; init; }=ImmutableHashSet<(byte,byte)>.Empty;
    public LocalDungeonRoom? Scene => InCinematicPrelude?(Room??Definition?.Start)?.CinematicPrelude:
        InCinematicLayer?(Room??Definition?.Start)?.CinematicLayer:Room??Definition?.Start;
    public bool CreateCurrentRoom => Scene is {} room && !(InCinematicLayer?InitializedLayers:InitializedRooms).Contains((room.X,room.Y));
    public bool Current(LocalAccountSnapshot account) => Owner == account.OwnerGuid && Epoch == account.Epoch
        && CharacterId == account.Selected?.Id && account.Phase == LocalEntryPhase.TownReady && Phase != LocalDungeonPhase.Idle;
}
public enum LocalDungeonStatus { SelectorOpened, EntryStarted, EntryReplay, RoomStarted, RoomReplay, Loaded, LoadReplay, Sync, Rejected, SelectorAcknowledged, EntryResumed, SceneControl, LayerDeferred, LayerSkipped, SpiritHeavenIdle, SpiritHeavenTick, SpiritHeavenTimeout, OperationHopeSelected }
public enum LocalDungeonRejection { None, FatigueUnavailable, LevelTooLow, ChallengeFameUnavailable, WisdomTicketUnavailable, MaterialUnavailable, DailyEntriesExhausted, WeeklyEntriesExhausted, WatcherGaugeUnavailable }
public sealed record LocalDungeonEntryPass(uint Item,uint Count,uint Stones=0);
public sealed record LocalDungeonEntryOptions(ImmutableArray<LocalDungeonEntryPass> Passes,
    ImmutableArray<uint> StoneItems,uint Stones=0,byte DailyLimit=0);
public static class LocalDungeonEntryMaterials
{
    public static int DaybreakExtra(LocalAssetsSnapshot assets,DateTimeOffset instant)
    {
        string prefix=$"daybreak-extra:{LocalProgressionRules.DayKey(instant)}:";
        return assets.Receipts.Count(row=>row.Key.StartsWith(prefix,StringComparison.Ordinal)&&row.Value.Result=="credited");
    }
    public static LocalAssetsSnapshot? Pay(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalDungeonDefinition definition)
        =>Pay(account,before,definition,out _);
    public static LocalAssetsSnapshot? Pay(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalDungeonDefinition definition,
        out LocalDungeonRejection rejection,DateTimeOffset? at=null)
    {
        rejection=LocalDungeonRejection.None;
        if(definition.EntryMaterialCount==0)return before;
        var instant=at??DateTimeOffset.UtcNow;
        long now=instant.ToUnixTimeSeconds();
        var items=LocalItemRules.All(before).Where(r=>r.Location==0&&!r.Attributes.Locked&&(r.Attributes.ExpiresAt is null||r.Attributes.ExpiresAt>now))
            .OrderBy(r=>r.Slot).ToLookup(r=>r.Template.TemplateId);
        var debits=new List<LocalAssetDebit>();
        var options=definition.EntryOptions;
        LocalRewardReceipt? receipt=null;
        if(LocalHarlemDaily.Mission(definition.Id))
        {
            receipt=LocalHarlemDaily.Read(before,instant).Admission(definition);
            if(receipt is null){rejection=LocalDungeonRejection.DailyEntriesExhausted;return null;}
        }
        if(options is {DailyLimit:>0})
        {
            string prefix=$"rift-entry:v1:{definition.Id}:{LocalProgressionRules.DayKey(instant)}:";
            int slot=1;
            while(before.Receipts.ContainsKey(prefix+slot))slot++;
            int extra=definition.Id==530?DaybreakExtra(before,instant):0;
            if(slot>options.DailyLimit+extra&&!LocalPlayPolicy.Current.UnlimitedEntries){rejection=LocalDungeonRejection.DailyEntriesExhausted;return null;}
            receipt=new(prefix+slot,definition.ResourceHash,"admitted");
        }
        if(LocalPlayPolicy.Current.FreeMaterials)return receipt is null?before:Commit();
        // Test each complete payment against the same snapshot. Missing stones must never consume a pass.
        if(options is not null)
            foreach(var pass in options.Passes)
                if(items.Contains(pass.Item)&&Plan(pass))return Commit();
        if(Plan(new(definition.EntryMaterialId,definition.EntryMaterialCount,options?.Stones??0)))return Commit();
        rejection=LocalDungeonRejection.MaterialUnavailable;
        return null;

        LocalAssetsSnapshot Commit()=>LocalAssetMutations.PlanChange(account,before,[..debits],[],new(),receipt);

        bool Plan(LocalDungeonEntryPass cost)
        {
            debits.Clear();
            if(cost.Count==0||Take(cost.Item,cost.Count)!=0)return false;
            uint remaining=cost.Stones;
            if(remaining==0)return true;
            foreach(uint stone in options!.StoneItems)
                if((remaining=Take(stone,remaining))==0)return true;
            return false;
        }
        uint Take(uint item,uint remaining)
        {
            foreach(var row in items[item])
            {
                uint count=Math.Min(row.Count,remaining);
                debits.Add(new(row.InstanceId,count,row));
                remaining-=count;
                if(remaining==0)break;
            }
            return remaining;
        }
    }
}
public sealed record LocalDungeonOutcome(LocalDungeonStatus Result, LocalAccountSnapshot Account,
    LocalDungeonState Run, bool Apply=false, string? Reason=null) : IModuleOutcome
{
    public bool RaidDeathRecovered {get;init;}
    public bool PrepareSelector {get;init;}
    public LocalDungeonRejection Rejection { get; init; }
    public byte? RequiredEntryLevel { get; init; }
    public uint RequiredEntryTickets { get; init; }
    public uint RequiredEntryDungeon { get; init; }
    public int RequiredWatcherGauge { get; init; }
    public byte SceneControlState { get; init; }
    public byte SceneControlKind { get; init; }
    public uint SpiritRemaining { get; init; }
    public LocalAssetsSnapshot? Assets { get; init; }
    public LocalDungeonActorSpace? ActorSpace { get; init; }
    public LocalOculusState? Oculus { get; init; }
    public LocalRaidState? ClassicAdmission { get; init; }
    public LocalOculusEntryCounts? OculusEntryCounts { get; init; }
    public string Status => Result.ToString();
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Apply)return [];
            ImmutableArray<IModuleState> changes=Assets is null?[Run]:[Account,Assets,Run];
            if(ActorSpace is not null)changes=changes.Add(ActorSpace);
            if(Oculus is not null)changes=changes.Add(Oculus);
            if(ClassicAdmission is not null)changes=changes.Add(ClassicAdmission);
            // Starting a new run ends the previous exit/retry qualification in
            // the same publication as the committed entry and actor range.
            if(Result is LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed)
                changes=changes.Add(LocalDungeonSettlementState.Empty).Add(LocalDungeonPendingConfirmationState.Empty);
            return changes;
        }
    }
}
public sealed record LocalDungeonSelectCommand(uint Target) : SessionCommand;
public sealed record LocalOperationHopeSelectCommand : SessionCommand;
// 由攻坚目录映射到世界里的真人小队签发，C16 不提供成员和队号。
public sealed record LocalRaidSquadEntry(uint Team,Guid Instance,byte Squad,ushort Leader,ImmutableHashSet<ushort> Members)
{
    public bool Matches(LocalRaidState raid,int count)=>Team==raid.Key&&Instance!=Guid.Empty&&Instance==raid.Instance
        &&Squad>0&&count is >=2 and <=4&&Members.Count==count&&Members.Contains(Leader)
        &&raid.PaidEntry==LocalRaid.Ticket(raid)
        &&(raid is {ValidClassic:true,Classic.Single:false} or {ValidSiroco:true,Siroco:{Single:false,Hard:false}}
            or {ValidOzma:true,Guide.Normal:true});
}
public sealed record LocalDungeonEnterCommand(uint Dungeon, bool NormalOptions, uint QuestHint, bool TrainingOptions=false) : SessionCommand
{
    public LocalRaidSquadEntry? RaidSquad {get;init;}
    public LocalSoloLesson? SoloLesson {get;init;}
    public LocalDungeonDefinition? AeternaEntry {get;init;}
    /// <summary>大司祭处的情侣副本，不经过选图界面。</summary>
    public LocalDungeonDefinition? CoupleEntry {get;init;}
    public LocalChannelState? ClassicArrival {get;init;}
    public byte Difficulty { get; init; }
    public ushort ChallengeStage {get;init;}
    public int PartySize {get;init;}=1;
}
public sealed record LocalDungeonLoadedCommand : SessionCommand
{
    public LocalBlackCrowEliteTeam? TraceTeam {get;init;}
    public LocalCompanionRoom? CompanionRoom {get;init;}
}
/// <summary>
/// 普通组队副本：队员跟随队长本次已开始的副本。复制队长的副本定义、种子与怪物编号段
/// （客户端之间按 actor 编号同步怪物），队员按自身疲劳扣费，进度与奖励各自独立
/// （同 115cn Cn115PartyRun：每名成员各持一份同源运行）。
/// </summary>
public sealed record LocalDungeonFollowCommand(LocalDungeonState Leader,byte PartyMemberCount,ImmutableHashSet<ushort> PartyActors) : SessionCommand;
/// <summary>队长本局的种子、怪物编号段和全队名单。半团本队员按它建立同源副本，其余状态仍是自己的。</summary>
public sealed record LocalPartyEntry(LocalDungeonState Leader,byte Count,ImmutableHashSet<ushort> Actors)
{
    public LocalDungeonState Share(LocalDungeonState own)=>own with {Seed=Leader.Seed,ActorFirst=Leader.ActorFirst,
        PartyMemberCount=Count,PartyActors=Actors};
}
/// <summary>组队副本开始后回写队长本局的队员集合与人数（掉落表按人数选列、击杀归属按队员校验）。</summary>
public sealed record LocalDungeonPartyRosterCommand(Guid RunId,byte PartyMemberCount,ImmutableHashSet<ushort> PartyActors) : SessionCommand;
public sealed record LocalDungeonSceneControlCommand(byte State,byte Kind) : SessionCommand;
public sealed record LocalDungeonMoveCommand(byte X,byte Y) : SessionCommand
{
    public bool Layer { get; init; }
    public bool PartyForwarded { get; init; }
    public ushort Sequence { get; init; }
    public (Guid Run,uint Map,byte X,byte Y)? ExpectedRoom {get;init;}
}
public sealed record LocalDungeonDrainWisdomLayerCommand(Guid RunId,ushort Sequence) : SessionCommand;
public static class LocalDungeonNavigation
{
    // PVF [sync named and boss] pairs for Memory Land.  The three named
    // encounters live in earlier rooms; after two are defeated, the final
    // room keeps only the corresponding Boss that remains.  Keep the native
    // actor slots in place and hide the other two slots so their old actor
    // identities cannot be reused for another drop.
    private static readonly ImmutableArray<(uint Named,uint Boss)> MemoryLandBossPairs=
        [(107002218,107002219),(107002220,107002221),(107002222,107002223)];

    private static bool MemoryLand(uint id)=>id==100000177;

    private static bool NamedBossDefeated(LocalDungeonState run,uint code)
    {
        if(run.Definition is not {} definition)return false;
        foreach(var room in OrderedRooms(definition))
        {
            if(room.X==definition.BossX&&room.Y==definition.BossY)continue;
            ushort first=ActorBase(run with {Room=room});
            for(int index=0;index<room.Monsters.Length;index++)
                if(room.Monsters[index].Code==code
                    &&run.DeadActors.Contains(checked((ushort)(first+index))))return true;
        }
        return false;
    }

    public static LocalDungeonRoom PrepareMemoryLandBossRoom(LocalDungeonState run,LocalDungeonRoom room)
    {
        if(run.Definition is not {} definition||!MemoryLand(definition.Id)
            ||room.X!=definition.BossX||room.Y!=definition.BossY)return room;
        // Synthetic/legacy definitions may expose the Memory Land dungeon id
        // without its three native boss pairs. Leave those resources untouched;
        // the one-survivor rule applies when the PVF actually declares the pair set.
        if(!room.Monsters.Any(monster=>MemoryLandBossPairs.Any(pair=>pair.Boss==monster.Code)))return room;
        var remaining=MemoryLandBossPairs.Where(pair=>!NamedBossDefeated(run,pair.Named)).ToArray();
        if(remaining.Length!=1)
            throw new InvalidDataException("Memory Land final Boss requires exactly two named Bosses defeated");
        uint selected=remaining[0].Boss;ushort first=ActorBase(run with {Room=room});
        int selectedIndex=-1;
        for(int index=0;index<room.Monsters.Length;index++)
            if(room.Monsters[index].Code==selected&&room.Monsters[index].Type==3&&!room.Monsters[index].Dummy)
            {selectedIndex=index;break;}
        if(selectedIndex<0)throw new InvalidDataException("Memory Land final Boss is absent from the PVF room");
        bool selectedAlreadyDead=run.DeadActors.Contains(checked((ushort)(first+selectedIndex)));
        var monsters=room.Monsters.Select((monster,index)=>
            monster.Type==3&&MemoryLandBossPairs.Any(pair=>pair.Boss==monster.Code)
                ?monster.Code==selected&&!selectedAlreadyDead?monster:new LocalDungeonMonster(0,1,0,false){Dummy=true}
                :monster).ToImmutableArray();
        return room with {Monsters=monsters};
    }

    public static IEnumerable<LocalDungeonRoom> Scenes(IEnumerable<LocalDungeonRoom> rooms)
    {
        foreach(var room in rooms)
        {
            yield return room;
            if(room.CinematicPrelude is {} prelude)yield return prelude;
            for(var layer=room.CinematicLayer;layer is not null;layer=layer.CinematicLayer)yield return layer;
        }
    }
    internal static bool ThroneFinale(LocalDungeonDefinition definition,LocalDungeonRoom room)
        =>definition.Id==100002482&&room is {MapId:100003309,CinematicLayer.MapId:100003347}
            &&definition.QuestConnections.Contains(12421);
    // 剧情可在同一格连续换三、四层。每层加载后成为当前房，下一层继续挂在它的 CinematicLayer 上。
    public static IEnumerable<LocalDungeonRoom> Stages(LocalDungeonRoom room)
    {
        for(var stage=room;stage is not null;stage=stage.CinematicLayer)yield return stage;
    }
    private static bool StageChain(LocalDungeonRoom room)
        =>Stages(room).Skip(1).All(stage=>stage.IndependentStage&&stage.X==room.X&&stage.Y==room.Y)
            &&Stages(room).Select(stage=>stage.MapId).Distinct().Count()==Stages(room).Count();
    private static bool StoryCast(LocalDungeonRoom room)
        =>room.CinematicLayer is {PresentationOnly:true} layer
            &&layer.Monsters.All(m=>!m.BlocksRoom&&m.Type==0&&m.AiScriptIndex is null);
    // 这三个 [clear map] 是沿途目标。只限制其后往首领的几间房，允许原路折返。
    // 3560 在本服也可以由父任务 3525 交付，不能要求先收到独立子任务的 C34。
    public static bool StoryObjectiveAllowsMove(LocalDungeonState run,LocalQuestState quests,LocalDungeonRoom destination)
    {
        if(run.Definition is not {} dungeon)return true;
        (ushort quest,uint map)=(dungeon.Id,destination.MapId) switch
        {
            (82,92250 or 92249 or 92251)=>((ushort)3560,92247U),
            (74,91938 or 91936 or 91937)=>((ushort)3649,91935U),
            (104,76649)=>((ushort)3753,76648U),
            _=>((ushort)0,0U)
        };
        if(quest==0||!dungeon.QuestConnections.Contains(quest))return true;
        return dungeon.Rooms.Any(room=>room.MapId==map&&run.ClearedRooms.Contains((room.X,room.Y)))
            &&(quests.Cleared.GetValueOrDefault(quest)!=0||quests.Active.GetValueOrDefault(quest) is {Remaining:[0]});
    }
    public static ImmutableArray<LocalDungeonRoom> OrderedRooms(LocalDungeonDefinition definition)
    {
        if(definition.Rooms.GroupBy(r=>(r.X,r.Y)).Any(g=>g.Count()!=1)
            || definition.Rooms.Any(r=>r.X==definition.Start.X&&r.Y==definition.Start.Y&&r!=definition.Start))
            throw new InvalidDataException("Dungeon room coordinates are ambiguous");
        var rooms=new[]{definition.Start}.Concat(definition.Rooms.Where(r=>r.X!=definition.Start.X||r.Y!=definition.Start.Y)
            .OrderBy(r=>r.Y).ThenBy(r=>r.X)).ToImmutableArray();
        // FFFF is a native sentinel; reserve it instead of wrapping a later
        // room's actors onto a previously allocated network key.
        var scenes=Scenes(rooms).ToArray();
        if(rooms.Any(r=>r.CinematicLayer is {} layer&&(layer.CinematicLayer is not null&&!StageChain(r)||layer.X!=r.X||layer.Y!=r.Y
                ||layer.MapId==r.MapId||!layer.Monsters.IsEmpty&&!LocalDungeonScriptTerminal.SharedAwakeningLayer(definition,r)&&!LocalNoireCinematic.SharedLayer(definition,r)
                    &&!LocalStoryBossLayer.SharedLayer(definition,r)&&!StoryCast(r)&&!LocalWisdomStory.CombatLayer(definition,r)
                    &&!(layer.SharedDestination&&rooms.Any(b=>b.MapId==layer.MapId&&definition.IsBossRoom(b)&&b.Monsters.SequenceEqual(layer.Monsters)))
                ||layer.Companions.Any(c=>c.CreditsPlayerKills))))
            throw new InvalidDataException("Cinematic layer must be a distinct noncombat scene in the same room");
        if(rooms.Length>256 || scenes.Any(r=>r.Monsters.Length+r.Companions.Length>byte.MaxValue
                ||r.Monsters.Any(m=>m.HellPhase!=0&&(definition.Id!=LocalWisdomRules.Dungeon||m.HellPhase is not (1 or 2 or 3 or 8)
                    ||m.AiScriptIndex is not null||m.NativeSpawnIndex is not null))
                ||r.Companions.Any(c=>c.Code==0||c.Level==0||c.Type!=5||c.ScriptIndex>=64)
                ||r.Monsters.Any(m=>m.AiScriptIndex is {} index&&(index>=64||m.Code==0||m.Level==0||m.Type is not (0 or 3)||!m.BlocksRoom))
                ||r.Monsters.Any(m=>m.NativeSpawnIndex is {} source&&(source<10000||source>=20000||m.AiScriptIndex is not null
                    ||m.Code==0||m.Level==0||m.Type>3||!m.BlocksRoom))
                ||r.Monsters.Where(m=>m.AiScriptIndex is not null).Select(m=>m.AiScriptIndex!.Value)
                    .Concat(r.Companions.Select(c=>c.ScriptIndex)).GroupBy(index=>index).Any(group=>group.Count()!=1))
            || scenes.Sum(r=>r.Monsters.Length+r.Companions.Length)>ushort.MaxValue-402)
            throw new InvalidDataException("Dungeon actor identity space is exhausted");
        return rooms;
    }
    public static LocalDungeonRoom Destination(LocalDungeonState run,byte x,byte y)
    {
        var room=run.Room??run.Definition?.Start??throw new InvalidDataException("Current room is missing");
        if(room.X==x&&room.Y==y)return room;
        if(room.CinematicLayer is {IndependentStage:true}&&!run.Definition!.IsBossRoom(room))
            throw new InvalidDataException("The story battle at the current coordinates is still pending");
        // A room with blockers needs a clear fact published with the permanent
        // death receipts. Native movement/report fields cannot mint that fact.
        if(LocalOzmaRun.ChariotTransfer(run,x,y))
        {
            uint targetMap=run.Definition!.Id==LocalOzmaRun.AlternateFork
                ?(x==1?400004356u:400004363u):(x==0?100002873u:100002875u);
            return OrderedRooms(run.Definition).SingleOrDefault(r=>r.X==x&&r.Y==y&&r.MapId==targetMap)
                ??throw new InvalidDataException("Ozma chariot destination is missing");
        }
        if(LocalOzmaRun.EgoWarp(run,x,y))
            return OrderedRooms(run.Definition!).SingleOrDefault(r=>r.X==x&&r.Y==y)
                ??throw new InvalidDataException("Ozma ego destination is missing");
        if(run.OzmaEgoOrigin!=null)throw new InvalidDataException("Ozma ego return must match its entry room");
        if(room.Monsters.Any(m=>m.BlocksRoom)&&!run.ClearedRooms.Contains((room.X,room.Y)))
            throw new InvalidDataException("The current room has uncommitted blocking spawns");
        if(run.Definition?.Hope is not null)return LocalOperationHope.Destination(run,x,y);
        if(run.Definition is {Id:8508} guild&&x==guild.BossX&&y==guild.BossY&&!LocalGuildDungeon.BothWards(run))
            throw new InvalidDataException("Both guild dungeon wards must be cleared");
        // 只有显式读取 [warp map condition] 的副本（深渊、黑鸦之境）才有传送边。
        if(run.Gate!=LocalOzmaGuide.Gate&&run.Definition!.Warps.Any(w=>w.SourceX==room.X&&w.SourceY==room.Y&&w.DestinationX==x&&w.DestinationY==y))
            return OrderedRooms(run.Definition).Single(r=>r.X==x&&r.Y==y);
        (int exit,int entry)=(x-room.X,y-room.Y) switch {(1,0)=>(1,4),(0,-1)=>(2,8),(-1,0)=>(4,1),(0,1)=>(8,2),_=>(0,0)};
        var target=OrderedRooms(run.Definition!).SingleOrDefault(r=>r.X==x&&r.Y==y);
        if(target is null||exit==0||(room.Gates&exit)==0||(target.Gates&entry)==0)throw new InvalidDataException("No connected ordinary room");
        if(target.CinematicLayer is {IndependentStage:true}&&!run.Definition!.IsBossRoom(target)
            &&run.InitializedLayers.Contains((x,y)))return Stages(target).Last();
        return target;
    }
    public static ushort ActorBase(LocalDungeonState run)
    {
        var room=run.Room??run.Definition!.Start;
        var rooms=OrderedRooms(run.Definition!);
        int offset=run.ActorFirst;
        if(offset<402 || (long)offset+Scenes(rooms).Sum(r=>r.Monsters.Length+r.Companions.Length)>ushort.MaxValue)
            throw new InvalidDataException("Dungeon run actor range is invalid");
        foreach(var item in rooms)
        {
            if(item.CinematicLayer?.CinematicLayer is not null)
            {
                int stageOffset=offset;
                foreach(var stage in Stages(item))
                {
                    if(stage.X==room.X&&stage.Y==room.Y&&stage.MapId==room.MapId)return checked((ushort)stageOffset);
                    stageOffset=checked(stageOffset+stage.Monsters.Length+stage.Companions.Length);
                }
                if(item.X==room.X&&item.Y==room.Y)return checked((ushort)offset);
                offset=stageOffset;continue;
            }
            int layerMonsters=LocalWisdomStory.CombatLayer(run.Definition,item)||StoryCast(item)
                ?item.CinematicLayer!.Monsters.Length:0;
            if(item.X==room.X&&item.Y==room.Y)return checked((ushort)(offset+
                (layerMonsters>0&&room.MapId==item.CinematicLayer!.MapId?item.Monsters.Length+item.Companions.Length:0)));
            // 死亡演出共享首领自身，其后的布景演员仍占独立编号。
            if(LocalStoryBossLayer.SharedLayer(run.Definition,item))layerMonsters=item.CinematicLayer!.Monsters.Length-1;
            offset=checked(offset+item.Monsters.Length+item.Companions.Length+(item.CinematicLayer?.Companions.Length??0)+layerMonsters);
        }
        throw new InvalidDataException("Room actor range is unavailable");
    }
    public static ushort SceneActorBase(LocalDungeonState run)
    {
        var room=run.Room??run.Definition!.Start;
        if(run.InCinematicLayer&&room.CinematicLayer is {SharedDestination:true} sharedStage)
            return ActorBase(run with {Room=run.Definition!.Rooms.Single(r=>r.MapId==sharedStage.MapId)});
        if(run.InCinematicLayer&&!run.InCinematicPrelude&&LocalStoryBossLayer.Binding(run.Definition,room) is {} shared)
            return checked((ushort)(ActorBase(run)+shared.Slot));
        return checked((ushort)(ActorBase(run)
            +(run.InCinematicLayer&&!LocalDungeonScriptTerminal.SharedAwakeningLayer(run.Definition,room)
                &&!LocalNoireCinematic.SharedLayer(run.Definition,room)
                ?(room.Monsters.Length+room.Companions.Length):0)));
    }
}

/// <summary>Transient run owned by the existing serial session. Town is the durable reconnect point;
/// entry and first room visits charge fatigue through the shared prepared asset transaction.</summary>
public sealed class LocalDungeonExecutor(ILocalEntryStore store, ILocalTownRoutes towns,
    ILocalDungeonCatalog catalog, ICommandExecutor entry,ILocalAssetsStore? assetsStore=null,
    ILocalQuestCatalog? quests=null,bool clientDelegatedCombat=false,ILocalDungeonLuckPolicy? luck=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if(command is LocalAbaddonViewCommand)
        {
            var owner=context.Snapshot.Get<LocalAccountSnapshot>()??throw new InvalidDataException("Abaddon view has no owner");
            if(assetsStore is null||!LocalEntryRules.Owns(owner,context.SessionId))throw new LocalEntryLeaseException();
            var history=await assetsStore.ReadAbaddonHistoryAsync(owner,token);long day=LocalAbaddonRules.Day(history,DateTimeOffset.UtcNow);
            return new("LocalAbaddon",new LocalAbaddonViewOutcome(history.Select(row=>LocalAbaddonRules.Progress(row,day)).ToImmutableArray()));
        }
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var run=context.Snapshot.Get<LocalDungeonState>() ?? LocalDungeonState.Empty;
        bool current=account is not null && run.Current(account);
        bool dungeonCommand=command is LocalDungeonSelectCommand or LocalOperationHopeSelectCommand or LocalDungeonEnterCommand or LocalDungeonFollowCommand or LocalDungeonPartyRosterCommand or LocalDungeonLoadedCommand or LocalDungeonMoveCommand or LocalDungeonSceneControlCommand or LocalDungeonDrainWisdomLayerCommand or LocalSpiritHeavenClockCommand;
        bool loading=current && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready;
        if (!dungeonCommand && !(loading && command is LocalTownSyncCommand or LocalPositionCommand or LocalMotionCommand))
            return await entry.ExecuteAsync(command,context,token);
        if(account?.Selected is not { } character || !LocalEntryRules.Owns(account,context.SessionId))
            throw new LocalEntryLeaseException();
        // Transient dungeon commands need the selected lease. Asset writes still validate the full facts in their transaction.
        var lease=await store.ReadSelectedLeaseAsync(context.SessionId,account.Epoch,token);
        token.ThrowIfCancellationRequested();
        if(lease!=(account.Phase,character.Id,character.Revision))
            throw new LocalEntryLeaseException();
        CommandEffect Result(LocalDungeonStatus status, LocalDungeonState state, bool apply=false, string? reason=null,LocalDungeonActorSpace? actorSpace=null,
            LocalDungeonRejection rejection=LocalDungeonRejection.None,byte? requiredEntryLevel=null,uint spiritRemaining=0)
            => new("LocalDungeon",new LocalDungeonOutcome(status,account,state,apply,reason){ActorSpace=actorSpace,Rejection=rejection,RequiredEntryLevel=requiredEntryLevel,SpiritRemaining=spiritRemaining});
        var channel=context.Snapshot.Get<LocalChannelState>();
        bool guide=channel is not null&&LocalRaid.IsLobby(channel.Kind);
        var team=guide?context.Snapshot.Get<LocalRaidState>():null;
        var classic=team?.ValidClassic==true?team.Classic:null;
        bool normalOzma=team?.Guide.Normal==true;
        bool siroco=team?.ValidSiroco==true;
        LocalDungeonDefinition? RaidMap(uint id,uint seed=0)=>classic!=null?
            catalog.ClassicRaidDungeon(id,classic.Single?(uint)classic.Branch:seed):siroco?catalog.SirocoDungeon(id,seed):normalOzma?catalog.OzmaNormalDungeon(id):catalog.OzmaGuideDungeon(id);
        if(guide)
        {
            // Neither a town selector nor a character's saved return point is a raid permission.
            var raid=team;
            if(raid is not {Timer:{Running:true} timer}
                ||(classic!=null?!LocalClassicRewards.InLobby(channel,classic):siroco?channel is not {Kind:LocalChannelKind.Siroco,Ready:true,Position:{Town:83,Area:2}}
                    :!raid.ValidOzma||channel is not {Kind:LocalChannelKind.Ozma,Ready:true,Position:{Town:98,Area:2}})
                ||command is LocalDungeonSelectCommand or LocalDungeonEnterCommand or LocalDungeonFollowCommand
                    &&(timer.Elapsed(TimeProvider.System)>=raid.Limit||raid.Guide.RetryPending(DateTimeOffset.UtcNow))
                ||!LocalRaid.Eligible(channel!.Kind,character)
                ||classic==null&&LocalRaid.EntryFlags(character).GetValueOrDefault(siroco?(ushort)12312:(ushort)12422)==0
                ||classic==null&&!siroco&&!normalOzma&&catalog.OzmaGuideDungeon(raid.Guide.Entrance)?.Id!=raid.Guide.Entrance
                ||command is LocalDungeonFollowCommand f&&(f.Leader.Gate!=raid.Gate||f.Leader.Definition is not {} followMap
                    ||!raid.Available(timer.Elapsed(TimeProvider.System)).Contains(followMap.Id)
                    ||f.Leader.RaidSquad is not {} squad||!squad.Matches(raid,f.PartyMemberCount)
                    ||squad.Leader!=f.Leader.CharacterId||!squad.Members.SetEquals(f.PartyActors)
                    ||!squad.Members.Contains(character.Id)||character.Id==squad.Leader)
                ||command is LocalDungeonEnterCommand e&&(!e.NormalOptions||!raid.Available(timer.Elapsed(TimeProvider.System)).Contains(e.Dungeon)
                    &&!(run.Phase==LocalDungeonPhase.Loading&&run.Definition?.Id==e.Dungeon&&classic?.Towers?.Visit==run.RunId)
                    ||e.PartySize>1&&(e.RaidSquad is not {} entering||!entering.Matches(raid,e.PartySize)||entering.Leader!=character.Id)
                    ||classic is {Prey:true,Towers:{} towers}&&(e.PartySize!=1||towers.Owner!=character.Id||raid.PaidEntry!=classic.Ticket)
                    ||classic is {Single:true}&&e.PartySize!=1
                    ||(classic!=null?e.Difficulty is not (0 or 2):siroco?e.Difficulty!=2:normalOzma?!LocalOzmaRun.NormalDifficulty(run,e):e.Difficulty!=0)||e.ChallengeStage!=0||e.QuestHint!=0)
                ||command is LocalDungeonSelectCommand {Target:>0} s&&!raid.Available(timer.Elapsed(TimeProvider.System)).Contains(s.Target)
                ||command is not (LocalDungeonSelectCommand or LocalDungeonFollowCommand or LocalDungeonEnterCommand {ClassicArrival:not null})&&(!current||run.Gate!=raid.Gate))
                return Result(LocalDungeonStatus.Rejected,run,reason:"Raid requires a running team and an unlocked map");
        }
        else if(command is LocalDungeonSelectCommand classicSelect&&LocalClassicRaidRun.IsMap(classicSelect.Target)
            ||command is LocalDungeonEnterCommand classicEnter&&LocalClassicRaidRun.IsMap(classicEnter.Dungeon)
            ||command is LocalDungeonSelectCommand {Target:var targetId}&&LocalSirocoRun.IsMap(targetId)
            ||command is LocalDungeonEnterCommand {Dungeon:var enterId}&&LocalSirocoRun.IsMap(enterId)
            ||command is LocalDungeonSelectCommand {Target:>=400001551 and <=400001555 or >=100000592 and <=100000612}
            or LocalDungeonEnterCommand {Dungeon:>=400001551 and <=400001555 or >=100000592 and <=100000612})
            return Result(LocalDungeonStatus.Rejected,run,reason:"Raid map is not a town dungeon");
        CommandEffect Unavailable(uint target,string reason)
        {
            byte? required=towns.DungeonGate(character.Town,character.Area) is {} gate
                ?catalog.MinimumEntryLevel(gate,target,character):null;
            bool tooLow=required is {} minimum && character.Level<minimum;
            return Result(LocalDungeonStatus.Rejected,run,reason:reason,
                rejection:tooLow?LocalDungeonRejection.LevelTooLow:LocalDungeonRejection.None,requiredEntryLevel:tooLow?required:null);
        }
        async ValueTask<CommandEffect> Selector(LocalDungeonStatus status,LocalDungeonState state,bool apply=false,uint target=0)
        {
            // Read-only feedback also covers the native target handshake, which
            // must not reopen NOTI27 or create an admission/fee transaction.
            uint required=0,guidance=LocalWisdomRules.IsWatcher(target)?target:LocalWisdomRules.Dungeon;
            if(state.Gate==LocalWisdomRules.Gate&&state.Permissions.Contains(guidance)&&assetsStore is not null)
            {
                LocalDungeonDefinition? preview=null;
                try{preview=catalog.GetForCharacter(state.Gate,guidance,character,0,[],0);}
                catch(InvalidDataException){/* Unavailable resources are not a material shortage. */}
                if(preview is {EntryTicketCount:>0})
                {
                    var selectorAssets=await assetsStore.ReadAssetsAsync(account,token);
                    if(!LocalWisdomRules.TryEntryDebits(selectorAssets,preview,out _))
                        required=preview.EntryTicketCount;
                }
            }
            return new("LocalDungeon",new LocalDungeonOutcome(status,account,state,apply){RequiredEntryTickets=required,RequiredEntryDungeon=guidance});
        }
        if(command is LocalDungeonDrainWisdomLayerCommand drain)
        {
            if(!current||run.RunId!=drain.RunId||run.PendingWisdomLayer is not {} pending||pending.Sequence!=drain.Sequence
                ||run.Phase!=LocalDungeonPhase.Ready||run.Room is not {} source)
                return Result(LocalDungeonStatus.LayerSkipped,run);
            if(LocalChaosStory.IsRoom(run.Definition,source))
            {
                // 两程都由当前场景第 0 行触发。下方 C45 再统一核对持久化收据。
                if(!run.DeadActors.Contains(LocalDungeonNavigation.SceneActorBase(run)))
                    return Result(LocalDungeonStatus.LayerSkipped,run);
            }
            else if(run.InCinematicLayer||(source.TransitionDeaths.IsEmpty
                    ?!LocalWisdomStory.Layer(run.Definition,source)||!run.ClearedRooms.Contains((source.X,source.Y))
                    :!LocalStoryDungeonRules.StageReady(run,source)))
                return Result(LocalDungeonStatus.LayerSkipped,run);
            command=pending;
        }
        bool wonStory=run.DungeonCleared&&run.Room is {} clearedRoom&&run.Definition is {} clearedDungeon
            &&clearedDungeon.IsBossRoom(clearedRoom)
            &&(LocalNoireCinematic.SharedLayer(clearedDungeon,clearedRoom)||LocalStoryBossLayer.SharedLayer(clearedDungeon,clearedRoom));
        if(dungeonCommand&&context.Snapshot.Get<LocalDungeonSettlementState>() is {} settlement&&settlement.Current(account,run))
        {
            // 剧情层清场和 C37 可能交错。当前结局已经加载时只重发 ACK，
            // 否则已结算分支会把重复 C37 当作加载失败而断开会话。
            if(command is LocalDungeonLoadedCommand&&settlement.ExitOption is null
                &&run is {Phase:LocalDungeonPhase.Ready,DungeonCleared:true,AwaitingEndingLoad:false}
                &&run.Definition is {QuestConnections.IsEmpty:false} story&&run.Scene is {} scene
                &&story.IsBossRoom(scene)&&!run.CreateCurrentRoom)
                return Result(LocalDungeonStatus.LoadReplay,run);
            // C117 可早于最后的 C45。结算后仅允许该房间的末场演出及加载确认。
            if(!wonStory||settlement.ExitOption is not null||command is not LocalDungeonMoveCommand {Layer:true}
                &&!(command is LocalDungeonLoadedCommand&&run.InCinematicLayer))
                return Result(LocalDungeonStatus.Rejected,run,reason:"The run is already in settlement");
        }
        if(loading && command is LocalTownSyncCommand)return Result(LocalDungeonStatus.Sync,run);
        if(loading && command is LocalPositionCommand or LocalMotionCommand)
            return new("LocalDungeonMotion",new LocalEntryOutcome(LocalEntryStatus.DungeonMotionObserved,account));
        if(account.Phase != LocalEntryPhase.TownReady)return Result(LocalDungeonStatus.Rejected,run,reason:"Character is not ready in town");
        if(context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)
            return Result(LocalDungeonStatus.Rejected,run,reason:"Awaiting the native town-position confirmation");
        switch(command)
        {
            case LocalDungeonSceneControlCommand control:
                // kind1 只同步当前角色已加载的开场演出；不能用场景消息代替加载确认或完成教程。
                bool tutorialControl=control.Kind==1 && run.Gate==LocalTutorialRules.Gate && run.RunId!=Guid.Empty
                    && run.Phase==LocalDungeonPhase.Ready && !run.CreateCurrentRoom
                    && character.Gameplay.Tutorial is {Completed:false} opening && run.Definition?.Id==opening.Dungeon;
                if(!loading||run.Scene is null||run.Death is not null||control.State>1
                    ||(control.Kind is not (0 or 3)&&!tutorialControl))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"No current scene or unsupported scene control");
                return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.SceneControl,account,run)
                    {SceneControlState=control.State,SceneControlKind=control.Kind});
            case LocalOperationHopeSelectCommand:
                // C1590 只刷新次数并确认当前选图。保留 C15 建立的许可，入场仍由 C16 提交。
                if(!current||run.Phase!=LocalDungeonPhase.Selecting||run.Gate!=LocalOperationHope.Gate
                    ||channel is {Kind:not LocalChannelKind.Town}||towns.DungeonGate(character.Town,character.Area)!=LocalOperationHope.Gate
                    ||!run.Permissions.Contains(LocalOperationHope.Dungeon)||!LocalOperationHope.Allowed(character)||assetsStore is null)
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Operation Hope is unavailable at this entrance");
                return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.OperationHopeSelected,account,run)
                    {Assets=await assetsStore.ReadAssetsAsync(account,token)});
            case LocalDungeonSelectCommand select:
                if(loading&&run.DungeonCleared&&run.Gate==LocalDarkDimension.Gate&&assetsStore is not null
                    &&LocalDarkDimension.Courtyard(run.Definition!.Id))
                {
                    if(select.Target!=0&&select.Target!=LocalDarkDimension.First&&select.Target!=run.Definition.Id+1)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Invalid courtyard target");
                    try{_=LocalDarkDimension.RequireClear(account,await assetsStore.ReadAssetsAsync(account,token),run);}
                    catch(InvalidDataException e){return Result(LocalDungeonStatus.Rejected,run,reason:e.Message);}
                    return Result(LocalDungeonStatus.SelectorAcknowledged,run);
                }
                if(loading&&run.DungeonCleared&&run.Gate==LocalSirocoChallenge.Gate&&assetsStore is not null)
                {
                    if(run.Definition!.Id==LocalSirocoChallenge.Last||select.Target!=0&&select.Target!=run.Definition.Id+1)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"No matching next Siroco challenge stage");
                    try{_=LocalSirocoChallenge.RequireClear(account,await assetsStore.ReadAssetsAsync(account,token),run);}
                    catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    return Result(LocalDungeonStatus.SelectorAcknowledged,run);
                }
                if(loading&&run.DungeonCleared&&LocalRubyCurse.Supported(run.Definition!.Id)&&assetsStore is not null)
                {
                    var rubyAssets=await assetsStore.ReadAssetsAsync(account,token);
                    try{_=LocalRubyCurse.RequireClear(account,rubyAssets,run);_=LocalRubyCurse.Next(rubyAssets,select.Target==0?9700:select.Target,DateTimeOffset.UtcNow);}
                    catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    return Result(LocalDungeonStatus.SelectorAcknowledged,run);
                }
                if(loading&&!normalOzma)return Result(LocalDungeonStatus.Rejected,run,reason:"A run is already active");
                int? gate=guide?team!.Gate:towns.DungeonGate(character.Town,character.Area);
                if(gate is null)return Result(LocalDungeonStatus.Rejected,run,reason:"Current area is not a supported dungeon gate");
                ImmutableArray<uint> permissions;
                if(guide)
                {
                    // C15 with no target opens the selector at the exit. C16 still has to
                    // match both this grant and the live board at the time of admission.
                    var raid=context.Snapshot.Get<LocalRaidState>()!;
                    int elapsed=raid.Timer!.Elapsed(TimeProvider.System);
                    // CH78 引导点选首图时 N5 还列出已解锁的塔；C16 后只发实际入场图。
                    permissions=raid.Available(elapsed)
                        .Where(id=>(select.Target==0||select.Target==id||raid is {ValidOzma:true,Guide.Normal:false})&&RaidMap(id) is not null
                            &&(!loading||raid.Guide.CanSwitch(run,id,elapsed)))
                        .ToImmutableArray();
                    if(permissions.IsEmpty)return Result(LocalDungeonStatus.Rejected,run,reason:"No open raid map");
                    // Keep ownership of the current room (including the death timer)
                    // until a successful C16 commits the actual transition.
                    if(loading)return Result(LocalDungeonStatus.SelectorOpened,run with {Permissions=permissions},true);
                }
                else
                {
                    permissions=catalog.AvailableForCharacter(gate.Value,character);
                    if(catalog.OrdinaryRoute(gate.Value) is {} sequence)
                    {
                        try
                        {
                            var next=assetsStore is null?null:sequence.Next(await assetsStore.ReadAssetsAsync(account,token),DateTimeOffset.UtcNow);
                            permissions=[..permissions.Where(id=>!sequence.Includes(id)||next?.Dungeon==id)];
                        }
                        catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                }
                if(select.Target!=0 && !permissions.Contains(select.Target))
                    return Unavailable(select.Target,"Target is not permitted by this gate and level");
                // The native target handshake continues directly to entry. Reopening
                // NOTI27 resets that prepared scene; retain only the existing grant.
                if(select.Target!=0 && current && run.Phase==LocalDungeonPhase.Selecting
                    && run.Gate==gate.Value && run.Permissions.Contains(select.Target))
                    return LocalWisdomRules.Supported(select.Target)
                        ?await Selector(LocalDungeonStatus.SelectorAcknowledged,run,target:select.Target)
                        :Result(LocalDungeonStatus.SelectorAcknowledged,run);
                var selector=new LocalDungeonState(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Selecting,gate.Value,permissions);
                if(gate==49&&assetsStore is not null&&character.Level>=95)
                    return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.SelectorOpened,account,selector,true)
                        {Assets=await assetsStore.ReadAssetsAsync(account,token)});
                if(gate==LocalRubyCurse.Gate&&assetsStore is not null)
                {
                    var rubyView=await assetsStore.ReadAssetsAsync(account,token);
                    var treasury=LocalRubyTreasure.Read(rubyView,DateTimeOffset.UtcNow);
                    selector=selector with {RubyViewWeek=treasury.Week,RubyTreasureView=treasury};
                    return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.SelectorOpened,account,selector,true){Assets=rubyView});
                }
                return await Selector(LocalDungeonStatus.SelectorOpened,selector,true,select.Target);
            case LocalDungeonEnterCommand enter:
                var sourceRun=run;
                LocalDungeonDefinition? soloArena=null;
                if(enter.SoloLesson is {} request)
                {
                    if(!clientDelegatedCombat||current||channel is {Kind:not LocalChannelKind.Town}||enter.PartySize!=1
                        ||account.Phase!=LocalEntryPhase.TownReady||enter.Dungeon!=request.Dungeon||enter.Difficulty!=2
                        ||quests is null||LocalSoloLessons.Bind(character,quests,request) is not {} lesson
                        ||catalog.SoloArena(request.Dungeon) is not {Tournament:not null} lessonMap)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Duel lesson is not available here");
                    soloArena=lessonMap;
                    run=new(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Selecting,16,[enter.Dungeon]){SoloLesson=lesson};
                    current=true;
                }
                uint? arrivalMaze=null;
                if(enter.ClassicArrival is {} arrival)
                {
                    // The landing belongs to this exact area transition. A manual selection wins any race.
                    if(current||classic is null||!ReferenceEquals(channel,arrival)||classic.Prey&&!classic.Single)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Classic raid arrival has changed");
                    if(!classic.Prey)
                    {
                        var encounter=classic.FiendEncounter(arrival.Position!.Area,team!.Timer!.Elapsed(TimeProvider.System));
                        if(encounter.Dungeon!=enter.Dungeon)
                            return Result(LocalDungeonStatus.Rejected,run,reason:"No matching Fiend War encounter in this area");
                        arrivalMaze=encounter.Maze;
                    }
                    run=new(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Selecting,classic.Gate,[enter.Dungeon]);
                    current=true;
                }
                if(enter.AeternaEntry is {} arena)
                {
                    if(current||arena.Aeterna is not {} encounter||!encounter.CanEnter(character,arena,enter))
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Invalid Aeterna encounter");
                    run=new(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Selecting,260+character.Area,[enter.Dungeon]);
                    current=true;
                }
                if(enter.CoupleEntry is not null)
                {
                    if(current)return Result(LocalDungeonStatus.Rejected,run,reason:"A dungeon run is already active");
                    run=new(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Selecting,0,[enter.Dungeon]);
                    current=true;
                }
                // 固定难度的委托不提供难度选择，兼容选图界面的默认值。
                if(run.Gate==201&&enter is {Dungeon:LocalNormalFiend.Dungeon,Difficulty:0})enter=enter with {Difficulty=2};
                if(enter.Difficulty==0&&enter.Dungeon is LocalCountedDungeon.Revelation or LocalCountedDungeon.WeeklyRift)
                    enter=enter with {Difficulty=1};
                if(enter.Difficulty==0&&(LocalCountedDungeon.Guild(enter.Dungeon)||catalog.OrdinaryRoute(run.Gate)?.Includes(enter.Dungeon)==true))
                    enter=enter with {Difficulty=2};
                if(run.Gate==LocalDarkDimension.Gate&&enter.Difficulty==0)
                    enter=enter with {Difficulty=(byte)(enter.Dungeon==LocalDarkDimension.Trace?1:4)};
                if(run.Gate==LocalOperationHope.Gate&&enter is {Dungeon:LocalOperationHope.Dungeon,Difficulty:0})
                    enter=enter with {Difficulty=LocalOperationHope.Difficulty};
                if(normalOzma)
                {
                    enter=enter with {Difficulty=4};
                    if(loading&&team!.Guide.CanSwitch(run,enter.Dungeon,team.Timer!.Elapsed(TimeProvider.System)))
                    {
                        if(run.Death is not null)
                        {
                            if(assetsStore is null)return Result(LocalDungeonStatus.Rejected,run,reason:"Missing raid recovery store");
                            var recovered=character.Gameplay.Progression with {Hp=checked((uint)character.Stats.Get("hp_max")),
                                Mp=checked((uint)character.Stats.Get("mp_max"))};
                            character=character with {Gameplay=character.Gameplay with {Progression=recovered}};
                        }
                        run=new(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Selecting,LocalOzmaGuide.Gate,[enter.Dungeon]);
                        loading=false;
                    }
                }
                if(!current&&context.Snapshot.Get<LocalDungeonSettlementState>() is
                    {ExitGate:LocalWisdomRules.Gate,ExitOption:0,WisdomRetry:{} retry} previous
                    &&previous.Exited(account,run)&&previous.RunId!=Guid.Empty&&retry.Matches(channel,character,enter))
                {
                    // Local only: rejected attempts retain Idle. A committed
                    // entry consumes the marker together with the new run.
                    run=new(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Selecting,LocalWisdomRules.Gate,[enter.Dungeon]);
                    current=true;
                }
                if(!current || (!enter.NormalOptions&&!enter.TrainingOptions) || !run.Permissions.Contains(enter.Dungeon))
                    return Unavailable(enter.Dungeon,"Unsupported options or no current selector permission");
                int collectionFame=context.Snapshot.Get<LocalCollectBoxState>()?.FameFor(account)??0;
                if(LocalFarmingDungeonRules.Challenge(enter.Dungeon)
                    && LocalFarmingDungeonRules.Fame(character)+collectionFame<LocalFarmingDungeonRules.ChallengeFameRequirement)
                    return Result(LocalDungeonStatus.Rejected,run,
                        reason:$"Challenge requires fame {LocalFarmingDungeonRules.ChallengeFameRequirement}",
                        rejection:LocalDungeonRejection.ChallengeFameUnavailable);
                bool rubyContinue=loading&&run.DungeonCleared&&LocalRubyCurse.Supported(run.Definition?.Id??0)
                    &&LocalRubyCurse.Supported(enter.Dungeon);
                bool sirocoContinue=loading&&run.DungeonCleared&&run.Gate==LocalSirocoChallenge.Gate
                    &&LocalSirocoChallenge.Supported(enter.Dungeon)&&enter.Dungeon==run.Definition!.Id+1;
                bool darkContinue=loading&&run.DungeonCleared&&run.Gate==LocalDarkDimension.Gate
                    &&LocalDarkDimension.Courtyard(run.Definition!.Id)&&LocalDarkDimension.Courtyard(enter.Dungeon);
                if(loading&&!rubyContinue&&!sirocoContinue&&!darkContinue)
                {
                    bool conflicting=run.Phase!=LocalDungeonPhase.Loading
                        ||(run.RequestedDungeon==0?run.Definition?.Id:run.RequestedDungeon)!=enter.Dungeon
                        ||run.Definition?.Difficulty!=enter.Difficulty
                        ||run.Definition.ChallengeStage!=enter.ChallengeStage;
                    if(conflicting)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Conflicting entry during an active run");
                    if(LocalWisdomRules.Supported(enter.Dungeon)&&assetsStore is not null)
                    {
                        try{LocalWisdomRules.RequireEntry(await assetsStore.ReadAssetsAsync(account,token),run);}
                        catch(Exception error) when(error is InvalidDataException or JsonException)
                        {return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                    if(LocalOperationHope.Supported(enter.Dungeon))
                    {
                        if(assetsStore is null||!LocalHopeAdmission.HasEntry(await assetsStore.ReadAssetsAsync(account,token),run))
                            return Result(LocalDungeonStatus.Rejected,run,reason:"Missing Operation Hope admission");
                    }
                    if(LocalStormLaneRules.Supported(enter.Dungeon)&&assetsStore is not null)
                    {
                        try{LocalStormLaneRules.RequireEntry(await assetsStore.ReadAssetsAsync(account,token),run);}
                        catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                    if(LocalRubyCurse.Supported(enter.Dungeon)&&assetsStore is not null)
                    {
                        try{LocalRubyCurse.RequireEntry(await assetsStore.ReadAssetsAsync(account,token),run);}
                        catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                    if(LocalAbaddonRules.Supported(enter.Dungeon)&&assetsStore is not null)
                    {
                        try{LocalAbaddonRules.RequireEntry(await assetsStore.ReadAssetsAsync(account,token),run);}
                        catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                    if(LocalGriefRules.Supported(run.Definition?.Id??0)&&assetsStore is not null)
                    {
                        try{LocalGriefRules.RequireEntry(await assetsStore.ReadAssetsAsync(account,token),run);}
                        catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                    if(LocalGraveRules.Supported(run.Definition?.Id??0)&&assetsStore is not null)
                    {
                        try{LocalGraveRules.RequireEntry(await assetsStore.ReadAssetsAsync(account,token),run);}
                        catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                    return Result(LocalDungeonStatus.EntryReplay,run);
                }
                if(!guide&&enter.AeternaEntry is null&&enter.CoupleEntry is null&&soloArena is null&&((run.Gate!=LocalTutorialRules.Gate && towns.DungeonGate(character.Town,character.Area)!=run.Gate)
                    ||!catalog.AvailableForCharacter(run.Gate,character).Contains(enter.Dungeon)))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"The current entrance or quest qualification changed after selection");
                uint hint=enter.QuestHint==uint.MaxValue?0:enter.QuestHint;
                var eligible=guide||quests is null?ImmutableArray<ushort>.Empty:character.Gameplay.Quests.Active.Keys
                    .Where(id=>character.Gameplay.Quests.Cleared.GetValueOrDefault(id)==0
                        &&quests.Get(id) is {} quest&&catalog.IsQuestDestination(run.Gate,enter.Dungeon,quest)
                        &&LocalQuestsRules.IsCurrentDungeonCandidate(character,quest,quests)).Order().ToImmutableArray();
                if(hint>ushort.MaxValue)
                    return Result(LocalDungeonStatus.Rejected,run,reason:"The quest hint exceeds the supported quest identity range");
                // The native ordinary-entry writer infers this preference from
                // its local quest objects, which may include an unaccepted or
                // stale task. Only server-qualified tasks may select a maze;
                // an unrelated preference must not block ordinary entry.
                if(hint!=0&&!eligible.Contains((ushort)hint))hint=0;
                LocalDungeonDefinition? definition;
                uint seed=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
                uint selectedDungeon=enter.Dungeon;
                if(run.Gate==LocalDarkDimension.Gate)
                {
                    if(assetsStore is null||!enter.NormalOptions||enter.PartySize>1)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Dark Dimension requires solo admission");
                    try
                    {
                        if(darkContinue)_=LocalDarkDimension.RequireClear(account,await assetsStore.ReadAssetsAsync(account,token),run);
                        var history=await assetsStore.ReadAbaddonHistoryAsync(account,token);
                        selectedDungeon=LocalDarkDimension.Read(history,character.Id,DateTimeOffset.UtcNow).Resolve(enter.Dungeon);
                    }
                    catch(InvalidDataException e){return Result(LocalDungeonStatus.Rejected,run,reason:e.Message);}
                }
                LocalAssetsSnapshot? stormAssets=null;
                LocalAssetsSnapshot? rubyAssetsEntry=null;
                LocalAssetsSnapshot? griefAssets=null;
                LocalAbaddonHistory? griefHistory=null;
                LocalGriefPlan? griefPlan=null;
                LocalAssetsSnapshot? graveAssets=null;
                LocalAbaddonHistory? graveHistory=null;
                ImmutableArray<LocalAbaddonHistory> graveHistories=[];
                LocalGravePlan? gravePlan=null;
                int graveFloor=0;
                Guid nextRunId=Guid.NewGuid();
                LocalSirocoAttempt? sirocoAttempt=null;
                LocalAssetsSnapshot? sirocoAssets=null;
                ushort sirocoCost=0;
                if(LocalSirocoChallenge.Supported(enter.Dungeon))
                {
                    if(assetsStore is null||run.Gate!=LocalSirocoChallenge.Gate||!enter.NormalOptions
                        ||enter.PartySize!=1||enter.Difficulty!=2||enter.ChallengeStage!=0||enter.QuestHint!=0)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Siroco challenge requires solo fixed-difficulty admission");
                    if(LocalFarmingDungeonRules.Fame(character)+collectionFame<LocalSirocoChallenge.Fame)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Siroco challenge requires fame 13284",
                            rejection:LocalDungeonRejection.ChallengeFameUnavailable);
                    sirocoAssets=await assetsStore.ReadAssetsAsync(account,token);
                    try
                    {
                        if(sirocoContinue)_=LocalSirocoChallenge.RequireClear(account,sirocoAssets,run);
                        var history=enter.Dungeon==LocalSirocoChallenge.First?await assetsStore.ReadAbaddonHistoryAsync(account,token):[];
                        (sirocoAttempt,sirocoCost)=LocalSirocoChallenge.Plan(sirocoAssets,history,enter.Dungeon,nextRunId,DateTimeOffset.UtcNow);
                    }
                    catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                }
                if(LocalRubyCurse.Supported(enter.Dungeon))
                {
                    if(assetsStore is null||run.Gate!=LocalRubyCurse.Gate||!LocalRubyCurse.Allowed(character)||enter.Difficulty!=2)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Ruby requires its qualified durable fixed-difficulty entrance");
                    rubyAssetsEntry=await assetsStore.ReadAssetsAsync(account,token);
                    try
                    {
                        if(rubyContinue)_=LocalRubyCurse.RequireClear(account,rubyAssetsEntry,run);
                        selectedDungeon=LocalRubyCurse.Next(rubyAssetsEntry,enter.Dungeon,DateTimeOffset.UtcNow);
                    }
                    catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                }
                if(LocalStormLaneRules.Supported(enter.Dungeon))
                {
                    if(assetsStore is null||run.Gate!=LocalStormLaneRules.Gate||!LocalStormLaneRules.Allowed(character)||enter.Difficulty!=4)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Storm Lane requires its qualified durable fixed-difficulty entrance");
                    stormAssets=await assetsStore.ReadAssetsAsync(account,token);
                    try
                    {
                        var stormRoute=catalog.GetForCharacter(run.Gate,enter.Dungeon,character,0,[],enter.Difficulty)
                            ??throw new InvalidDataException("Storm Lane route is unavailable");
                        selectedDungeon=LocalStormLaneRules.Choose(catalog.AvailableForCharacter(run.Gate,character)
                            .Where(run.Permissions.Contains).ToImmutableArray(),stormAssets,seed,stormRoute.StormHiddenRate);
                    }
                    catch(Exception error) when(error is InvalidDataException or JsonException)
                    {return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                }
                if(LocalGriefRules.Supported(enter.Dungeon))
                {
                    if(assetsStore is null||run.Gate!=LocalGriefRules.Gate||!LocalGriefRules.Allowed(character,enter.Dungeon)
                        ||enter.Difficulty!=0||enter.ChallengeStage!=0)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Grief tower requires its qualified solo entrance");
                    griefAssets=await assetsStore.ReadAssetsAsync(account,token);
                    try
                    {
                        var allHistory=await assetsStore.ReadAbaddonHistoryAsync(account,token);
                        griefHistory=allHistory.SingleOrDefault(row=>row.Character==character.Id)
                            ??throw new InvalidDataException("Grief tower history is absent for the selected character");
                        selectedDungeon=LocalGriefRules.Dungeon(LocalGriefRules.NextFloor(griefHistory));
                    }
                    catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                }
                if(LocalGraveRules.Supported(enter.Dungeon))
                {
                    if(assetsStore is null||run.Gate!=LocalGraveRules.Gate||!LocalGraveRules.Allowed(character)
                        ||enter.Difficulty!=LocalGraveRules.Difficulty||enter.ChallengeStage!=0)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Grave tower requires its qualified solo entrance");
                    graveAssets=await assetsStore.ReadAssetsAsync(account,token);
                    try
                    {
                        graveHistories=await assetsStore.ReadAbaddonHistoryAsync(account,token);
                        graveHistory=graveHistories.SingleOrDefault(row=>row.Character==character.Id)
                            ??throw new InvalidDataException("Grave tower history is absent for the selected character");
                        graveFloor=LocalGraveRules.NextFloor(graveHistory);
                    }
                    catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                }
                bool doubleEpic=LocalWisdomPotionRules.Applies(character.Gameplay,selectedDungeon,enter.PartySize,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                uint pursuit=LocalWisdomPotionRules.PursuitBonus(character.Gameplay,selectedDungeon,enter.PartySize,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                LocalWisdomBuff buff=default;
                if(LocalFestivalCalendar.Active(2585)&&selectedDungeon is LocalWisdomRules.Dungeon or LocalWisdomRules.Watcher&&assetsStore is ILocalWiseDnfLifeStore exploration)
                    try{buff=LocalWiseDnfLifeRules.EntryBuff(await exploration.ReadWiseDnfLifeAsync(account,token),character.Job);}
                    catch(InvalidDataException){/* 活动存档不可用时按没有增益进图。 */}
                LocalClassicRaidRun.Wave? enemy=null;
                if(classic is {Prey:false,Single:false})
                {
                    int elapsed=team!.Timer!.Elapsed(TimeProvider.System);
                    classic=classic.Advance(elapsed);
                    enemy=classic.Forces.FirstOrDefault(w=>w.Area==LocalClassicRaidRun.FiendArea(selectedDungeon));
                    if(enemy!=null&&enemy.Visit!=Guid.Empty||arrivalMaze!=null&&enemy==null)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Fiend War encounter has changed");
                    if(enemy!=null)arrivalMaze=(uint)(enemy.Kind-1);
                }
                try{definition=soloArena??enter.AeternaEntry??enter.CoupleEntry??(guide?RaidMap(selectedDungeon,arrivalMaze??seed):catalog.GetForCharacter(run.Gate,selectedDungeon,character,hint,eligible,enter.Difficulty,seed,enter.ChallengeStage,doubleEpic,buff,pursuit));}
                catch(InvalidDataException ex){return Result(LocalDungeonStatus.Rejected,run,reason:ex.Message);}
                if(definition is null)return Result(LocalDungeonStatus.Rejected,run,reason:"No ordinary PVF maze is available");
                if(LocalCountedDungeon.UsesLimit(definition.Id)&&assetsStore is null)
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Dedicated dungeon entry history is unavailable");
                if(catalog.OrdinaryRoute(run.Gate) is {} route&&route.Includes(definition.Id))
                {
                    try
                    {
                        if(assetsStore is null||route.Next(await assetsStore.ReadAssetsAsync(account,token),DateTimeOffset.UtcNow) is not {} stage
                            ||stage.Dungeon!=definition.Id)
                            return Result(LocalDungeonStatus.Rejected,run,reason:"Ordinary dungeon stage is not available");
                        definition=definition with {LegacyStage=stage};
                    }
                    catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                }
                if(classic!=null)definition=definition with {ClassicReward=catalog.ClassicPrize(classic.Prey,classic.Single)};
                // 希洛克目录的基础定义供单人使用，只给已验证的普通攻坚小队扩展本局容量。
                if(siroco&&enter.PartySize>1)definition=definition with {PartyLimit=4};
                if(definition.PartyLimit>0&&enter.PartySize>definition.PartyLimit)
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Party exceeds the PVF dungeon limit");
                if(graveHistory is not null)
                {
                    definition=catalog.GraveFloor(graveFloor);
                    if(definition is null||definition.Id!=LocalGraveRules.Dungeon||definition.GraveFloor!=graveFloor)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Grave tower floor resource is unavailable");
                }
                if(siroco&&LocalSirocoRun.RewardMap(selectedDungeon)&&definition.SirocoRewards?.Dungeon!=selectedDungeon)
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Missing Siroco reward resources");
                if(guide&&LocalOzmaRun.StageReward(selectedDungeon)
                    &&(definition.OzmaRewards is not {} reward||reward.Dungeon!=selectedDungeon||reward.ResourceHash.Length!=64))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Missing guide reward resources");
                if(guide&&definition is not {EntryFatigueCost:0,RoomFatigueCost:0,DisableExperience:true,DisableDrops:true,DisableClearReward:true,UsesOrdinaryRewards:false})
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Invalid guide reward or fatigue policy");
                if(LocalWisdomRules.Supported(definition.Id)&&assetsStore is null)
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Wisdom requires the durable ticket and fatigue transaction");
                if(LocalOperationHope.Supported(enter.Dungeon)&&(assetsStore is null||run.Gate!=LocalOperationHope.Gate
                    ||definition.Hope is null||!LocalOperationHope.Allowed(character)||enter.Difficulty!=LocalOperationHope.Difficulty))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Operation Hope requires its qualified PVF entrance");
                if(LocalAbaddonRules.Supported(enter.Dungeon)
                    &&(assetsStore is null||!definition.Abaddon||!LocalAbaddonRules.Allowed(character,enter.Dungeon)))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Abaddon requires its durable qualified solo entrance");
                if(definition.SelectEnterDifficulty(hint,enter.Difficulty) is not {} difficultyDefinition)
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Requested difficulty differs from the frozen PVF dungeon");
                definition=difficultyDefinition;
                if(enter.ChallengeStage!=definition.ChallengeStage)return Result(LocalDungeonStatus.Rejected,run,reason:"Requested challenge stage differs from the frozen PVF dungeon");
                if(definition.Id!=selectedDungeon||!definition.QuestConnections.IsEmpty&&!definition.QuestConnections.Any(eligible.Contains))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"The selected maze has no current accepted quest qualification");
                if(griefHistory is not null&&griefAssets is not null)
                {
                    if(definition.GriefFloor==0||!LocalGriefRules.Supported(enter.Dungeon))
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Grief tower floor resource is unavailable");
                    try{griefPlan=LocalGriefRules.Plan(griefAssets,griefHistory,character,nextRunId,enter.Dungeon,seed,definition,DateTimeOffset.UtcNow);}
                    catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                }
                if(graveHistory is not null&&graveAssets is not null)
                {
                    try{gravePlan=LocalGraveRules.Plan(graveAssets,graveHistories,graveHistory,character,nextRunId,enter.Dungeon,seed,definition,DateTimeOffset.UtcNow);}
                    catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                }
                if(definition.Tournament is not null)
                {
                    try{definition=LocalTournamentRules.Freeze(definition,seed,run.SoloLesson);}
                    catch(InvalidDataException ex){return Result(LocalDungeonStatus.Rejected,run,reason:ex.Message);}
                }
                if(clientDelegatedCombat&&enter.PartySize==1&&enter.QuestHint==0&&assetsStore is ILocalJoustHuntStore hunt)
                    definition=await LocalJoustHunt.EnterAsync(hunt,account,definition,seed,token);
                (ushort First,LocalDungeonActorSpace Next) allocation;
                try{allocation=(context.Snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId)).Reserve(context.SessionId,definition);}
                catch(InvalidDataException ex){return Result(LocalDungeonStatus.Rejected,run,reason:ex.Message);}
                // The hint chooses among server-qualified resource branches;
                // it never creates acceptance or bypasses selector permission.
                var started=run with {Policy=LocalPlayPolicy.Current,PcRoomExpPercent=LocalPcRoomRules.ExpPercent,Phase=LocalDungeonPhase.Loading,Definition=definition,RunId=nextRunId,ActorFirst=allocation.First,
                    RewardLevel=character.Level,StartedAtTimestamp=Stopwatch.GetTimestamp(),DeadActors=ImmutableHashSet<ushort>.Empty,
                    DeadPassiveObjects=ImmutableHashSet<(byte,byte,uint)>.Empty,PassiveClearReceiptKey=null,
                    ClearedRooms=ImmutableHashSet<(byte,byte)>.Empty,DungeonCleared=false,TitleGmKill=false,TutorialScene=null,ClearElapsedMilliseconds=0,MonsterExperienceTotals=[0,0,0,0],ProficiencyKills=null,
                    Room=definition.Start,Visited=ImmutableHashSet.Create((definition.Start.X,definition.Start.Y)),InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty,
                    InCinematicLayer=false,InCinematicPrelude=false,AwaitingEndingLoad=false,EndingActorRemoved=false,TransitionMode=0,LastLayerSequence=null,PendingWisdomLayer=null,InitializedLayers=ImmutableHashSet<(byte,byte)>.Empty,
                    Seed=seed,RequestedDungeon=enter.Dungeon,HopePeriod=null,RubyEntry=null,AbaddonEntry=null,GriefEntry=null,GraveEntry=null,AbaddonClock=null,AbaddonSymbols=0,
                    SpiritLoadedAtTimestamp=0,SpiritRemainingSeconds=0,SpiritTimedOut=false,SirocoAttempt=sirocoAttempt,TraceTeam=null,
                    Companions=null,RaidSquad=enter.RaidSquad};
                started=LocalWeddingTrial.Bind(character,started,enter.PartySize,quests);
                // 入图后的 N5 只保留实际地图，后续 C15 才会为出口准备新目标。
                if(normalOzma)started=started with {Permissions=[definition.Id]};
                if(sirocoAttempt is not null)started=started with {DeathCycle=0,LastRevived=false};
                if(griefPlan is not null)started=started with {GriefEntry=griefPlan.Entry};
                if(gravePlan is not null)started=started with {GraveEntry=gravePlan.Entry};
                if(rubyAssetsEntry is not null)started=started with {RubyEntry=LocalRubyCurse.CreateEntry(rubyAssetsEntry,started)};
                if(assetsStore is not null)
                {
                    if(!character.Gameplay.Initialized || character.Gameplay.Progression.Hp==0)return Result(LocalDungeonStatus.Rejected,run,reason:"Player profile is unavailable or dead");
                    LocalAssetsSnapshot? abaddonAssets=null;
                    if(definition.Abaddon)
                    {
                        abaddonAssets=await assetsStore.ReadAssetsAsync(account,token);
                        var history=await assetsStore.ReadAbaddonHistoryAsync(account,token);
                        try{started=started with {AbaddonEntry=LocalAbaddonRules.Plan(account,abaddonAssets,started,history,DateTimeOffset.UtcNow)};}
                        catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                    var assets=sirocoAssets??abaddonAssets??rubyAssetsEntry??stormAssets??griefAssets??graveAssets??context.Snapshot.Get<LocalAssetsSnapshot>();
                    if(assets is null||!assets.Current(account))assets=await assetsStore.ReadAssetsAsync(account,token);
                    started=started with {BurningFatigue=!guide&&definition.Tournament is null&&LocalBurningFatigueRules.Active(character,assets,definition)};
                    LocalProgressionState progress;
                    try
                    {
                        progress=character.Gameplay.Progression;
                        if(definition.Tournament is null)
                        {
                            var now=DateTimeOffset.UtcNow;
                            progress=LocalProgressionRules.RefreshFatigue(progress,now);
                            ushort cost=sirocoAttempt is null?started.AbaddonEntry?.Fatigue??definition.EntryFatigueCost:sirocoCost;
                            cost=LocalBurningFatigueRules.Cost(started,cost);
                            if(LocalPlayPolicy.Current.FatigueCost(cost)!=0&&(progress.Fatigue==0||LocalPlayPolicy.Current.FatigueCost(run.Gate==LocalDarkDimension.Gate?cost:sirocoCost)>progress.Fatigue))return Result(LocalDungeonStatus.Rejected,run,
                                reason:"No fatigue available for a new dungeon",rejection:LocalDungeonRejection.FatigueUnavailable);
                            progress=LocalProgressionRules.ChargeFatigue(progress,now,true,cost:cost,
                                luck:definition.AllowsOrdinaryMonsterDrops?luck:null);
                        }
                    }
                    catch(InvalidDataException ex){return Result(LocalDungeonStatus.Rejected,run,reason:ex.Message);}
                    var next=character with {Gameplay=character.Gameplay with {Progression=progress}};
                    var nextAssets=LocalDungeonEntryMaterials.Pay(account,assets,definition,out var paymentFailure);
                    if(nextAssets is null)return Result(LocalDungeonStatus.Rejected,run,reason:paymentFailure.ToString(),rejection:paymentFailure);
                    if(LocalCountedDungeon.UsesLimit(definition.Id))
                    {
                        var history=LocalCountedDungeon.Guild(definition.Id)?ImmutableArray<LocalAbaddonHistory>.Empty:
                            await assetsStore.ReadAbaddonHistoryAsync(account,token);
                        try
                        {
                            var denied=LocalCountedDungeon.Check(definition.Id,assets,history,DateTimeOffset.UtcNow,started.RunId,out var admission);
                            if(denied!=LocalDungeonRejection.None)return Result(LocalDungeonStatus.Rejected,run,reason:denied.ToString(),rejection:denied);
                            nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),admission,next);
                        }
                        catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                    if(definition.Hope is not null)
                    {
                        var rejection=LocalHopeAdmission.Enter(account,assets,next,DateTimeOffset.UtcNow,ref started,out nextAssets);
                        if(rejection!=LocalDungeonRejection.None)
                            return Result(LocalDungeonStatus.Rejected,run,reason:rejection.ToString(),rejection:rejection);
                    }
                    if(sirocoAttempt is not null&&sirocoCost!=0)
                        nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
                            new(sirocoAttempt.Key,sirocoAttempt.Id.ToString("N"),"admitted"),next);
                    if(started.AbaddonEntry is {} abaddonAdmission)
                        nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
                            new(LocalAbaddonRules.EntryKey(started.RunId),JsonSerializer.Serialize(abaddonAdmission),"admitted"),next);
                    if(started.GriefEntry is {} griefAdmission&&griefPlan is not null)
                        nextAssets=LocalAssetMutations.PlanChange(account,assets,griefPlan.Debits,[],new(),
                            new(LocalGriefRules.EntryKey(started.RunId),JsonSerializer.Serialize(griefAdmission),"admitted"),next);
                    if(started.GraveEntry is {} graveAdmission&&gravePlan is not null)
                        nextAssets=LocalAssetMutations.PlanChange(account,assets,gravePlan.Debits,[],new(),
                            new(LocalGraveRules.EntryKey(started.RunId),JsonSerializer.Serialize(graveAdmission),"admitted"),next);
                    if(started.RubyEntry is not null)
                        nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
                            new(LocalRubyCurse.EntryKey(started.RunId),JsonSerializer.Serialize(started.RubyEntry),"admitted"),next);
                    if(stormAssets is not null)
                        nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
                            new(LocalStormLaneRules.EntryKey(started.RunId),JsonSerializer.Serialize(new LocalStormLaneEntryInput(
                                LocalStormLaneRules.Policy,character.Id,started.RunId,enter.Dungeon,definition.Id,seed,definition.ResourceHash)),"admitted"),next);
                    if(LocalWisdomRules.Supported(definition.Id))
                    {
                        try
                        {
                            LocalWisdomRules.Validate(definition.WisdomReward??throw new InvalidDataException("Wisdom outcome is absent"));
                            if(definition.WisdomReward.DoubleEpic!=doubleEpic||definition.WisdomReward.Buff!=buff||definition.WisdomReward.PursuitBonus!=pursuit)
                                throw new InvalidDataException("Wisdom roll differs from the admitted potion state");
                            if(progress.WatcherGauge<definition.WatcherGaugeCost)
                                return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,run,
                                    Reason:"Not enough watcher gauge for End Guide entry")
                                    {Rejection=LocalDungeonRejection.WatcherGaugeUnavailable,RequiredWatcherGauge=definition.WatcherGaugeCost});
                            if(!LocalWisdomRules.TryEntryDebits(assets,definition,out var debits))
                                return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,run,
                                    Reason:"Not enough time guide stones for Wisdom entry")
                                    {Rejection=LocalDungeonRejection.WisdomTicketUnavailable,RequiredEntryTickets=definition.EntryTicketCount,RequiredEntryDungeon=definition.Id});
                            if(definition.WatcherGaugeCost>0)
                                next=next with {Gameplay=next.Gameplay with {Progression=progress with {WatcherGauge=progress.WatcherGauge-definition.WatcherGaugeCost}}};
                            if(pursuit!=0)next=next with {Gameplay=LocalWisdomPotionRules.SpendPursuit(next.Gameplay,definition.Id)};
                            if(doubleEpic)next=next with {Gameplay=LocalWisdomPotionRules.SpendEntry(next.Gameplay)};
                            string input=JsonSerializer.Serialize(new LocalWisdomEntryInput(LocalWisdomRules.Policy,account.OwnerGuid,account.Epoch,character.Id,
                                started.RunId,definition.Id,definition.ResourceHash,definition.ResourceVariant,definition.Difficulty,definition.EntryTicketCount,
                                started.Seed,definition.WisdomReward,debits){Free=debits.IsEmpty,WatcherGaugeCost=definition.WatcherGaugeCost});
                            nextAssets=LocalAssetMutations.PlanChange(account,assets,debits,[],new(),
                                new($"wisdom-entry:{started.RunId:N}",input,"admitted"),next);
                        }
                        catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                    LocalRaidState? classicAdmission=null;
                    if(classic is {Prey:true}&&classic.Cleared.Contains(definition.Id))
                    {
                        classicAdmission=LocalPreyTowers.Enter(team!,character.Id,enter.PartySize,definition.Id,started.RunId,
                            team!.Timer!.Elapsed(TimeProvider.System));
                        if(classicAdmission is null)return Result(LocalDungeonStatus.Rejected,run,reason:"No pending Prey reinforcement");
                    }
                    if(enemy!=null)
                    {
                        int elapsed=team!.Timer!.Elapsed(TimeProvider.System);
                        if(elapsed>=enemy.End||definition.ClassicReward?.FieldSeconds.GetValueOrDefault(definition.Id) is not (>0 and var seconds))
                            return Result(LocalDungeonStatus.Rejected,run,reason:"Fiend War wave moved or has no battle limit");
                        var battle=enemy with {Visit=started.RunId,End=elapsed+seconds,BattleSeconds=seconds};
                        started=started with {FiendWave=battle};
                        classicAdmission=team with {Classic=classic!.Engage(battle)};
                    }
                    if(team is not null)next=LocalTitleDungeon.EnterRaid(next,team,started);
                    if(started.SoloLesson is null)next=LocalDungeonEntryQuests.Apply(next,quests,definition.Id,definition.Difficulty,started.Seed,DateTimeOffset.UtcNow);
                    var write=await assetsStore.PrepareDungeonTransitionAsync(account,assets,next,nextAssets,token);
                    try{LocalPreparedGameplayProof.Validate(write,account,assets,next,nextAssets);return new("LocalDungeon",Prepared:new EntryPrepared(write,started,LocalDungeonStatus.EntryStarted,account,assets,sourceRun,allocation.Next,classicAdmission));}catch{write.Dispose();throw;}
                }
                return Result(LocalDungeonStatus.EntryStarted,started,true,actorSpace:allocation.Next);
            case LocalDungeonPartyRosterCommand roster:
                if(!current||run.RunId!=roster.RunId)return Result(LocalDungeonStatus.Rejected,run,reason:"The party roster names a stale run");
                return Result(LocalDungeonStatus.Sync,run with {PartyMemberCount=roster.PartyMemberCount,PartyActors=roster.PartyActors},true);
            case LocalDungeonFollowCommand follow:
            {
                var lead=follow.Leader;
                if(lead.Definition is not {} followDefinition||lead.Phase!=LocalDungeonPhase.Loading||lead.Room is null)
                    return Result(LocalDungeonStatus.Rejected,run,reason:"The leader run is not loading");
                // 奥兹玛在副本里直接切到相邻地图：队长已通过切图条件，队员带着同一局的房间进度一起过去，倒地的先恢复。
                bool switching=guide&&loading&&normalOzma
                    &&team!.Guide.CanSwitch(run with {Death=null},followDefinition.Id,team.Timer!.Elapsed(TimeProvider.System));
                if(account.Phase!=LocalEntryPhase.TownReady||loading&&!switching)
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Party member is not ready in town");
                if(switching&&run.Death is not null)
                    character=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with
                        {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))}}};
                if(followDefinition.LegacyStage is {} leaderStage)
                {
                    try
                    {
                        if(assetsStore is null||!catalog.AvailableForCharacter(lead.Gate,character).Contains(followDefinition.Id)
                            ||leaderStage.Route.Next(await assetsStore.ReadAssetsAsync(account,token),DateTimeOffset.UtcNow)!=leaderStage)
                            return Result(LocalDungeonStatus.Rejected,run,reason:"Party dungeon progress differs");
                    }
                    catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                }
                if(LocalCountedDungeon.UsesLimit(followDefinition.Id)&&(assetsStore is null||followDefinition.PartyLimit==1
                    ||!catalog.AvailableForCharacter(lead.Gate,character).Contains(lead.RequestedDungeon)))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Member cannot enter dedicated dungeon");
                if(lead.Gate==37&&catalog.GetForCharacter(37,followDefinition.Id,character,0,[],2,lead.Seed)?.GuildOwner!=followDefinition.GuildOwner)
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Different guild dungeon owner");
                if(followDefinition.Hope is not null&&(assetsStore is null||lead.Gate!=LocalOperationHope.Gate
                    ||!LocalOperationHope.Allowed(character)||!catalog.AvailableForCharacter(lead.Gate,character).Contains(followDefinition.Id)))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Party member has not unlocked Operation Hope");
                if(followDefinition.DiscoveredOrdinary&&(followDefinition.PartyLimit>0&&follow.PartyMemberCount>followDefinition.PartyLimit
                    ||!catalog.AvailableForCharacter(lead.Gate,character).Contains(followDefinition.Id)))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Party member does not meet the dungeon entrance conditions");
                if(LocalValleyTowerRules.Known(followDefinition.Id)||followDefinition.Tournament is not null||followDefinition.Abaddon||LocalWisdomRules.Supported(followDefinition.Id)
                    ||LocalRubyCurse.Supported(followDefinition.Id)||LocalStormLaneRules.Supported(followDefinition.Id)
                    ||LocalDarkDimension.Supported(followDefinition.Id)||LocalEmpireArenaRules.Supported(followDefinition.Id)
                    ||LocalSirocoChallenge.Supported(followDefinition.Id))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Special dungeons do not support party followers");
                var followed=new LocalDungeonState(account.OwnerGuid,account.Epoch,character.Id,LocalDungeonPhase.Loading,lead.Gate,
                    [followDefinition.Id],followDefinition,lead.Seed)
                {
                    // 团本小队共用副本编号，攻坚队按它只记一次通关；普通组队各自结算。
                    RunId=guide?lead.RunId:Guid.NewGuid(),RequestedDungeon=lead.RequestedDungeon,ActorFirst=lead.ActorFirst,RewardLevel=character.Level,
                    RaidSquad=lead.RaidSquad,FiendWave=lead.FiendWave,
                    PartyMemberCount=follow.PartyMemberCount,PartyActors=follow.PartyActors,PcRoomExpPercent=LocalPcRoomRules.ExpPercent,StartedAtTimestamp=Stopwatch.GetTimestamp(),Room=followDefinition.Start,
                    Visited=ImmutableHashSet.Create((followDefinition.Start.X,followDefinition.Start.Y))
                };
                if(assetsStore is not null)
                {
                    if(!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Player profile is unavailable or dead");
                    var followAssets=context.Snapshot.Get<LocalAssetsSnapshot>();
                    if(followAssets is null||!followAssets.Current(account))followAssets=await assetsStore.ReadAssetsAsync(account,token);
                    followed=followed with {BurningFatigue=!guide&&LocalBurningFatigueRules.Active(character,followAssets,followDefinition)};
                    LocalProgressionState followProgress;
                    try
                    {
                        var now=DateTimeOffset.UtcNow;
                        followProgress=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now);
                        ushort cost=LocalBurningFatigueRules.Cost(followed,followDefinition.EntryFatigueCost);
                        if(LocalPlayPolicy.Current.FatigueCost(cost)!=0&&followProgress.Fatigue==0)return Result(LocalDungeonStatus.Rejected,run,
                            reason:"No fatigue available for a new dungeon",rejection:LocalDungeonRejection.FatigueUnavailable);
                        followProgress=LocalProgressionRules.ChargeFatigue(followProgress,now,true,cost:cost,
                            luck:followDefinition.AllowsOrdinaryMonsterDrops?luck:null);
                    }
                    catch(InvalidDataException ex){return Result(LocalDungeonStatus.Rejected,run,reason:ex.Message);}
                    var followNext=character with {Gameplay=character.Gameplay with {Progression=followProgress}};
                    var paid=LocalDungeonEntryMaterials.Pay(account,followAssets,followDefinition,out var followPaymentFailure);
                    if(paid is null)return Result(LocalDungeonStatus.Rejected,run,reason:followPaymentFailure.ToString(),rejection:followPaymentFailure);
                    if(LocalCountedDungeon.UsesLimit(followDefinition.Id))
                    {
                        var history=LocalCountedDungeon.Guild(followDefinition.Id)?ImmutableArray<LocalAbaddonHistory>.Empty:
                            await assetsStore.ReadAbaddonHistoryAsync(account,token);
                        try
                        {
                            var denied=LocalCountedDungeon.Check(followDefinition.Id,followAssets,history,DateTimeOffset.UtcNow,followed.RunId,out var admission);
                            if(denied!=LocalDungeonRejection.None)return Result(LocalDungeonStatus.Rejected,run,reason:denied.ToString(),rejection:denied);
                            paid=LocalAssetMutations.PlanChange(account,followAssets,[],[],new(),admission,followNext);
                        }
                        catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                    if(followDefinition.Hope is not null)
                    {
                        var rejection=LocalHopeAdmission.Enter(account,followAssets,followNext,DateTimeOffset.UtcNow,ref followed,out paid);
                        if(rejection!=LocalDungeonRejection.None)
                            return Result(LocalDungeonStatus.Rejected,run,reason:rejection.ToString(),rejection:rejection);
                    }
                    if(team is not null)followNext=LocalTitleDungeon.EnterRaid(followNext,team,followed);
                    followNext=LocalDungeonEntryQuests.Apply(followNext,quests,followDefinition.Id,followDefinition.Difficulty,followed.Seed,DateTimeOffset.UtcNow);
                    LocalRaidState? followAdmission=null;
                    if(lead.FiendWave is {} wave)
                    {
                        var field=classic!.Engage(wave);
                        if(!field.Forces.Contains(wave)||wave.End<=team!.Timer!.Elapsed(TimeProvider.System))
                            return Result(LocalDungeonStatus.Rejected,run,reason:"Fiend War party arrived after the encounter");
                        followAdmission=team with {Classic=field};
                    }
                    var followWrite=await assetsStore.PrepareDungeonTransitionAsync(account,followAssets,followNext,paid,token);
                    try
                    {
                        LocalPreparedGameplayProof.Validate(followWrite,account,followAssets,followNext,paid);
                        return new("LocalDungeon",Prepared:new EntryPrepared(followWrite,followed,LocalDungeonStatus.EntryStarted,account,followAssets,run,classicAdmission:followAdmission));
                    }
                    catch{followWrite.Dispose();throw;}
                }
                return Result(LocalDungeonStatus.EntryStarted,followed,true);
            }
            case LocalDungeonMoveCommand move:
                if(!current||!loading||run.Death is not null&&(move.Layer||!LocalOzmaRun.ChariotTransfer(run,move.X,move.Y)))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"No living player in the current room");
                if(move.ExpectedRoom is {} expected&&(run.Phase!=LocalDungeonPhase.Ready||run.DungeonCleared||run.Room is not {} origin
                    ||expected!=(run.RunId,origin.MapId,origin.X,origin.Y)))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Room changed before movement");
                if(LocalAbaddonMechanicsRules.Failed(run))return Result(LocalDungeonStatus.Rejected,run,reason:"Abaddon attempt has failed");
                if(run.Definition?.SpiritHeaven is not null&&run.SpiritTimedOut)
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Spirit Heaven time is over");
                if(run.Definition?.Tournament is not null)return Result(LocalDungeonStatus.Rejected,run,reason:"Tournament rounds share one arena and do not use room movement");
                var room=run.Room??run.Definition!.Start;
                // 12171 中间房共用网格坐标；基础房已清不代表 100000488 的五只怪也已清。
                bool stormExit=run.InCinematicLayer&&LocalWisdomStory.StormLayer(run.Definition,room);
                if(stormExit&&(!LocalWisdomStory.Loaded(run)||!LocalDungeonCombatRules.RoomCleared(run,room.CinematicLayer!)))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"Storm Lane story layer has live monsters");
                if(move.Layer)
                {
                    // 通关后仍允许进死亡演出层。最后一层和已经退回的剧情层都不能再绕回去，
                    // 否则 C117 到达时会处于 Loading。普通换房仍由下方的 DungeonCleared 拦截。
                    if(run.AwaitingEndingLoad||wonStory&&run.InCinematicLayer&&!run.InCinematicPrelude
                        ||run.DungeonCleared&&run.Definition is {QuestConnections.IsEmpty:false}
                            &&!run.InCinematicLayer&&run.InitializedLayers.Contains((room.X,room.Y)))
                        return Result(LocalDungeonStatus.Rejected,run,reason:"The final story scene is awaiting settlement");
                    if(move.X!=room.X||move.Y!=room.Y||room.CinematicLayer is null||run.Phase!=LocalDungeonPhase.Ready
                        ||run.LastLayerSequence==move.Sequence||!run.InitializedRooms.Contains((room.X,room.Y))
                        ||!run.InCinematicLayer&&run.InitializedLayers.Contains((room.X,room.Y))&&run.Definition is not {Id:100000006 or >=100000326 or >=291100428 and <=291100460})
                        return Result(LocalDungeonStatus.Rejected,run,reason:"No new qualified cinematic layer transition");
                    if(LocalWeiyangStory.Layer(run.Definition,room)&&(run.InCinematicLayer?!run.DungeonCleared:run.InitializedLayers.Contains((room.X,room.Y))))
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Weiyang requires its single committed cinematic terminal before returning");
                    if(!run.InCinematicLayer&&LocalDungeonScriptTerminal.SharedAwakeningLayer(run.Definition,room)
                        &&!LocalDungeonScriptTerminal.AwakeningBattleEnded(run,room))
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Awakening layer requires the three preceding APC deaths");
                    if(LocalChaosStory.IsRoom(run.Definition,room))
                    {
                        if(assetsStore is null||LocalChaosStory.Returned(run))
                            return Result(LocalDungeonStatus.Rejected,run,reason:"No remaining Aventus battle transition");
                        try
                        {
                            if(!LocalChaosStory.MayTransfer(account,await assetsStore.ReadAssetsAsync(account,token),run))
                                return Result(LocalDungeonStatus.LayerDeferred,run with {PendingWisdomLayer=run.PendingWisdomLayer??move},
                                    run.PendingWisdomLayer is null,reason:"Waiting for the current Aventus battle death");
                        }
                        catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                    else if(!run.InCinematicLayer&&!LocalStoryDungeonRules.StageReady(run,room))
                        return Result(LocalDungeonStatus.LayerDeferred,run with {PendingWisdomLayer=run.PendingWisdomLayer??move},
                            run.PendingWisdomLayer is null,reason:"Waiting for the actor that triggers the next story scene");
                    if(!run.InCinematicLayer&&LocalWisdomStory.Layer(run.Definition,room))
                    {
                        if(assetsStore is null)return Result(LocalDungeonStatus.Rejected,run,reason:"Wisdom story layer requires its durable battle owner");
                        // Native C45 can precede the dying actor's C39. Retain
                        // one request in this run, without ACK or scene changes.
                        // The death projection drains it only after COMMIT.
                        if(!run.ClearedRooms.Contains((room.X,room.Y)))
                            return Result(LocalDungeonStatus.LayerDeferred,run with {PendingWisdomLayer=run.PendingWisdomLayer??move},
                                run.PendingWisdomLayer is null,reason:"Waiting for the current Wisdom battle death");
                        try{LocalDungeonCombatRules.ReadCommittedDeath(account,await assetsStore.ReadAssetsAsync(account,token),run,room,LocalDungeonNavigation.ActorBase(run));}
                        catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                    if(room.ScriptTransfer is not null)
                    {
                        if(run.InCinematicLayer)return Result(LocalDungeonStatus.Rejected,run,reason:"Script transit does not return to its source scene");
                        if(assetsStore is null||quests is null)return Result(LocalDungeonStatus.Rejected,run,reason:"Script transit qualification is unavailable");
                        try{LocalDungeonScriptTransfers.RequireEntry(account,await assetsStore.ReadAssetsAsync(account,token),run,room,quests);}
                        catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    }
                    bool toLayer=!run.InCinematicLayer||run.InCinematicPrelude;
                    return Result(LocalDungeonStatus.RoomStarted,run with {InCinematicLayer=toLayer,
                        InCinematicPrelude=!run.InCinematicLayer&&room.CinematicPrelude is not null,
                        TransitionMode=toLayer?(byte)1:(byte)2,LastLayerSequence=move.Sequence,PendingWisdomLayer=null,
                        AwaitingEndingLoad=wonStory,Phase=wonStory?LocalDungeonPhase.Ready:LocalDungeonPhase.Loading},true);
                }
                bool scriptExit=run.InCinematicLayer&&LocalDungeonScriptTransfers.IsExit(run,room,move.X,move.Y);
                // C45 mode0 从已加载的剧情层沿基座房间的出口移动。
                // Destination 仍核对基座清房和地图连通性，成功换房才退出剧情层。
                if(run.InCinematicLayer)
                {
                    if(room.CinematicLayer is null||!run.InitializedRooms.Contains((room.X,room.Y))
                        ||!run.InitializedLayers.Contains((room.X,room.Y))||run.Phase!=LocalDungeonPhase.Ready)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"The cinematic layer has not finished loading");
                    if(room.ScriptTransfer is not null&&!scriptExit)
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Script transit requires its configured destination");
                    if(LocalWeiyangStory.Layer(run.Definition,room))
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Weiyang cannot leave its terminal movie by ordinary movement");
                }
                if(move.X==room.X&&move.Y==room.Y)return run.Phase==LocalDungeonPhase.Loading?Result(LocalDungeonStatus.RoomReplay,run)
                    :Result(LocalDungeonStatus.Rejected,run,reason:"No ordinary scene change at the current coordinates");
                if(run.DungeonCleared)return Result(LocalDungeonStatus.Rejected,run,reason:"The completed run is awaiting settlement or return");
                if(run.Phase!=LocalDungeonPhase.Ready)return Result(LocalDungeonStatus.Rejected,run,reason:"Room is still loading");
                LocalDungeonRoom destination;
                try
                {
                    if(run.InCinematicLayer&&!stormExit&&room.CinematicLayer is {Monsters.Length:>0} layer
                        &&!LocalDungeonCombatRules.RoomCleared(run,layer))
                        return Result(LocalDungeonStatus.Rejected,run,reason:"The cinematic layer still has blocking spawns");
                    destination=scriptExit?LocalDungeonScriptTransfers.Destination(run,room,move.X,move.Y):LocalDungeonNavigation.Destination(run,move.X,move.Y);
                    if(!move.PartyForwarded&&(!LocalDungeonNavigation.StoryObjectiveAllowsMove(run,character.Gameplay.Quests,destination)
                        ||!LocalStoryDungeonRules.CanEnterTerminal(run,character,quests,destination)))
                        return Result(LocalDungeonStatus.Rejected,run,reason:"Clear the story objective room before advancing to the boss");
                    if(!scriptExit)destination=LocalDungeonNavigation.PrepareMemoryLandBossRoom(run,destination);
                }
                catch(InvalidDataException ex){return Result(LocalDungeonStatus.Rejected,run,reason:ex.Message);}
                // 开场电影只在创建房间时播放一次，并由它发出首次换层。剧情没走完就离开的格子，
                // 回来必须重新创建，否则换层永远不会再触发。台湾版 3265 也是这样重播 414。
                if(destination.CinematicLayer is {IndependentStage:true}&&destination.TransitionDeaths.IsEmpty
                    &&!run.ClearedRooms.Contains((destination.X,destination.Y))&&!LocalChaosStory.IsRoom(run.Definition,destination))
                    run=run with {InitializedRooms=run.InitializedRooms.Remove((destination.X,destination.Y)),
                        InitializedLayers=run.InitializedLayers.Remove((destination.X,destination.Y))};
                var changed=run with {Room=destination,SirocoDamage=0,PendingSirocoDeath=null,InCinematicLayer=false,TransitionMode=0,Phase=LocalDungeonPhase.Loading,Visited=run.Visited.Add((destination.X,destination.Y)),PendingBossCleanup=ImmutableDictionary<ushort,LocalDungeonPendingCleanup>.Empty,PendingWisdomLayer=null,AbaddonClock=null};
                if(LocalOzmaRun.EgoWarp(run,move.X,move.Y))
                    changed=changed with {OzmaEgoOrigin=run.OzmaEgoOrigin==null?(room.X,room.Y):null};
                bool hopeCost=run.Definition!.Hope is not null&&LocalOperationHope.Paid(run.Definition,destination);
                if(assetsStore is not null&&(hopeCost||run.Definition.RoomFatigueCost!=0)&&!run.Visited.Contains((destination.X,destination.Y)))
                {
                    ushort cost=hopeCost?LocalOperationHope.Fatigue:run.Definition.RoomFatigueCost;
                    cost=LocalBurningFatigueRules.Cost(run,cost);
                    var progress=LocalProgressionRules.ChargeFatigue(character.Gameplay.Progression,DateTimeOffset.UtcNow,false,cost:cost,
                        luck:run.Definition.AllowsOrdinaryMonsterDrops?luck:null);
                    // Compare after daily refresh and luck. Hope also needs its area receipt.
                    if(!hopeCost&&progress==character.Gameplay.Progression)return Result(LocalDungeonStatus.RoomStarted,changed,true);
                    var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
                    if(assets is null||!assets.Current(account))assets=await assetsStore.ReadAssetsAsync(account,token);
                    var next=character with {Gameplay=character.Gameplay with {Progression=progress}};
                    LocalAssetsSnapshot charged;
                    try{charged=hopeCost?LocalHopeAdmission.PayArea(account,assets,next,run,destination):assets;}
                    catch(InvalidDataException error){return Result(LocalDungeonStatus.Rejected,run,reason:error.Message);}
                    var write=await assetsStore.PrepareDungeonTransitionAsync(account,assets,next,charged,token);
                    try{LocalPreparedGameplayProof.Validate(write,account,assets,next,charged);return new("LocalDungeon",Prepared:new EntryPrepared(write,changed,LocalDungeonStatus.RoomStarted,account,assets,run));}catch{write.Dispose();throw;}
                }
                return Result(LocalDungeonStatus.RoomStarted,changed,true);
            case LocalDungeonLoadedCommand loaded:
                if(!current || run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready))
                    return Result(LocalDungeonStatus.Rejected,run,reason:"No run is awaiting load completion");
                if(run.Phase==LocalDungeonPhase.Loading&&run.CargoOwl is not null)run=run with {CargoOwl=null};
                var loadedRoom=run.Room??run.Definition!.Start;
                if(run.InCinematicLayer)
                {
                    if(run.Phase==LocalDungeonPhase.Ready&&!run.AwaitingEndingLoad)return Result(LocalDungeonStatus.LoadReplay,run);
                    run=run with {AwaitingEndingLoad=false};
                    if(run.InCinematicPrelude)
                        return Result(LocalDungeonStatus.Loaded,run with {Phase=LocalDungeonPhase.Ready},true);
                    if(loadedRoom.CinematicLayer is {SharedDestination:true} sharedStage)
                    {
                        var source=run.Definition!.Rooms.Single(r=>r.MapId==sharedStage.MapId);
                        return Result(LocalDungeonStatus.Loaded,run with {Phase=LocalDungeonPhase.Ready,Room=source,InCinematicLayer=false,
                            TransitionMode=0,InitializedLayers=run.InitializedLayers.Add((loadedRoom.X,loadedRoom.Y)),
                            Visited=run.Visited.Add((source.X,source.Y)),InitializedRooms=run.InitializedRooms.Add((source.X,source.Y))},true);
                    }
                    if(loadedRoom.CinematicLayer is {IndependentStage:true} combatLayer&&!LocalChaosStory.IsRoom(run.Definition,loadedRoom))
                    {
                        // 颠倒的世界等剧情战斗舞台层：Loaded 后把 Room 换成舞台层，按普通房间战斗；
                        // 舞台层地图 100001178 同时是任务12308 的 [clear map] 目标。
                        var swapped=run with {Phase=LocalDungeonPhase.Ready,Room=combatLayer,
                            // 后面还有剧情层时，本格要继续接受下一次换层。
                            InCinematicLayer=false,TransitionMode=0,InitializedLayers=combatLayer.CinematicLayer is null
                                ?run.InitializedLayers.Add((combatLayer.X,combatLayer.Y)):run.InitializedLayers.Remove((combatLayer.X,combatLayer.Y)),
                            // 同坐标的开场清房不代表战斗已结束。保留所有已提交击杀及其独立编号。
                            ClearedRooms=run.ClearedRooms.Remove((combatLayer.X,combatLayer.Y)),
                            InitializedRooms=run.InitializedRooms.Add((combatLayer.X,combatLayer.Y))};
                        return Result(LocalDungeonStatus.Loaded,swapped,true);
                    }
                    // 电影 12998 的终端退场与舞台加载都已收到才清图，两包可乱序。
                    if(LocalDungeonNavigation.ThroneFinale(run.Definition!,loadedRoom))
                    {
                        loadedRoom=loadedRoom.CinematicLayer!;
                        run=run with {InCinematicLayer=false,TransitionMode=0,Room=loadedRoom,
                            InitializedLayers=run.InitializedLayers.Add((loadedRoom.X,loadedRoom.Y))};
                    }
                    else
                        return Result(LocalDungeonStatus.Loaded,run with {Phase=LocalDungeonPhase.Ready,
                            InitializedLayers=run.InitializedLayers.Add((loadedRoom.X,loadedRoom.Y))},true);
                }
                var ready=run with {Phase=LocalDungeonPhase.Ready,InitializedRooms=run.InitializedRooms.Add((loadedRoom.X,loadedRoom.Y))};
                if(run.Phase==LocalDungeonPhase.Loading)ready=LocalCompanionTeam.Load(ready,loaded.CompanionRoom);
                if(run is {Phase:LocalDungeonPhase.Loading,Gate:LocalDarkDimension.Gate,Definition.Id:LocalDarkDimension.Trace})
                    ready=ready with {TraceTeam=LocalDarkDimension.ObserveTeam(run,loaded.TraceTeam)};
                if(run.Gate==LocalClassicRaidRun.FiendGate&&run.Phase==LocalDungeonPhase.Loading)
                    ready=ready with {FiendPlanet=LocalFiendPlanet.InRoom(run.Definition!.Id,loadedRoom.MapId)
                        ?LocalFiendPlanet.Start(run.Definition.Id,team!.Classic):null};
                var spiritRemaining=run.SpiritRemainingSeconds;
                if(run.Definition?.SpiritHeaven is not null)
                {
                    ready=LocalSpiritHeavenRules.OnLoaded(ready,Stopwatch.GetTimestamp(),Stopwatch.Frequency);
                    spiritRemaining=ready.SpiritRemainingSeconds;
                }
                var loadedStatus=run.Phase==LocalDungeonPhase.Ready?LocalDungeonStatus.LoadReplay:LocalDungeonStatus.Loaded;
                if(run.MockBattle is null&&clientDelegatedCombat&&assetsStore is not null&&quests is not null&&loadedRoom.Monsters.All(m=>!m.BlocksRoom)
                    &&!LocalStoryDungeonRules.AwaitingStage(run.Definition!,loadedRoom)
                    &&(!LocalDungeonStoryScene.IsEnding(ready)||ready.EndingActorRemoved)
                    &&!run.ClearedRooms.Contains((loadedRoom.X,loadedRoom.Y))
                    &&!LocalQuestsRules.HasPendingMonsterKillInRoom(character,quests,ready,loadedRoom))
                {
                    var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
                    if(assets is null||!assets.Current(account))assets=await assetsStore.ReadAssetsAsync(account,token);
                    var (write,cleared)=await LocalDungeonStoryScene.PrepareClearAsync(assetsStore,quests,account,assets,ready,loadedRoom,token);
                    return new("LocalDungeon",Prepared:new EntryPrepared(write,cleared,loadedStatus,account,assets,run));
                }
                return loadedStatus==LocalDungeonStatus.LoadReplay?Result(loadedStatus,run):Result(loadedStatus,ready,true,spiritRemaining:spiritRemaining);
            case LocalSpiritHeavenClockCommand clock:
                if(!current||run.RunId!=clock.RunId||run.Definition?.SpiritHeaven is null
                    ||run.Phase!=LocalDungeonPhase.Ready||run.SpiritLoadedAtTimestamp<=0)
                    return Result(LocalDungeonStatus.Rejected,run,reason:"No loaded Spirit Heaven clock");
                if(run.SpiritTimedOut)return Result(LocalDungeonStatus.SpiritHeavenIdle,run);
                uint? spiritNext=LocalSpiritHeavenRules.Advance(run,Stopwatch.GetTimestamp(),Stopwatch.Frequency);
                if(spiritNext is null)return Result(LocalDungeonStatus.SpiritHeavenIdle,run);
                var tickRun=run with {SpiritRemainingSeconds=spiritNext.Value,SpiritTimedOut=spiritNext.Value==0};
                return new("LocalDungeon",new LocalDungeonOutcome(spiritNext.Value==0?LocalDungeonStatus.SpiritHeavenTimeout:LocalDungeonStatus.SpiritHeavenTick,
                    account,tickRun,true){SpiritRemaining=spiritNext.Value});
            default:throw new InvalidOperationException("Unexpected dungeon command");
        }
    }
    private sealed class EntryPrepared(IPreparedLocalAssetsWrite write,LocalDungeonState run,LocalDungeonStatus result,
        LocalAccountSnapshot before,LocalAssetsSnapshot assets,LocalDungeonState oldRun,LocalDungeonActorSpace? actorSpace=null,
        LocalRaidState? classicAdmission=null) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; }=new("LocalDungeon",new LocalDungeonOutcome(result,write.ProposedAccount,run,true)
            {Assets=write.ProposedAssets,ActorSpace=actorSpace,ClassicAdmission=classicAdmission,
                PrepareSelector=result==LocalDungeonStatus.EntryStarted&&oldRun is {Gate:LocalOzmaGuide.Gate,Phase:LocalDungeonPhase.Ready,
                    Definition.Id:100000592 or 100000597 or 100000602}&&!oldRun.Permissions.Contains(run.Definition!.Id),
                RaidDeathRecovered=result==LocalDungeonStatus.EntryStarted&&oldRun.Gate==LocalOzmaGuide.Gate&&oldRun.Death is not null});
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){write.Dispose();return new("LocalDungeon",
            new LocalDungeonOutcome(LocalDungeonStatus.Rejected,before,oldRun,Reason:"Commit rolled back"){Assets=assets});}}
        public void Dispose()=>write.Dispose();
    }
}
