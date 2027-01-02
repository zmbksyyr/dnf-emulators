using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public interface ILocalDungeonExperienceCatalog
{
    uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier);
    uint Reward(LocalDungeonDefinition dungeon,uint monsterLevel,uint playerLevel,uint type)
        =>Reward(monsterLevel,playerLevel,type,dungeon.ExperienceMultiplier);
    uint Reward(LocalDungeonDefinition dungeon,LocalDungeonMonster monster,uint playerLevel)
        =>Reward(dungeon,monster.Level,playerLevel,LocalDungeonNamedExperienceRules.IsNamed(dungeon,monster)?2U:monster.Type);
    string Hash { get; }
}
public sealed record LocalDungeonDeathCommand(uint ActorKey,ushort ReportedOwnerKey,ImmutableArray<byte> CompleteBody) : SessionCommand
{
    // Only Game's authorized GM wrapper may synthesize this separate event source.
    internal bool GmAuthorized { get; init; }
    public LocalRaidTitleOfficers? TitleOfficers {get;init;}
}
public sealed record LocalDungeonPendingCleanup(byte X,byte Y,uint MapId,ImmutableArray<byte> CompleteBody);
public sealed record LocalSirocoDrainCommand(Guid RunId,LocalRaidTitleOfficers? TitleOfficers=null):SessionCommand;
public sealed record LocalDungeonDrainCleanupCommand(Guid RunId,ushort Actor,LocalRaidTitleOfficers? TitleOfficers=null) : SessionCommand;
public sealed record LocalDungeonDeathReceiptInput(string Source,string Version,string Account,Guid OwnerGuid,long Epoch,
    ushort Character,Guid RunId,uint Dungeon,byte MazeIndex,byte RoomX,byte RoomY,uint MapId,ImmutableArray<uint> Maps,
    ushort Actor,uint Code,byte Level,byte Type,bool BlocksRoom,string ResourceHash,decimal ExperienceMultiplier,
    byte RewardLevel,string ExperienceHash,uint ExperienceAward,byte Class,ushort Opcode,string Body)
{
    // Omitted for ordinary v1 receipts so their original complete input remains stable.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort CleanupBossActor { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint SirocoDamage {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort CompanionActor { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonSummonKill? SummonedActor {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public byte? AiScriptIndex {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Dummy {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalScriptTerminalProof? ScriptTerminal {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalStormLaneCleanupProof? StormCleanup {get;init;}
}
public sealed record LocalDungeonDeathReceiptResult(ushort Actor,uint ExperienceAward,bool RoomCleared,bool DungeonCleared,
    ImmutableArray<uint> Maps,uint ClearElapsedMilliseconds,ImmutableArray<uint> Totals)
{
    public ImmutableArray<LocalDungeonGroundDrop> Drops { get; init; }=[];
    public string DropRuleHash { get; init; }="";
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalQuestDropReceipt? QuestDrop {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAwakeningMaterialDropProof? MaterialPolicy {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalOculusBossDropProof? OculusBossPolicy {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonLuckProof? Luck {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonApcDropProof? ApcIndependentPolicy {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonFirstHuntProof? FirstHunt {get;init;}
    // Only the validated receipt reader supplies this provenance. Keep the
    // original durable result grammar stable for ordinary and cleanup deaths.
    [JsonIgnore]
    public ushort CleanupBossActor { get; init; }
    [JsonIgnore]
    public bool ScriptedRemoval {get;init;}
    [JsonIgnore]
    public bool UnattributedDeath {get;init;}
}
public enum LocalDungeonCombatStatus { Accepted,Replay,Rejected,Deferred }
public sealed record LocalDungeonCombatOutcome(LocalDungeonCombatStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,LocalDungeonState Run,ushort Actor=0,uint ExperienceAward=0,
    bool QuestChanged=false,bool LeveledUp=false,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public bool QuestItemsChanged {get;init;}
    public LocalMaterialDelivery? MaterialDelivery {get;init;}
    public LocalPetGrowthNotification? PetGrowth {get;init;}
    public bool DungeonClearCommitted {get;init;}
    public bool ElevatorStopped {get;init;}
    public bool WatcherGaugeChanged {get;init;}
    public uint? PassiveObjectCode {get;init;}
    public ImmutableArray<LocalDungeonGroundDrop> Drops { get; init; }=[];
    public string DropRuleHash { get; init; }="";
    public string ProvenanceVersion { get; init; }=LocalDungeonCombatRules.Version;
    public LocalOculusState? Oculus { get; init; }
    public long AbaddonMailId {get;init;}
    public LocalDarkBoard? DarkBoard {get;init;}
    public long DarkMailId {get;init;}
    public long FestivalMailId {get;init;}
    public long OzmaMailId {get;init;}
    public LocalRaidState? Ozma {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Result==LocalDungeonCombatStatus.Deferred?[Run]:!Apply||Assets is null?[]:
        Oculus is {} party?[Account,Assets,Run,party]:Ozma is {} team?[Account,Assets,Run,team]:[Account,Assets,Run];
}
public sealed class LocalDungeonPreparedEffect(IPreparedLocalAssetsWrite write,CommandEffect success,CommandEffect rolledBack) : IPreparedCommandEffect
{
    public CommandEffect Success { get; }=success;
    public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){write.Dispose();return rolledBack;}}
    public void Dispose()=>write.Dispose();
}
public static partial class LocalDungeonCombatRules
{
    public static void RequireActorRewardShape(LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result)
    {
        LocalDungeonLuckRules.ValidateProof(result.Luck);
        LocalDungeonFirstHuntRules.ValidateShape(input,result);
        LocalDungeonApcDropRules.ValidateShape(input,result);
        if(result.Luck is not null&&(result.DropRuleHash.Length!=64||input.ScriptTerminal is not null
            ||input.CleanupBossActor!=0||input.Version==UnattributedVersion||input.AiScriptIndex is not null||input.Dummy))
            throw new InvalidDataException("Luck requires a credited monster drop source");
        if(result.Luck is {} luck)
            foreach(var items in luck.Debits.GroupBy(row=>row.Item))
                if(result.Drops.Count(row=>row.Reward.Template is {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment} item
                    &&item.TemplateId==items.Key)<items.Count())throw new InvalidDataException("Luck debit lacks its generated equipment");
        if(input.Version==UnattributedVersion)
        {
            var body=Convert.FromBase64String(input.Body).ToImmutableArray();
            var report=new LocalDungeonDeathCommand(input.Actor,input.SirocoDamage==0?ushort.MaxValue:
                BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]),body);
            var monster=new LocalDungeonMonster(input.Code,input.Level,input.Type,input.BlocksRoom){Dummy=input.Dummy,AiScriptIndex=input.AiScriptIndex};
            if(!(input.SirocoDamage==LocalSirocoDamage.Lethal&&LocalSirocoDamage.Removal(input.Dungeon,monster,report))
                &&!IsUnattributedDeath(report,monster)
                &&!IsScriptedBossDeath(report,input.Type,input.Dungeon)
                &&!IsChaosThroneBossDeath(report,new(input.RoomX,input.RoomY,input.MapId,[monster]),0,input.Dungeon)
                &&!IsScriptedStoryBossDeath(report,monster,input.Dungeon)
                &&!LocalTutorialRules.EmpireEnding(report,input.Dungeon,input.MapId,monster)
                &&!IsTransformedBossRemoval(report,input.Code,input.Dungeon)
                ||input.ExperienceAward!=0||result.ExperienceAward!=0||result.Drops.IsDefault||!result.Drops.IsEmpty
                ||result.DropRuleHash.Length!=0||result.QuestDrop is not null||result.MaterialPolicy is not null)
                throw new InvalidDataException("Unattributed death cannot generate combat rewards");
        }
        if(result.MaterialPolicy is not null&&(input.Source!=Source||input.Version!=Version||input.Class!=1||input.Opcode!=39
            ||input.ScriptTerminal is not null||input.CleanupBossActor!=0||input.CompanionActor!=0||input.AiScriptIndex is not null||input.Dummy))
            throw new InvalidDataException("A21 material policy requires an ordinary player-attributed monster death");
        if((input.ScriptTerminal is not null||input.StormCleanup is not null)&&(input.ExperienceAward!=0||result.ExperienceAward!=0
            ||result.Drops.IsDefault||!result.Drops.IsEmpty||result.DropRuleHash.Length!=0||result.QuestDrop is not null))
            throw new InvalidDataException("Script terminal cannot generate combat rewards");
        if(input.AiScriptIndex is {} script&&(script>=64||input.Dummy||input.ExperienceAward!=0||result.ExperienceAward!=0
            ||result.Drops.IsDefault||result.ApcIndependentPolicy is null&&(!result.Drops.IsEmpty||result.DropRuleHash.Length!=0)))
            throw new InvalidDataException("Hostile APC death has invalid identity or forbidden monster rewards");
    }
    public const string Source="ClientDelegated",Version="TrustedLocalClientCombat/v1";
    public const string GmSource="GameMaster",GmVersion="AuthorizedLocalGmKill/v1";
    public const string BossCleanupVersion="TrustedLocalClientBossCleanup/v1";
    public const string CompanionVersion="TrustedLocalClientCompanionCombat/v1";
    public const string UnattributedVersion="TrustedLocalClientUnattributedDeath/v1";
    public static bool SupportedDeathSource(LocalDungeonDeathReceiptInput input)=>input.StormCleanup is not null
        ?input.Source==Source&&input.Version==LocalStormLaneRules.SourceVersion(input.StormCleanup)&&input.Class==1&&input.Opcode==39
            &&input.ScriptTerminal is null&&input.SummonedActor is null&&input.CleanupBossActor==0&&input.CompanionActor==0
        :input.SummonedActor is {} summoned
        ?input.Source==Source&&input.Version==LocalDungeonSummonRules.Version&&input.Class==1&&input.Opcode==39
            &&input.ScriptTerminal is null&&input.CleanupBossActor==0&&input.CompanionActor==0&&summoned.Actor is >0 and <402
        :input.Source==GmSource
        ?input.ScriptTerminal is null&&input.Version==GmVersion&&input.CleanupBossActor==0&&input.CompanionActor==0&&input.Class==0&&input.Opcode==0
        :input.Source==Source&&input.Class==1&&input.Opcode==39
            &&(input.ScriptTerminal is not null?input.Version==LocalDungeonScriptTerminal.SourceVersion(input.ScriptTerminal)&&input.CleanupBossActor==0&&input.CompanionActor==0
                :input.CompanionActor==0?input.Version==(input.CleanupBossActor==0?Version:BossCleanupVersion)
                    ||input.CleanupBossActor==0&&input.Version==UnattributedVersion
                :input.CompanionActor is >=402 and <ushort.MaxValue&&input.CleanupBossActor==0&&input.Version==CompanionVersion);
    public static bool RoomCleared(LocalDungeonState run,LocalDungeonRoom room)
    {
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        return room.Monsters.Select((m,i)=>(m,i)).All(row=>!row.m.BlocksRoom||run.DeadActors.Contains(checked((ushort)(first+row.i)))
            ||LocalOperationHope.Controller(run.Definition,row.m)
            ||run.Gate==37&&LocalGuildDungeon.Removed(run,room,row.m.Code));
    }
    // 战斗提交和战令复核都从本次死亡前后的演员集合推导，不以收据里的结果作判断依据。
    // 同坐标剧情层可独立清场。倒塌的王座基础房只切层，不能替结局地图提交清图。
    internal static bool ClearsRoomOnDeath(LocalDungeonState before,LocalDungeonState next,LocalDungeonRoom room,
        bool pendingMonsterHunt)
        =>!pendingMonsterHunt&&!LocalDungeonNavigation.ThroneFinale(before.Definition!,room)
            &&!LocalChaosStory.IsInner(before.Definition,room)
            &&(LocalWisdomStory.Loaded(before)?!before.DungeonCleared:!before.ClearedRooms.Contains((room.X,room.Y)))
            &&RoomCleared(next,room);
    internal static bool ClearsDungeonOnDeath(LocalDungeonState before,LocalDungeonState next,LocalDungeonRoom room,
        bool roomClear,bool pendingPassiveHunt,bool cinematic)
        =>roomClear&&LocalStoryDungeonRules.CanFinish(before,room,pendingPassiveHunt)
            &&(before.Definition!.Tournament is not null?LocalTournamentRules.Completed(next):DungeonClearEvidence(next,room,cinematic));
    // 通关用假 Boss：客户端不把它当 Boss、也不发 C117，其普通击杀收据就是通关事实
    // （如任务3352 疑惑之村53/maze2 map76387 的 75100）。
    public const uint DungeonClearFakeBossCode=75100;
    // 新副本的主线迷宫 Boss 房用“通关占位怪”收尾：Boss 房里带 [dummy][boss] 占位生成物，
    // 模板 Type 可能被标成 0 或 3（倒悬的瞭望台 190 map70355 的 75100 Type0、
    // 钢铁之臂 192 map70425 的 75100 Type3、能源熔炉 193 map70458 的 70218 Type3、
    // 光之舞会 194 map70528 的 70205 Type3 + 普通小怪）。客户端不把它们当 Boss、
    // 击杀后不发 C117；房间阻塞生成物全部死亡即副本通关，Host 用其中一条普通击杀
    // 收据合成 39 字节确认进结算。有真正 Type3 Boss 的房间（含真 Boss+dummy 混合房）
    // 不在此列，仍由客户端 C117 负责。
    public static bool DungeonClearPlaceholderRoom(LocalDungeonDefinition? definition,LocalDungeonRoom? room)
        =>definition is not null&&room is not null
            &&room.X==definition.BossX&&room.Y==definition.BossY
            &&room.Monsters.Length>0&&room.Monsters.Any(m=>m.BlocksRoom&&m.Dummy)
            &&room.Monsters.All(m=>!m.BlocksRoom||m.Type!=3||m.Dummy);
    // PVF [boss map] 指定终点，怪物的 [boss] 只表示该生成物的品级。
    // 普通终点可只有普通/精英怪。专用玩法和剧情终端仍走各自的通关条件。
    // 电影会销毁的演员也可能先被玩家打死，谁最后退场都一样，清房即通关。
    // 不阻塞房间的 Type3 是友方或布景，不当作待击杀的 Boss。
    // 帝国竞技场每关只有指定对手阻塞房间，终点清房就是击败最后一名对手。
    public static bool MarkerRoomClear(LocalDungeonDefinition definition,LocalDungeonRoom room,Func<int,bool> dead)
        =>definition.IsBossRoom(room)&&definition.Hope is null&&definition.Tournament is null
            &&definition.SpiritHeaven is null&&definition.WisdomReward is null
            &&(!definition.DedicatedDropsOnly||LocalEmpireArenaRules.Supported(definition.Id))
            &&definition.LegacyStage is null&&definition.OzmaRewards is null&&definition.SirocoRewards is null
            &&room.ScriptTransfer is null&&room.StormCleanup is null
            &&!LocalWisdomStory.CombatLayer(definition,room)&&!ForgottenForestRoom(definition,room)
            &&room.Monsters.Any(m=>m.BlocksRoom)&&room.Monsters.All(m=>!m.BlocksRoom||m.Type<3)
            &&room.Monsters.Select((m,i)=>(m,i)).All(row=>!row.m.BlocksRoom||dead(row.i));
    // 通往结算的通关依据。除真实 Type3 Boss 死亡外还有两种剧本形状：
    // 1) 剧情清图 Boss 房没有任何 Type3 生成物（如任务3343 map76317 只有 Type0
    //    脚本对象），结束电影销毁后客户端完成 [clear map] —— 电影销毁本身已由
    //    冻结规则证明任务与收据，允许它作为副本清空依据；
    // 2) 通关用假 Boss 75100 独自占据 Boss 房，全部生成行都有普通击杀收据。
    // 遗忘之森(7157) 的 Boss 房是一整间脚本场：基座 70192 有 4 只 Type0 脚本怪，剧情层
    // 70350 只有一个清场条件被动对象 69292。四只全死且其中一只带 DungeonCleared 收据
    // 才算通关；客户端不会为这间房发普通 Boss 的 C117。
    public static bool ForgottenForestRoom(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:7157,MazeIndex:0,BossX:6,BossY:0}&&definition.QuestConnections.SetEquals([3449])
            &&room is {X:6,Y:0,MapId:70192,MapAliases:var aliases}&&aliases.IsEmpty
            &&room.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{61251,61254,61253,61252})
            &&room.Monsters.All(m=>m is {Type:0,Dummy:false,BlocksRoom:true,AiScriptIndex:null})
            &&room.CinematicLayer is {X:6,Y:0,MapId:70350} layer&&layer.Monsters.IsEmpty&&layer.Companions.IsEmpty
            &&layer.PassiveObjectCodes.Count(code=>code==69292)==1;
    public static ushort? ForgottenForestClearVictim(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(run is not {InCinematicLayer:true,DungeonCleared:true,Room:{} room,Definition:{} definition}
            ||!ForgottenForestRoom(definition,room)||!run.InitializedLayers.Contains((6,0)))return null;
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});ushort? victim=null;
        for(int i=0;i<room.Monsters.Length;i++)
        {
            ushort actor=checked((ushort)(first+i));
            if(!run.DeadActors.Contains(actor))return null;
            if(!LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor).DungeonCleared)continue;
            if(victim is not null)return null;
            victim=actor;
        }
        return victim;
    }
    public static bool DungeonClearEvidence(LocalDungeonState next,LocalDungeonRoom room,bool cinematic)
    {
        if(next.Definition?.Id==8508&&!LocalGuildDungeon.BothWards(next))return false;
        if(LocalRaid.IsClassicGate(next.Gate))return next.Definition!.IsBossRoom(room)&&room.Monsters.Any(m=>m.BlocksRoom)&&RoomCleared(next,room);
        if(next.Gate==LocalSirocoRun.Gate)return LocalSirocoRun.DeadBoss(next,room);
        if(next.Gate==LocalOzmaGuide.Gate)return LocalOzmaRun.DeadBoss(next,room);
        if(next.Definition is {Aeterna:not null} arena)
            return arena.IsBossRoom(room)&&!room.Monsters.IsEmpty&&RoomCleared(next,room);
        // 冥灵之塔每层只有一个阶段怪；参考实现按“当前层房间清空”进入下一阶段，
        // 普通/命名品质的层同样算过关，不能只认 Type3 Boss。
        if(next.Definition is {GraveFloor:>0} graveDefinition
            &&room.X==graveDefinition.BossX&&room.Y==graveDefinition.BossY
            &&RoomCleared(next,room))return true;
        // 智慧剧情(12176, dungeon 100000197) 的基础房清空不算通关：只有剧情层里
        // Type3 终端(107002770)被击杀才写入 DungeonCleared（上游 PR#166 语义）。
        if(next.Definition is {Id:100000197})
        {
            ushort storyFirst=LocalDungeonNavigation.SceneActorBase(next);
            return room.Monsters.Select((m,i)=>(m,i)).Any(row=>row.m.Type==3
                &&next.DeadActors.Contains(checked((ushort)(storyFirst+row.i))));
        }
        ushort first=LocalDungeonNavigation.ActorBase(next with {Room=room});
        bool dead(int index)=>next.DeadActors.Contains(checked((ushort)(first+index)));
        if(LocalWisdomRules.IsWatcher(next.Definition?.Id))
            return room.Monsters.Select((m,i)=>(m,i)).Any(row=>LocalWisdomRules.IsWatcherBoss(next.Definition,row.m)&&dead(row.i));
        if(room.Monsters.Select((m,i)=>(m,i)).Any(row=>row.m.Type==3&&dead(row.i)))return true;
        if(ForgottenForestRoom(next.Definition,room))return room.Monsters.Select((m,i)=>(m,i)).All(row=>dead(row.i));
        if(cinematic&&room.Monsters.All(m=>m.Type!=3))return true;
        // 新手教程由开场剧情和 C42 回城收尾，终点清房不进入普通结算。
        if(next.Gate!=LocalTutorialRules.Gate&&next.Definition is {} markerDefinition&&MarkerRoomClear(markerDefinition,room,dead))return true;
        // 通关占位怪 Boss 房：阻塞生成物全是 dummy 占位怪（Type0 或 Type3）。
        if(DungeonClearPlaceholderRoom(next.Definition,room))
            return room.Monsters.Select((m,i)=>(m,i)).All(row=>!row.m.BlocksRoom||dead(row.i));
        return room.Monsters.Length>0&&room.Monsters.All(m=>m.Type!=3)
            &&room.Monsters.Any(m=>m.Code==DungeonClearFakeBossCode)
            &&room.Monsters.Select((m,i)=>(m,i)).All(row=>dead(row.i));
    }
    public static ImmutableArray<uint> RoomMaps(LocalDungeonRoom room)=>room.MapAliases.Prepend(room.MapId).Distinct().Order().ToImmutableArray();
    public static IEnumerable<uint> QuestRoomMaps(LocalDungeonDefinition definition,LocalDungeonRoom room)
    {
        foreach(uint map in RoomMaps(room))yield return map;
        // 结尾非战斗舞台随主房清除，智慧剧情 12176 等战斗层则要单独完成。
        if(room.CinematicLayer is {SharedDestination:false} layer&&!LocalWisdomStory.CombatLayer(definition,room))yield return layer.MapId;
    }
    public static string DeathKey(LocalDungeonState run,LocalDungeonRoom room,ushort actor)=>$"dungeon-death:{run.RunId:N}:{run.Definition!.MazeIndex}:{room.X}:{room.Y}:{actor}";
    public static string RoomKey(LocalDungeonState run,LocalDungeonRoom room)=>$"dungeon-room-clear:{run.RunId:N}:{run.Definition!.MazeIndex}:{room.X}:{room.Y}";
    public static LocalCharacter AdvanceRoom(LocalCharacter character,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,ILocalQuestCatalog quests)
    {
        foreach(uint map in QuestRoomMaps(run.Definition!,room))character=LocalQuestsRules.AdvanceDungeon(character,assets,
            new(RoomKey(run,room)+":"+map,checked((int)run.Definition!.Id),LocalQuestDungeonEventKind.RoomCleared,MapId:map,Difficulty:run.Definition.Difficulty),quests);
        return character;
    }
    // 100CN 单人 C39 的玩家伤害行。剧情和罗什都要区分真击杀与脚本移除。
    public static bool PlayerDamageKill(LocalDungeonDeathCommand report,ushort player)
    {
        if(report.GmAuthorized||player is 0 or ushort.MaxValue||report.ReportedOwnerKey!=player
            ||!BodyMatches(report)||report.CompleteBody[30]!=1)return false;
        var row=report.CompleteBody.AsSpan()[31..];
        return BinaryPrimitives.ReadUInt16LittleEndian(row)==0x0111
            &&BinaryPrimitives.ReadUInt16LittleEndian(row[2..])==player
            &&BinaryPrimitives.ReadUInt64LittleEndian(row[4..])>0
            &&BinaryPrimitives.ReadUInt16LittleEndian(row[12..])>0&&report.CompleteBody[82]==0;
    }
    public static bool BodyMatches(LocalDungeonDeathCommand command)
    {
        var body=command.CompleteBody;
        return !body.IsDefault&&body.Length>=74&&body.Length==74+14*body[30]
            &&BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan())==command.ActorKey
            &&BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..])==command.ReportedOwnerKey;
    }
    public static string Input(LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonRoom room,
        ushort actor,LocalDungeonMonster monster,LocalDungeonDeathCommand report,string experienceHash,uint award,
        ushort cleanupBossActor=0,LocalScriptTerminalProof? scriptTerminal=null,bool unattributedDeath=false,LocalDungeonSummonKill? summoned=null,
        LocalStormLaneCleanupProof? stormCleanup=null)=>JsonSerializer.Serialize(
            new LocalDungeonDeathReceiptInput(report.GmAuthorized?GmSource:Source,stormCleanup is not null?LocalStormLaneRules.SourceVersion(stormCleanup):summoned is not null?LocalDungeonSummonRules.Version:unattributedDeath?UnattributedVersion:scriptTerminal is not null?LocalDungeonScriptTerminal.SourceVersion(scriptTerminal):ReportVersion(run,report,cleanupBossActor),account.Account,account.OwnerGuid,account.Epoch,account.Selected!.Id,
                run.RunId,run.Definition!.Id,run.Definition.MazeIndex,room.X,room.Y,room.MapId,RoomMaps(room),actor,
                monster.Code,monster.Level,monster.Type,monster.BlocksRoom,run.Definition.ResourceHash,
                run.Definition.ExperienceMultiplier,run.RewardLevel,experienceHash,award,report.GmAuthorized?(byte)0:(byte)1,report.GmAuthorized?(ushort)0:(ushort)39,
                Convert.ToBase64String(report.CompleteBody.AsSpan())){CleanupBossActor=cleanupBossActor,
                    SirocoDamage=unattributedDeath&&LocalSirocoDamage.Removal(run.Definition.Id,monster,report)?run.SirocoDamage:0,
                    CompanionActor=report.GmAuthorized||unattributedDeath||cleanupBossActor!=0||scriptTerminal is not null||summoned is not null||stormCleanup is not null?(ushort)0:ReportedCompanion(run,report),AiScriptIndex=monster.AiScriptIndex,Dummy=monster.Dummy,ScriptTerminal=scriptTerminal,SummonedActor=summoned,StormCleanup=stormCleanup});
    private static string ReportVersion(LocalDungeonState run,LocalDungeonDeathCommand report,ushort cleanupBossActor)=>
        report.GmAuthorized?GmVersion:cleanupBossActor!=0?BossCleanupVersion:ReportedCompanion(run,report)!=0?CompanionVersion:Version;
    // The native statistics identify a participant, not necessarily the final killer.
    // This explicit local policy credits an otherwise unowned death only when the
    // report names an explicitly supported actor generated in this run's loaded rooms.
    // 历史收据已冻结具体同伴。实时归属仍由 ReportedCompanion 逐项核实当前生成位和阵营。
    public static bool HasCompanionParticipation(LocalDungeonDeathCommand report,ushort actor)=>
        HasCompanionParticipation(report,actor,0xF111)||HasCompanionParticipation(report,actor,0x0211)
        ||HasCompanionParticipation(report,actor,0x0111);
    private static bool HasCompanionParticipation(LocalDungeonDeathCommand report,ushort actor,ushort nativeType)
    {
        if(report.GmAuthorized||actor is <402 or ushort.MaxValue||report.ReportedOwnerKey!=ushort.MaxValue||!BodyMatches(report))return false;
        var body=report.CompleteBody.AsSpan();
        for(int i=0;i<body[30];i++)
        {
            var row=body.Slice(31+14*i,14);
            if(BinaryPrimitives.ReadUInt16LittleEndian(row)==nativeType&&BinaryPrimitives.ReadUInt16LittleEndian(row[2..])==actor
                &&BinaryPrimitives.ReadUInt64LittleEndian(row[4..])>0&&BinaryPrimitives.ReadUInt16LittleEndian(row[12..])>0)return true;
        }
        return false;
    }
    public static ushort ReportedCompanion(LocalDungeonState run,LocalDungeonDeathCommand report)
    {
        if(run.RunId==Guid.Empty||run.Definition is not {} definition||report.ReportedOwnerKey!=ushort.MaxValue||!BodyMatches(report))return 0;
        if(run.Companions is {} team)
            foreach(var bot in team.Here(run))
                if(!team.Fallen.Contains(bot.Actor)&&
                    (HasCompanionParticipation(report,bot.Actor,0xF111)||HasCompanionParticipation(report,bot.Actor,0x0111)))
                    return bot.Actor;
        foreach(var apc in run.GmApcs)
            if(apc.Faction==LocalGmApcFaction.Friendly&&LocalGmApcRules.InRoom(apc,run)
                &&HasCompanionParticipation(report,apc.Actor,0xF111))return apc.Actor;
        foreach(var origin in LocalDungeonNavigation.OrderedRooms(definition))
        {
            if(!run.InitializedRooms.Contains((origin.X,origin.Y)))continue;
            ushort first=LocalDungeonNavigation.ActorBase(run with {Room=origin});
            for(int i=0;i<origin.Companions.Length;i++)
            {
                if(origin.Companions[i] is not {Type:5,Level:>0} companion
                    ||!companion.CreditsPlayerKills&&(companion.Code,companion.ScriptIndex) is not ((65006,0) or (2012,0 or 1) or (6114,0) or (1521,0)))continue;
                if(companion.Code==1521&&(definition.Id!=7123||origin.MapId!=53546))continue;
                ushort actor=checked((ushort)(first+origin.Monsters.Length+i));
                // I-0078 dungeon81 Ghent east gate: a native [character] companion that credits
                // player kills reports its participation with class 0x0111 instead of 0xF111.
                // Only companions already declared CreditsPlayerKills accept that class, so
                // summoned APCs and ordinary rows keep the 0xF111 requirement.
                if(HasCompanionParticipation(report,actor,0xF111)
                    ||companion.CreditsPlayerKills&&HasCompanionParticipation(report,actor,0x0111))return actor;
            }
        }
        // Preserve the existing APC selection order for permanent mixed reports.
        // Map [monster team]=0 freezes BlocksRoom=false. These friendly monster
        // actors can follow across rooms and report native 0211.
        foreach(var origin in LocalDungeonNavigation.OrderedRooms(definition))
        {
            if(!run.InitializedRooms.Contains((origin.X,origin.Y)))continue;
            ushort first=LocalDungeonNavigation.ActorBase(run with {Room=origin});
            for(int i=0;i<origin.Monsters.Length;i++)
            {
                if(origin.Monsters[i] is not {BlocksRoom:false,Type:<3,Dummy:false,AiScriptIndex:null,JoustAnchor:null})continue;
                ushort actor=checked((ushort)(first+i));
                if(actor!=report.ActorKey&&HasCompanionParticipation(report,actor,0x0211))return actor;
            }
        }
        return 0;
    }
    public static bool IsBossCleanupReport(LocalDungeonDeathCommand report,LocalDungeonMonster monster)=>
        BodyMatches(report)&&report.ReportedOwnerKey==ushort.MaxValue&&report.CompleteBody[30]==0&&(monster.Type<3||monster.Dummy);
    // 电影可能先送来占位怪，再送来最后的首领。占位怪的提交依赖首领收据，
    // 即使它的 actor 较小，也必须让本房已排队的真实首领先完成校验。
    public static IEnumerable<ushort> PendingCleanupOrder(LocalDungeonState run)
    {
        if(run.PendingBossCleanup.Count<2)return run.PendingBossCleanup.Keys;
        var room=LocalWisdomStory.Room(run);
        int first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        return run.PendingBossCleanup.Keys.OrderByDescending(actor=>
            actor>=first&&actor-first<room.Monsters.Length&&room.Monsters[actor-first] is {Type:3,Dummy:false})
            .ThenBy(actor=>actor);
    }
    // dungeon164 树精繁殖地 boss room map91638: the Flare-worm adds 61601/61603 are
    // removed by the native boss script with a zero-row reason7 report (owner=FFFF)
    // while the Type3 木本植物 boss dies normally. Without binding these cleanup
    // rows the blocking room never clears and settlement stays pending.
    public static bool TreantBreedingRoom(LocalDungeonRoom room)=>room is {MapId:91638,Monsters.Length:8}
        &&room.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{107000183,61601,61601,61601,61601,61604,63395,61603})
        &&room.Monsters[0] is {Type:3,Dummy:false};
    public static bool IsTreantBreedingCleanup(LocalDungeonRoom room,int index,uint dungeonId)
        =>dungeonId==164&&TreantBreedingRoom(room)&&index is >0 and <8
            &&room.Monsters[index] is {Type:0,Dummy:false,AiScriptIndex:null};
    public static bool IsTreantBreedingRemoval(LocalDungeonDeathCommand report)
        =>BodyMatches(report)&&report.ReportedOwnerKey==ushort.MaxValue&&report.CompleteBody.Length==74
            &&report.CompleteBody[30]==0&&report.CompleteBody[68]==7;
    // 追击歼灭战(85) map92426 房间(0,1) 的 4 个「逃跑的士兵」(65682)：开战后由 AI 脚本
    // 逃出场，客户端以零行 owner=FFFF reason6（撤离，不是电影销毁 reason7）上报脚本移除。
    // 它们不是可击杀单位，只把对应生成行记为移除，房间才能清理开门。
    public static bool IsCounterAttackFleeCleanup(LocalDungeonRoom room,int index,uint dungeonId)
        =>dungeonId==85&&room is {X:0,Y:1,MapId:92426}
            &&index>=0&&index<room.Monsters.Length
            &&room.Monsters[index] is {Code:65682,Type:0,Dummy:false,AiScriptIndex:null};
    // 雾都赫伊斯(92)的Boss房会在结尾电影里销毁Type3的登场Boss(范·弗拉丁107000145/
    // 暴走族107000147)：客户端报零行 owner=FFFF reason7。房间内真正的战斗Boss
    // (派普·乔56033等)必须先有正常死亡收据，CommittedCleanupBoss 会校验这一点；
    // 这里只放行这两张已冻结Boss地图里的电影销毁行，其它Type3仍要求正常死亡。
    public static bool IsHazeCityEndingMovieBoss(LocalDungeonRoom room,int index,uint dungeonId)
        =>dungeonId==92&&room.MapId is 91247 or 91277&&index>=0&&index<room.Monsters.Length
            &&room.Monsters[index] is {Type:3,Dummy:false,AiScriptIndex:null,Code:107000145 or 107000147}
            &&room.Monsters.Any(value=>value.Type>=3&&!value.Dummy&&value.Code is not (107000145 or 107000147));
    // 任务 3190 进入副本 15。57979 的 ACT 按剩余数量启用电影 117/118，
    // 只允许三只 63525 中的最后一只由电影清理。其余两只须有更早的死亡收据。
    public static bool IsPalaceOfLoadEndingBoss(LocalDungeonRoom room,int index,uint dungeonId)
        =>dungeonId==15&&room.MapId==57979&&index>=0&&index<room.Monsters.Length
            &&room.Monsters[index] is {Code:63525,Type:3,Dummy:false,AiScriptIndex:null}
            &&room.Monsters.Count(m=>m is {Code:63525,Type:3,Dummy:false,AiScriptIndex:null})==3;
    // 机械王座(5114) 4862/map312205：一阶段卢克 74637(Type3 fixed boss) 在转阶段时由
    // ACT 直接消失，客户端报零行 owner=FFFF reason5；必须记为已移除，否则后续 dummy
    // 70216 的电影销毁依赖「每个 Boss 都有更早死亡」永远不成立，房间清不掉（I-0129）。
    public static bool IsTransformedBossRemoval(LocalDungeonDeathCommand report,uint monsterCode,uint dungeonId)
        =>dungeonId==5114&&monsterCode==74637
            &&BodyMatches(report)&&report.ReportedOwnerKey==ushort.MaxValue&&report.CompleteBody.Length==74
            &&report.CompleteBody[30]==0&&report.CompleteBody[68]==5;
    // 恐怖的栖息地(312) 的 Type3 Boss 由 ACT 剧情直接 SET HP 0 击杀（不是电影销毁，
    // 房内也没有第二个真实战斗 Boss 可作依赖）：客户端只报零行 owner=FFFF reason7，
    // 且会每 5 秒重试。这里只放行副本 312 的 Type3 生成行（实测 maze2 map76928 的
    // 74653），作为零奖励/零经验的 unattributed 死亡收据，让房间通关并进入 C117 结算。
    // I-0135：皇家娱乐(291100317) maze6 Boss 房 map59860 的 70216(Type3) 同样报零行 owner=FFFF reason7，同规则放行。
    // I-0133：黑暗都市(291100308) maze3 的 Boss 房 map59593 同样只报零行 owner=FFFF
    // reason7（107002763，房内唯一 Type3），任务5962 是 ClearMap 59593，按同规则放行。
    public static bool IsScriptedBossDeath(LocalDungeonDeathCommand report,byte monsterType,uint dungeonId)
        =>dungeonId is 312 or 291100308 or 291100317&&monsterType>=3
            &&BodyMatches(report)&&report.ReportedOwnerKey==ushort.MaxValue&&report.CompleteBody.Length==74
            &&report.CompleteBody[30]==0&&report.CompleteBody[68]==7;
    // 混沌王座(100002481)最终Boss 109013171在剧情终结时只报零行owner=FFFF reason7。
    // 同房还有另一只真实战斗Boss，因此仅绑定其地图和生成代码，不放宽其它Boss。
    public static bool IsChaosThroneBossDeath(LocalDungeonDeathCommand report,LocalDungeonRoom room,int index,uint dungeonId)
        =>dungeonId==100002481&&room.MapId==100003308&&index>=0&&index<room.Monsters.Length
            &&room.Monsters[index] is {Code:109013171,Type:3,Dummy:false,AiScriptIndex:null}
            &&BodyMatches(report)&&report.ReportedOwnerKey==ushort.MaxValue&&report.CompleteBody.Length==74
            &&report.CompleteBody[30]==0&&report.CompleteBody[68]==7;
    // 结尾电影销毁的 Type3 Boss 只认零行 owner=FFFF reason7 这一种原生形状，
    // 普通击杀（有统计行或玩家归属）不得借用这条清理路径。
    public static bool IsCinematicBossCleanup(LocalDungeonDeathCommand report,LocalDungeonRoom room,int index,uint dungeonId)
        =>BodyMatches(report)&&report.ReportedOwnerKey==ushort.MaxValue&&report.CompleteBody.Length==74
            &&report.CompleteBody[30]==0&&report.CompleteBody[68]==7
            &&(IsHazeCityEndingMovieBoss(room,index,dungeonId)||IsPalaceOfLoadEndingBoss(room,index,dungeonId));
    // 本地兼容策略：这些怪物模板会投掷会自伤的手雷/爆炸物
    // （1082 = Statue，投掷 PassiveObject Grenade）。
    public static bool AllowsSelfInflictedDeath(LocalDungeonMonster monster)=>monster.Code==1082;
    public static bool SelfParticipantDeath(LocalDungeonDeathCommand report)
    {
        if(!BodyMatches(report)||report.ReportedOwnerKey!=ushort.MaxValue)return false;
        var body=report.CompleteBody.AsSpan();int rows=body[30];
        if(rows<1)return false;
        for(int i=0;i<rows;i++)
            if(BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(33+14*i,2))!=report.ActorKey)return false;
        return true;
    }
    // Native 03CE2ACE keeps FFFF when no associated attacker exists; it is
    // independent of the reason byte written at 03CE33F9. Observed ordinary
    // room reports have reason0, not cinematic DESTROY reason7. Accept the
    // death only under the existing local delegation policy; no kill credit.
    // 新根特剧情副本里跟随玩家的剧情同伴/演员由 ACT 在过场中销毁时，客户端也会报
    // 零行 owner=FFFF reason7，但 actor 落在 companions 段而不是 monster 段；它们
    // 不阻塞房间也不参与掉落，直接接受为空操作（不发 N38）。
    public static bool IsStoryCompanionRemoval(LocalDungeonState run,LocalDungeonRoom room,LocalDungeonDeathCommand report)
    {
        if(run.Definition is not {} definition||definition.Id is not (100000196 or >=291100420 and <=291100424))return false;
        if(!BodyMatches(report)||report.ReportedOwnerKey!=ushort.MaxValue)return false;
        var body=report.CompleteBody;
        if(body.Length!=74||body[30]!=0||body[68]!=7)return false;
        if(definition.Id==100000196)
        {
            int escort=LocalWisdomStory.StormEscortIndex(definition,definition.Start);
            return escort>=0&&run.InitializedRooms.Contains((0,0))&&LocalWisdomStory.Loaded(run)
                &&room.MapId==100000488&&report.ActorKey==LocalDungeonNavigation.ActorBase(run with {Room=definition.Start})+escort;
        }
        int first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        long index=report.ActorKey-(long)first;
        return index>=room.Monsters.Length&&index<room.Monsters.Length+room.Companions.Length;
    }
    // 新根特剧情副本（根特内部291100420 / 被占领的皇宫291100421）的 Boss 由剧情
    // ACT 直接销毁（SET HP 0 或 [ai character] 脚本），客户端只报零行 owner=FFFF、
    // tail=0（不是普通玩家击杀）。按零奖励、零经验脚本移除放行；真实战斗击杀仍是
    // 玩家归属，不受影响。
    // 新剧情副本（根特/皇宫/根特收复战/痛苦地下室/暗黑神殿/悲鸣洞穴/复活圣殿…）的
    // 剧情 Boss 由客户端 ACT 脚本终结：零参与者、owner=FFFF、完整 C39、尾部 reason0，
    // 没有可归属的玩家击杀行。只在 291100420..291100460 这批剧情副本里按脚本死亡接受。
    public static bool IsScriptedStoryBossDeath(LocalDungeonDeathCommand report,LocalDungeonMonster monster,uint dungeonId)
        =>(dungeonId is 100000006 or >=100000326 or >=291100420 and <=291100460)&&monster is {Type:3,Dummy:false}
            &&BodyMatches(report)&&report.ReportedOwnerKey==ushort.MaxValue&&report.CompleteBody.Length==74
            &&report.CompleteBody[30]==0&&report.CompleteBody[68]==0;    public static bool IsUnattributedDeath(LocalDungeonDeathCommand report,LocalDungeonMonster monster)
    {
        if(report.GmAuthorized||!BodyMatches(report)||report.ReportedOwnerKey!=ushort.MaxValue
            ||monster.Type>=3||monster.Dummy||monster.AiScriptIndex is not null)return false;
        var body=report.CompleteBody.AsSpan();int rows=body[30];
        if(body[68+14*rows]!=0)return false;
        for(int i=0;i<rows;i++)
        {
            var row=body.Slice(31+14*i,14);
            if(BinaryPrimitives.ReadUInt16LittleEndian(row)!=0x0211
                ||BinaryPrimitives.ReadUInt64LittleEndian(row[4..])==0||BinaryPrimitives.ReadUInt16LittleEndian(row[12..])==0)return false;
        }
        return true;
    }
    // 玩家参与伤害、最终一击来自客户端本地助手（宠物/召唤/APC等无服务端actor）
    // 时，原生上报 owner=FFFF，但统计行仍以 0x0111 玩家行为首行（后续可能附带
    // APC/敌方行）。只对普通形状接受这条无归属死亡，避免房间卡在最后一只。
    public static bool PlayerAssistedKill(LocalDungeonDeathCommand report,LocalDungeonMonster monster,ushort player)
    {
        if(report.GmAuthorized||!BodyMatches(report)||report.ReportedOwnerKey!=ushort.MaxValue)return false;
        if(monster.Dummy)return false;
        // Type3 的 Boss/AIC 击杀必须走正式归属或剧情终点绑定：剧情节点的 SET HP 0
        // 也会报 owner=FFFF + 玩家 0111 统计行，把它当成"助手补尾刀"会绕过终点合同。
        if(monster.Type>=3)return false;
        var body=report.CompleteBody.AsSpan();int rows=body[30];
        if(rows is <1 or >8||body[68+14*rows]!=0)return false;
        for(int i=0;i<rows;i++)
        {
            var row=body.Slice(31+14*i,14);
            ushort kind=BinaryPrimitives.ReadUInt16LittleEndian(row);
            ushort actor=BinaryPrimitives.ReadUInt16LittleEndian(row[2..]);
            ulong damage=BinaryPrimitives.ReadUInt64LittleEndian(row[4..]);
            ushort hits=BinaryPrimitives.ReadUInt16LittleEndian(row[12..]);
            if(i==0)
            {
                // 首行必须是当前玩家的 0x0111 伤害统计，证明玩家真实参与了这次击杀。
                if(kind!=0x0111||actor!=player||damage==0||hits==0)return false;
                continue;
            }
            // 附带行允许 APC(0xF111)/敌我互伤(0x0211)/玩家(0x0111)，其余形状拒绝。
            if(kind is not (0x0111 or 0xF111 or 0x0211)||actor==0||damage==0)return false;
        }
        return true;
    }
    // 参与者actor是否是同一副本内其它房间真实生成的普通怪（Boss/环境火从别的
    // 房间造成死亡时原生会这样记录）。只用于无归属死亡的房间清理证明。
    public static bool GeneratedOrdinaryActor(LocalDungeonState run,LocalDungeonRoom current,ushort actor)
    {
        try
        {
            foreach(var room in LocalDungeonNavigation.OrderedRooms(run.Definition!))
            {
                if(room.X==current.X&&room.Y==current.Y)continue;
                int index=actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
                if(index>=0&&index<room.Monsters.Length&&room.Monsters[index] is {Type:<3,Dummy:false,AiScriptIndex:null})return true;
            }
        }
        catch(InvalidDataException){return false;}
        return false;
    }
    // Enemy-only damage statistics are not player kill credit. Every participant
    // must be another ordinary monster from this exact generated room.
    public static bool UnattributedParticipantsInRoom(LocalDungeonState run,LocalDungeonRoom room,LocalDungeonDeathCommand report)
    {
        if(!BodyMatches(report))return false;
        var body=report.CompleteBody.AsSpan();ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        for(int i=0;i<body[30];i++)
        {
            ushort actor=BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(33+14*i,2));int index=actor-first;
            // 自爆/自伤死亡时唯一参与者就是死者自身；其余参与者仍必须是本房间真实
            // 生成的普通怪，或者（跨房间击杀，如克雷发电站101 被前一房间普通怪的
            // Boss 业火烧死）本副本其它房间真实生成的普通怪 + 0x0211 敌方统计行。
            if(actor==report.ActorKey)continue;
            if(index>=0&&index<room.Monsters.Length)
            {
                if(room.Monsters[index] is not {Type:<3,Dummy:false,AiScriptIndex:null})return false;
                continue;
            }
            if(BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(31+14*i,2))!=0x0211
                ||!GeneratedOrdinaryActor(run,room,actor))return false;
        }
        return true;
    }
    // I-0106 dungeon101 Krei power station: a boss-room fire can kill the last monster of an
    // earlier room. The native report then names an attacker generated in a different room, so
    // the same-room rule above rejects it and the room never clears. Accept it only as an
    // unattributed cleanup: every participant must still be a real ordinary spawn of this run
    // and the death keeps zero experience, zero drops and zero quest progress. Fabricated
    // actors stay rejected because they never resolve to a generated spawn.
    // I-0110 dungeon104 Grandy power station: a client scene NPC / environment object (actor
    // outside every generated spawn range, observed 1338) can also land the last hit. Those
    // high actor keys are admitted as well; a fabricated low key (999) still fails.
    public static bool UnattributedParticipantsInOtherRooms(LocalDungeonState run,LocalDungeonRoom room,LocalDungeonDeathCommand report)
    {
        if(!BodyMatches(report)||run.Definition is not {} definition)return false;
        var body=report.CompleteBody.AsSpan();
        if(body[30]==0)return false;
        for(int i=0;i<body[30];i++)
        {
            ushort actor=BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(33+14*i,2));
            if(actor==report.ActorKey)return false;
            if(GeneratedOrdinaryActor(run,definition,actor)||actor>=1024)continue;
            return false;
        }
        return true;
    }
    private static bool GeneratedOrdinaryActor(LocalDungeonState run,LocalDungeonDefinition definition,ushort actor)
    {
        foreach(var origin in LocalDungeonNavigation.OrderedRooms(definition))
        {
            if(!run.InitializedRooms.Contains((origin.X,origin.Y)))continue;
            ushort first=LocalDungeonNavigation.ActorBase(run with {Room=origin});int index=actor-first;
            if(index<0||index>=origin.Monsters.Length)continue;
            if(origin.Monsters[index] is {Type:<3,Dummy:false,AiScriptIndex:null})return true;
        }
        return false;
    }
    // A local compatibility policy, not proof of the native client's death cause:
    // uncredited ordinary/dummy objects may finish only an already defeated boss room.
    // Every non-dummy boss must have an earlier attributed permanent death receipt.
    public static ushort CommittedCleanupBoss(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room,long beforeRevision=long.MaxValue,ushort cleanupActor=0,
        LocalDungeonDeathCommand? endingReport=null)
    {
        if(run.Definition is not {} definition)throw new InvalidDataException("Uncredited cleanup is outside the boss room");
        if(room.X!=definition.BossX||room.Y!=definition.BossY)
        {
            // 希望的控制器若上报 GET OUT，只提交本房生成位的无奖励退场。
            if(definition is {Id:LocalOperationHope.Dungeon,Hope:not null}
                &&endingReport is {ReportedOwnerKey:ushort.MaxValue,CompleteBody.Length:74} hope
                &&hope.ActorKey==cleanupActor&&BodyMatches(hope)&&hope.CompleteBody[68]==7)
            {
                int index=cleanupActor-LocalDungeonNavigation.ActorBase(run with {Room=room});
                if(index>=0&&index<room.Monsters.Length&&LocalOperationHope.Controller(definition,room.Monsters[index]))
                    return cleanupActor;
            }
            // 第一次觉醒剧情副本(7123)：客户端切到剧情/过场层时，会用零行 owner=FFFF
            // reason7 移除房间里的剧情演员（实测痛苦之村列瑟芬房间(3,0) map70183 的
            // 70155）。该 spawn 阻塞房间，不接受脚本移除则过场结束的 MOVE MAP 会因
            // "uncommitted blocking spawns" 被拒而卡死。无 Boss 依赖、无经验/掉落。
            if(definition.Id==7123&&room.CinematicLayer is not null&&cleanupActor!=0
                &&room.Monsters.All(m=>m.Type!=3)
                &&endingReport is {CompleteBody.Length:74} story
                &&story.CompleteBody[30]==0&&story.CompleteBody[68]==7)return cleanupActor;
            // 追击歼灭战(85)：4 个「逃跑的士兵」是脚本撤离对象而非Boss房清理，
            // 客户端实测上报 owner=FFFF、零参与者、reason6（逃跑撤离）的完整 C39。
            // 允许同样的未归属清理把对应生成行记为移除，房间才能清理开门。
            if(cleanupActor!=0&&endingReport is {CompleteBody.Length:74} flee
                &&flee.CompleteBody[30]==0&&flee.CompleteBody[68] is 6 or 7
                &&definition.Id==85
                &&IsCounterAttackFleeCleanup(room,cleanupActor-LocalDungeonNavigation.ActorBase(run with {Room=room}),definition.Id))
                return cleanupActor;
            // 剧情副本（新根特 291100420-291100424、痛苦地下室/暗黑神殿/悲鸣洞穴等
            // 291100428-291100460、巡视者的安息处 100000006、天空之城下层 100000326）：
            // 房间过关后剧情 ACT 一次性销毁组内演员，客户端对每只报零行 owner=FFFF
            // reason6/7；非 Boss 房、无 Boss 依赖、零奖励，接受为移除，否则房间不清、
            // 门不开（实测 291100423 map292106599 剩余占位怪、100000326 maze4
            // map100001160 的移动剧情 Boss 109011603）。
            if((definition.Id is (>=291100420 and <=291100460) or 100000006 or >=100000326)&&cleanupActor!=0
                &&endingReport is {CompleteBody.Length:74} storyArc
                &&storyArc.CompleteBody[30]==0&&storyArc.CompleteBody[68] is 6 or 7)return cleanupActor;
            // 夜之魔天楼(291100373) 是一条剧情走廊：各房间里的剧情 NPC（嗅猎者凯
            // 107013245/107013246、向导 62961 等）在小怪清完后由 ACT 脚本移除，客户端
            // 报零行 owner=FFFF reason7。非 Boss 房、无 Boss 依赖、零奖励，必须记为
            // 已移除，否则房间永远清不掉、门不开（实测 map651004 与 map651006）。
            if(definition.Id==291100373&&cleanupActor!=0
                &&endingReport is {CompleteBody.Length:74} tower
                &&tower.CompleteBody[30]==0&&tower.CompleteBody[68]==7)return cleanupActor;
            throw new InvalidDataException("Uncredited cleanup is outside the boss room");
        }
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room}),dependency=0;
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if((room.Monsters[i].Type!=3||room.Monsters[i].Dummy)&&!LocalWisdomRules.IsWatcherBoss(definition,room.Monsters[i]))continue;
            ushort boss=checked((ushort)(first+i));
            // The uncredited object itself may be a boss removed by the ending
            // movie; every other non-dummy boss still needs an earlier receipt.
            if(boss==cleanupActor)continue;
            if(!run.DeadActors.Contains(boss)||!assets.Receipts.TryGetValue(DeathKey(run,room,boss),out var receipt)
                ||receipt.Revision>=beforeRevision)
                throw new InvalidDataException("Uncredited cleanup requires an earlier committed death for every boss");
            ReadCommittedDeath(account,assets,run,room,boss);
            if(dependency==0)dependency=boss;
        }
        if(dependency==0)
        {
            // 剧情/场景Boss房（如布万加修炼场 141 maze3 map92139）：房间里唯一Type3
            // 是dummy Boss，客户端在演出结束时以 owner=FFFF、零行 reason7 上报场景
            // 对象移除，没有可依赖的真实Boss击杀。仅对这种"结束电影零行reason7"
            // 放行自依赖的脚本移除（不发经验/掉落），其余无Boss依赖的清理仍拒绝。
            if(cleanupActor!=0&&room.Monsters.All(m=>m.Type!=3||m.Dummy)
                &&endingReport is {CompleteBody.Length:74} ending
                &&ending.CompleteBody[30]==0&&ending.CompleteBody[68]==7)return cleanupActor;
            throw new InvalidDataException("Uncredited cleanup has no generated boss dependency");
        }
        return dependency;
    }
    public static LocalDungeonDeathReceiptResult ReadCommittedDeath(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room,ushort actor,bool allowScriptTerminal=true)
    {
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});int index=actor-first;
        string key=DeathKey(run,room,actor);
        if(index<0||index>=room.Monsters.Length||!run.DeadActors.Contains(actor)||!assets.Receipts.TryGetValue(key,out var receipt)
            ||receipt.Key!=key||receipt.Revision<=0||receipt.Revision>assets.Revision)
            throw new InvalidDataException("A committed spawn death receipt is missing");
        try
        {
            if(LocalWisdomRules.Supported(run.Definition?.Id))LocalWisdomRules.RequireEntry(assets,run);
            if(LocalStormLaneRules.Supported(run.Definition!.Id))LocalStormLaneRules.RequireEntry(assets,run);
            if(run.Definition.Hope is not null&&!LocalHopeAdmission.HasEntry(assets,run))
                throw new InvalidDataException("Operation Hope admission is absent");
            if(LocalRubyCurse.Supported(run.Definition!.Id))LocalRubyCurse.RequireEntry(assets,run);
            if(run.Definition.Abaddon)LocalAbaddonRules.RequireEntry(assets,run);
            var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)??throw new InvalidDataException("Death input is absent");
            if(!SupportedDeathSource(input))throw new InvalidDataException("Committed death source is invalid");
            var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)??throw new InvalidDataException("Death result is absent");
            LocalChaosStory.ValidateCommitted(account,assets,run,room,input,result,receipt);
            var body=Convert.FromBase64String(input.Body).ToImmutableArray();
            if(body.Length<74)throw new InvalidDataException("Committed death report is incomplete");
            bool gm=input.Source==GmSource&&input.Version==GmVersion;
            var report=new LocalDungeonDeathCommand(actor,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]),body){GmAuthorized=gm};
            var receiptRun=run with {Room=room,InCinematicLayer=false};
            if(gm&&(input.CleanupBossActor!=0||body.Length!=74||body[30]!=0))throw new InvalidDataException("Committed GM death source is invalid");
            if(run.Definition.Id==LocalWeiyangStory.Dungeon&&room.MapId==400000708&&input.ScriptTerminal is null
                &&(run.Room is not {} stage||!LocalWeiyangStory.Layer(run.Definition,stage)
                    ||stage.CinematicLayer!=room||!run.InitializedLayers.Contains((room.X,room.Y))
                    ||!result.RoomCleared||!result.DungeonCleared))
                throw new InvalidDataException("Weiyang boss death differs from its loaded story layer");
            if(input.StormCleanup is not null)
            {
                if(!allowScriptTerminal)throw new InvalidDataException("Storm Lane cleanup cannot satisfy another script dependency");
                LocalStormLaneRules.ValidateCommitted(account,assets,run,room,input,result,receipt);
            }
            else if(input.ScriptTerminal is not null)
            {
                bool cinematic=input.ScriptTerminal.Cinematic is {} binding&&binding==LocalDungeonCinematicDestroy.Rule(room,index);
                if(!allowScriptTerminal||!cinematic&&(input.ScriptTerminal.Cinematic is not null||index!=0||!LocalDungeonScriptTerminal.IsTarget(run,room,room.Monsters[index])))
                    throw new InvalidDataException("Script terminal is not a valid dependency or room target");
                LocalDungeonScriptTerminal.ValidateCommitted(input,result,receipt,dependency=>
                {
                    var dependencyRoom=input.ScriptTerminal.QuestId==12176?run.Definition.Rooms.Single(r=>r.MapId==100000485):room;
                    var dependencyResult=ReadCommittedDeath(account,assets,run,dependencyRoom,dependency,false);
                    var dependencyReceipt=assets.Receipts[DeathKey(run,dependencyRoom,dependency)];
                    var dependencyInput=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(dependencyReceipt.Input)
                        ??throw new InvalidDataException("Script terminal dependency input is absent");
                    return(dependencyInput,dependencyResult,dependencyReceipt);
                });
            }
            else if(input.SummonedActor is not null)
                LocalDungeonSummonRules.ValidateCommitted(input,assets,receipt.Revision);
            else if(input.CompanionActor!=0)
            {
                // 只在回放副本中恢复这张收据的参与者。归属核验与收据重建共用相同的房间和存活状态。
                if(run.Companions is {} team)
                    receiptRun=receiptRun with {Companions=team with {
                        Current=team.Rooms.GetValueOrDefault((room.X,room.Y,room.MapId)),
                        Fallen=team.Fallen.Remove(input.CompanionActor)}};
                if(ReportedCompanion(receiptRun,report)!=input.CompanionActor)
                    throw new InvalidDataException("Committed companion attribution is invalid");
            }
            else if(input.Version==UnattributedVersion)
            {
                // 回放必须和提交时用同一套放行条件：自爆/自伤在 Boss 房也被接受，
                // 跨房间击杀（克雷 101）与场景 NPC/环境道具走 InOtherRooms。否则会出现
                // "第一次提交成功、读回收据时却拒"的拆台行为。
                bool selfInflicted=SelfParticipantDeath(report)&&AllowsSelfInflictedDeath(room.Monsters[index]);
                bool scriptedBoss=IsScriptedBossDeath(report,room.Monsters[index].Type,input.Dungeon)||IsChaosThroneBossDeath(report,room,index,input.Dungeon)
                    ||run.Gate==LocalTutorialRules.Gate&&LocalTutorialRules.EmpireEnding(report,input.Dungeon,room.MapId,room.Monsters[index])
                    ||run.Gate==LocalSirocoRun.Gate&&input.SirocoDamage==LocalSirocoDamage.Lethal
                        &&LocalSirocoDamage.Removal(input.Dungeon,room.Monsters[index],report);
                bool transformedBoss=IsTransformedBossRemoval(report,room.Monsters[index].Code,input.Dungeon);
                bool aicBoss=IsScriptedStoryBossDeath(report,room.Monsters[index],input.Dungeon);
                if(!scriptedBoss&&!transformedBoss&&!aicBoss&&(room.X==run.Definition!.BossX&&room.Y==run.Definition.BossY&&!selfInflicted
                    ||!(UnattributedParticipantsInRoom(run,room,report)
                        ||UnattributedParticipantsInOtherRooms(run,room,report))
                    ||LocalDungeonCinematicDestroy.Rule(room,index) is not null||LocalDungeonScriptTerminal.IsTarget(run,room,room.Monsters[index])))
                    throw new InvalidDataException("Unattributed death cannot bypass boss or script qualification");
            }
            else if(input.CleanupBossActor==0)
            {
                // 组队副本：已提交的击杀归属可以是本局队员（与接收时的 teammate 规则一致）。
                if((report.ReportedOwnerKey!=account.Selected!.Id&&!run.PartyActors.Contains(report.ReportedOwnerKey)
                        ||report.ReportedOwnerKey is 0 or ushort.MaxValue)
                    &&!PlayerAssistedKill(report,room.Monsters[index],account.Selected!.Id))
                    throw new InvalidDataException($"Committed player death attribution is invalid [actor={actor},version={input.Version},owner={report.ReportedOwnerKey},character={account.Selected?.Id},companion={input.CompanionActor},cleanup={input.CleanupBossActor},script={input.ScriptTerminal is not null},room={room.X},{room.Y},map={room.MapId}]");
            }
            else
            {
                bool treant=input.Dungeon==164&&IsTreantBreedingCleanup(room,index,input.Dungeon)&&IsTreantBreedingRemoval(report);
                if(!(IsBossCleanupReport(report,room.Monsters[index])||treant
                        ||IsCinematicBossCleanup(report,room,index,input.Dungeon))||input.ExperienceAward!=0||result.ExperienceAward!=0
                    ||result.Drops.IsDefault||!LocalWisdomRules.IsPillarRewardActor(run,room.Monsters[index])
                        &&(!result.Drops.IsEmpty||result.DropRuleHash.Length!=0))
                    throw new InvalidDataException("Uncredited cleanup cannot grant experience or drops");
                if(CommittedCleanupBoss(account,assets,run,room,receipt.Revision,input.Actor,report)!=input.CleanupBossActor)
                    throw new InvalidDataException("Cleanup differs from its committed boss dependency");
            }
            if(!BodyMatches(report)||Input(account,receiptRun,room,actor,room.Monsters[index],report,input.ExperienceHash,input.ExperienceAward,input.CleanupBossActor,input.ScriptTerminal,input.Version==UnattributedVersion,input.SummonedActor,input.StormCleanup)!=receipt.Input
                ||result.Actor!=actor||result.ExperienceAward>input.ExperienceAward||result.Totals.IsDefault||result.Totals.Length!=4
                ||result.Maps.IsDefault||!result.Maps.SequenceEqual(RoomMaps(room))||result.DungeonCleared&&!result.RoomCleared)
                throw new InvalidDataException("Committed death input/result differs from the frozen spawn qualification");
            // Older no-drop receipts remain valid. A drop-bearing receipt must
            // prove all generated identities and preserve its original rule hash.
            if(result.Drops.IsDefault || result.DropRuleHash.Length!=0 &&
                (result.DropRuleHash.Length!=64 || !result.DropRuleHash.All(Uri.IsHexDigit))
                || !result.Drops.IsEmpty && result.DropRuleHash.Length!=64)
                throw new InvalidDataException("Committed ground rewards lack complete rule provenance");
            // Native PVF rewards are qualified by the frozen death receipt and
            // the generic ground-row checks below.  Historical receipts that
            // explicitly carry the retired Oculus marker still need their
            // legacy projection stripped before the generic dungeon restriction
            // check; a native receipt never enters that custom validator.
            var ordinary=result.OculusBossPolicy is null?result:
                LocalOculusBossDropRules.ValidateCommitted(assets,run,room,input,result,receipt);
            if(result.Drops.Any(d=>d.Reward.Weiyang is not null))
            {
                if(run.Definition.WeiyangDrops is not {} table||result.DropRuleHash!=table.Hash
                    ||input.Version!=Version||report.ReportedOwnerKey!=account.Selected!.Id&&!run.PartyActors.Contains(report.ReportedOwnerKey)
                    ||!result.Drops.Select(d=>d.Reward).SequenceEqual(table.Roll(run,room,actor,room.Monsters[index],assets)))
                    throw new InvalidDataException("Weiyang drops differ from their admitted floor and frozen roll");
                // Only this verified pool is exempt from the ordinary item prohibition.
                ordinary=ordinary with {Drops=[],DropRuleHash=""};
            }
            LocalDungeonApcDropRules.ValidateCommitted(run,room.Monsters[index],input,ordinary);
            if((run.Definition!.DisableExperience||room.Monsters[index].ElevatorController||room.Monsters[index].AiScriptIndex is not null)&&(input.ExperienceAward!=0||result.ExperienceAward!=0)
                ||(run.Definition.DisableDrops||room.Monsters[index].ElevatorController||room.Monsters[index].AiScriptIndex is not null&&ordinary.ApcIndependentPolicy is null)&&(!ordinary.Drops.IsEmpty||ordinary.DropRuleHash.Length!=0))
                throw new InvalidDataException("Committed death violates the dungeon reward restrictions");
            LocalDungeonDropRules.ValidateDrops(run,room,actor,account.Selected!.Id,result.Drops);
            if(room.Monsters[index].EndGuideGuest&&(input.ExperienceAward!=0||result.ExperienceAward!=0
                ||run.Definition is not {Id:LocalWisdomRules.EndGuide,WisdomReward.EndGuideGuest:{} guest}
                ||guest.Code!=room.Monsters[index].Code||result.Drops is not [var prize]||prize.Reward!=guest.Reward))
                throw new InvalidDataException("Committed guest death differs from its End Guide admission");
            LocalWisdomRules.RequirePillarDeathRewards(account,assets,run,room,input,result,receipt.Revision);
            RequireActorRewardShape(input,result);
            LocalDungeonFirstHuntRules.ValidateCommitted(assets,input,result,receipt);
            LocalAwakeningMaterialDropRules.ValidateCommitted(run,room.Monsters[index],input,ordinary);
            if(input.CleanupBossActor!=0&&result.QuestDrop is not null)throw new InvalidDataException("Boss cleanup cannot generate quest items");
            LocalQuestDrops.ValidateReceipt(result.QuestDrop,receipt,run,key,room.Monsters[index].Code,room.Monsters[index].AiScriptIndex is null?(byte)1:(byte)2);
            return result with {CleanupBossActor=input.CleanupBossActor,ScriptedRemoval=input.ScriptTerminal is not null||input.StormCleanup is not null,UnattributedDeath=input.Version==UnattributedVersion};
        }
        catch(Exception error) when(error is JsonException or FormatException or ArgumentException)
        {throw new InvalidDataException("Committed death receipt is malformed",error);}
    }
}

/// <summary>The explicitly delegated local combat policy. The client computes
/// HP and reports death; this owner validates generated identities and commits
/// permanent full-input receipts, progression and clear facts together.</summary>
public sealed class LocalDungeonCombatExecutor(ILocalAssetsStore store,ILocalQuestCatalog quests,
    ILocalProgressionCatalog progression,ILocalDungeonExperienceCatalog experience,ICommandExecutor inner,
    bool enabled=false,ILocalDungeonDropCatalog? drops=null,ILocalSkillCatalog? skills=null,Func<uint,LocalItemTemplate?>? questItems=null,
    ILocalAwakeningMaterialDropCatalog? materialDrops=null,ILocalOculusCatalog? oculus=null,
    TimeProvider? timeProvider=null,Func<uint,uint>? oculusRandom=null,ILocalOculusBossEquipmentCatalog? oculusEquipment=null,Func<long>? clock=null,
    bool legacyOculusRewards=true,bool enableServerQuestDropRolls=true,bool nativeDropOnly=false,
    ILocalDungeonObjectDropCatalog? objectDrops=null,ILocalPetGrowthCatalog? petGrowth=null,
    LocalExileRules? exile=null,Func<uint>? exileRandom=null) : ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(enabled&&command is LocalSirocoDamageCommand damage)return LocalSirocoDamage.Apply(damage,context,_time);
        if(enabled&&command is LocalFiendPlanetCommand planet)return LocalFiendPlanet.Apply(planet,context,_time);
        if(command is not (LocalDungeonDeathCommand or LocalDungeonDrainCleanupCommand or LocalSirocoDrainCommand or LocalFiendDrainCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalDungeonCombatStatus status,ushort actor=0,string? reason=null)=>new("LocalDungeonCombat",
            new LocalDungeonCombatOutcome(status,account,assets,run,actor,Reason:reason));
        // 补刀、清理和重放要核对库内收据，窗口里的先落盘。
        async ValueTask<LocalAssetsSnapshot> SavedAssets()
        {
            if(context.DungeonSaves is {} pendingSaves)await pendingSaves.FlushAsync();
            return await store.ReadAssetsAsync(account,token);
        }
        LocalDungeonDeathCommand report;
        if(command is LocalFiendDrainCommand fiend)
        {
            if(fiend.RunId!=run.RunId||run.Gate!=LocalClassicRaidRun.FiendGate||run.DungeonCleared
                ||run.FiendPlanet is not {PendingDeath:{} pendingDeath} planetState
                ||run.Definition?.Id!=planetState.Dungeon||run.Room is not {} bossRoom
                ||!LocalFiendPlanet.InRoom(planetState.Dungeon,bossRoom.MapId))
                return Result(LocalDungeonCombatStatus.Rejected,reason:"Obsolete Fiend War death");
            // 破防后零血可晚到 15 秒。单人快速击杀也可能只发带伤害行的 C39 和同一对象的 C117。
            if(!planetState.Defeated)
            {
                if(fiend.Confirmation is not {} confirm||confirm.Actor!=pendingDeath.ActorKey
                    ||confirm.ReportedOwnerKey!=run.CharacterId||run.PartyMemberCount!=1
                    ||!LocalDungeonCombatRules.PlayerDamageKill(pendingDeath,run.CharacterId)||assets==null)
                    return Result(LocalDungeonCombatStatus.Rejected,reason:"Missing Fiend War kill confirmation");
                try{LocalDungeonSettlementRules.ConfirmationTarget(account,assets,run,confirm);}
                catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,reason:error.Message);}
            }
            report=pendingDeath;
            run=run with {FiendPlanet=planetState with {Mode=9,Hp=0,PendingDeath=null}};
        }
        else if(command is LocalSirocoDrainCommand coffin)
        {
            if(coffin.RunId!=run.RunId||run.Gate!=LocalSirocoRun.Gate||run.SirocoDamage!=LocalSirocoDamage.Lethal
                ||run.PendingSirocoDeath is not {} death)return Result(LocalDungeonCombatStatus.Rejected,reason:"Obsolete coffin death");
            report=death with {TitleOfficers=coffin.TitleOfficers};
        }
        else if(command is LocalDungeonDrainCleanupCommand drain)
        {
            // The report was frozen against the effective combat room, which is the
            // story layer (not the base room) once that layer is loaded.
            if(drain.RunId!=run.RunId||run.Room is null||LocalWisdomStory.Room(run) is not {} current||!run.PendingBossCleanup.TryGetValue(drain.Actor,out var pending)
                ||pending.X!=current.X||pending.Y!=current.Y||pending.MapId!=current.MapId||pending.CompleteBody.Length<6)
                return Result(LocalDungeonCombatStatus.Rejected,drain.Actor,"Deferred cleanup no longer belongs to the current run and room");
            report=new(drain.Actor,BinaryPrimitives.ReadUInt16LittleEndian(pending.CompleteBody.AsSpan()[4..]),pending.CompleteBody)
                {TitleOfficers=drain.TitleOfficers};
        }
        else report=(LocalDungeonDeathCommand)command;
        // 过场脚本移除（actor0 + ownerFFFF）不携带任何真实生成物/奖励，客户端只希望
        // 服务端不回拒绝包。直接按无副作用 Accepted 接受，先于存活/结算校验。
        if(report.ActorKey==0&&report.ReportedOwnerKey==ushort.MaxValue)
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,account,assets,run));
        if(!enabled&&!report.GmAuthorized)return Result(LocalDungeonCombatStatus.Rejected,reason:"Local client combat delegation is disabled");
        if(LocalAbaddonMechanicsRules.Failed(run))return Result(LocalDungeonCombatStatus.Rejected,reason:"Abaddon attempt has failed");
        if(LocalSemiRaidDeadline.Expired(context.Snapshot,account,run,_time.GetUtcNow()))
            return Result(LocalDungeonCombatStatus.Rejected,reason:"Semi-raid time limit reached");
        if(run.FiendWave is {} wave&&context.Snapshot.Get<LocalRaidState>() is {Timer:{} timer,Classic:{} field} fiendRaid
            &&fiendRaid.LastRun!=run.RunId&&(timer.Elapsed(_time)>=wave.End||!field.Forces.Contains(wave)))
            return Result(LocalDungeonCombatStatus.Rejected,reason:"Fiend War wave encounter is over");
        if(LocalDungeonStoryScene.IsEnding(run)&&LocalEntryRules.Owns(account,context.SessionId)&&run.Current(account))
            return await LocalDungeonStoryScene.RemoveActorAsync(store,quests,account,assets,run,report,token);
        // 12974 的代理移除可以晚于切图。只确认已击败的外层首领对应的空行报告。
        if(run.Room is {} outer&&LocalChaosStory.IsRoom(run.Definition,outer)&&LocalEntryRules.Owns(account,context.SessionId)
            &&run.Current(account)&&report.ReportedOwnerKey==ushort.MaxValue)
        {
            if(assets is null||!assets.Current(account))assets=await SavedAssets();
            try
            {
                if(LocalChaosStory.AcknowledgeProxy(account,assets,run,report))return Result(LocalDungeonCombatStatus.Accepted);
                if(LocalChaosStory.Returned(run))LocalChaosStory.ValidateReturn(account,assets,run);
            }
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,reason:error.Message);}
        }
        // 剧情过场里客户端会以 actor0 + ownerFFFF + 零行 body 上报"移除脚本演员"，
        // 此时玩家可能处于剧本死亡/HP0 状态，普通存活校验会拒掉，导致过场不结束、
        // 一直播放动画。这里把它当无副作用脚本移除接受，不写死亡/奖励/清房事实。

        if(!LocalEntryRules.Owns(account,context.SessionId)||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready
            ||run.InCinematicLayer&&!LocalDungeonScriptTerminal.AwakeningLayerLoaded(run)&&!LocalNoireCinematic.Loaded(run)
                &&!LocalStoryBossLayer.Loaded(run)&&!LocalWisdomStory.Loaded(run)
            ||run.RunId==Guid.Empty||run.Death is not null||account.Selected is not {Gameplay.Initialized:true} character
            ||character.Gameplay.Progression.Hp==0)
        {
            // 智慧剧情(12176, dungeon 100000197)：层未加载/未准备好前必须拒绝，等客户端在
            // 层内提交终端击杀，不能按本地过场 no-op 接受（上游 PR#166 语义）。
            // 带召唤 APC 伤害统计的击杀必须在有效房间核对消耗收据，不能按过场移除应答。
            // 航路占位怪必须等房间加载后再清理，提前确认会让客户端停止重报。
            if(run.Definition is {Id:100000197 or LocalWeiyangStory.Dungeon}
                ||run.Room is {} pendingRoom&&LocalChaosStory.IsRoom(run.Definition,pendingRoom)
                ||run.Phase==LocalDungeonPhase.Loading&&run.Room?.StormCleanup is {} dummy
                    &&report.ActorKey==LocalDungeonNavigation.ActorBase(run)+dummy.Index
                ||report.ReportedOwnerKey==ushort.MaxValue&&LocalDungeonCombatRules.BodyMatches(report)
                    &&report.CompleteBody[30]>0&&BinaryPrimitives.ReadUInt16LittleEndian(report.CompleteBody.AsSpan()[31..])==0xF111)
                return Result(LocalDungeonCombatStatus.Rejected,reason:"No living player in a current loaded run");
            // 过场脚本/玩家剧本死亡期间客户端仍会上报移除包；拒绝会回 op39 拒绝包并打断
            // 过场（安息之墓 100002476 卡动画）。这类包不再推进任何进度，按无副作用接受，
            // 只把状态写进 Reason 供日志定位。
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,account,assets,run)
                {Reason=$"scripted/no-living op39 accepted as no-op [actor={report.ActorKey},owner={report.ReportedOwnerKey},body={report.CompleteBody.Length},run={run.RunId:N},phase={(int)run.Phase},layer={run.InCinematicLayer},death={run.Death is not null},hp={account.Selected?.Gameplay.Progression.Hp},current={run.Current(account)},phaseAcct={(int)account.Phase}]"});
        }
        if(!LocalDungeonCombatRules.BodyMatches(report)||report.ActorKey==0)
            return Result(LocalDungeonCombatStatus.Rejected,reason:"Report identity or complete body is invalid");
        var room=LocalWisdomStory.Room(run);
        if(!run.InitializedRooms.Contains((room.X,room.Y)))return Result(LocalDungeonCombatStatus.Rejected,reason:"The current room was not confirmed loaded");
        if(LocalWisdomRules.IsWatcherMarker(run,room,report.ActorKey))return Result(LocalDungeonCombatStatus.Accepted,0);
        bool endingLayer=LocalStoryBossLayer.Loaded(run);
        if(endingLayer)
        {
            ushort shared=LocalDungeonNavigation.SceneActorBase(run);
            if(report.ActorKey!=shared)
            {
                // 演出层只保留一个战斗对象。友方和布景退场不产生战斗事实。
                if(report.ActorKey>shared&&report.ActorKey<shared+run.Scene!.Monsters.Length+run.Scene.Companions.Length
                    &&LocalDungeonCinematicDestroy.Matches(report))return Result(LocalDungeonCombatStatus.Accepted);
                return Result(LocalDungeonCombatStatus.Rejected,reason:"Actor is outside the current story ending");
            }
            if(run.DeadActors.Contains(shared)&&!report.GmAuthorized
                &&(LocalDungeonCinematicDestroy.Matches(report)||report.ReportedOwnerKey==character.Id))
            {
                if(assets is null||!assets.Current(account))assets=await SavedAssets();
                try{LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,shared);}
                catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,shared,error.Message);}
                return Result(LocalDungeonCombatStatus.Replay,shared,"Story ending shares the committed boss death");
            }
        }
        // 同一段过场还会继续移除友方演员。确认原生退场即可，不改已冻结的清场和奖励。
        if(run.DungeonCleared&&!run.InCinematicLayer&&LocalStoryDungeonRules.IsStory(run)
            &&LocalDungeonCinematicDestroy.Matches(report)&&room.MovieTerminal is {} terminalSlot)
        {
            int origin=LocalDungeonNavigation.ActorBase(run);
            if(report.ActorKey>=origin&&report.ActorKey<origin+room.Monsters.Length
                &&room.Monsters[(int)report.ActorKey-origin].StoryFriend
                &&run.DeadActors.Contains(checked((ushort)(origin+terminalSlot))))
                return Result(LocalDungeonCombatStatus.Accepted);
        }
        if(context.Snapshot.Get<LocalDungeonSettlementState>() is {} settlement&&settlement.Current(account,run)
            &&(settlement.ExitOption is not null||!run.DungeonCleared||!LocalDungeonCombatRules.IsSettlementAltar(run,room,report.ActorKey)))
            return Result(LocalDungeonCombatStatus.Rejected,reason:"The run is already in settlement");
        // 剧情同伴/演员的过场移除：actor 属于 companions 段，不属于怪物生成行；
        // 不阻塞房间、不参与掉落，直接接受为空操作。
        if(LocalDungeonCombatRules.IsStoryCompanionRemoval(run,room,report))
            return Result(LocalDungeonCombatStatus.Accepted,0);
        if(!run.InCinematicLayer&&!room.SpecialMaterials.IsEmpty&&room.SpecialMaterials.Any(s=>s.Code==report.ActorKey))
            return await LocalDungeonMaterials.CollectAsync(store,questItems,report,account,assets,run,room,_time.GetUtcNow(),token);
        if(!run.InCinematicLayer&&room.PassiveObjectCodes.Contains(report.ActorKey))
            return await LocalDungeonPassiveCombat.ExecuteAsync(store,quests,report,account,assets,run,room,token,questItems,
                nativeDropOnly?false:enableServerQuestDropRolls,objectDrops);
        if(report.ActorKey>=ushort.MaxValue)return Result(LocalDungeonCombatStatus.Rejected,reason:"Generated actor exceeds its native identity range");
        ushort actor=checked((ushort)report.ActorKey);
        if(run.InCinematicLayer&&!endingLayer&&actor!=LocalDungeonNavigation.ActorBase(run with {Room=room})
            &&!(run.Room is {} sourceRoom&&LocalWisdomStory.StormLayer(run.Definition,sourceRoom)))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Only the shared script terminal belongs to this layer");
        if(run.Definition?.Id==LocalWisdomRules.Dungeon)
        {
            int wisdomIndex=actor-LocalDungeonNavigation.ActorBase(run);
            // 先清房间里的普通怪，才轮得到柱子的任何阶段；柱子末阶段的自动移除上报也一样。
            if(wisdomIndex>=0&&wisdomIndex<room.Monsters.Length&&room.Monsters[wisdomIndex].HellPhase!=0
                &&room.Monsters.Where((other,index)=>other.HellPhase==0&&other.BlocksRoom
                    &&!run.DeadActors.Contains(checked((ushort)(LocalDungeonNavigation.ActorBase(run)+index)))).Any())
                return Result(LocalDungeonCombatStatus.Rejected,actor,"Wisdom pillar still has living ordinary monsters");
            if(wisdomIndex>=0&&wisdomIndex<room.Monsters.Length&&room.Monsters[wisdomIndex].HellPhase>1
                &&!(room.Monsters[wisdomIndex].HellPhase==8&&LocalDungeonCombatRules.IsBossCleanupReport(report,room.Monsters[wisdomIndex])))
            {
                ushort phase=room.Monsters[wisdomIndex].HellPhase;
                if(room.Monsters.Select((monster,index)=>(monster,index)).Any(row=>row.monster.HellPhase>0&&row.monster.HellPhase<phase
                    &&!run.DeadActors.Contains(checked((ushort)(LocalDungeonNavigation.ActorBase(run)+row.index)))))
                    return Result(LocalDungeonCombatStatus.Rejected,actor,"Wisdom pillar still has a living earlier phase");
            }
        }
        if(run.Companions is {} bots&&bots.Here(run).Any(c=>c.Actor==actor))
        {
            assets=await SavedAssets();LocalAssetsRules.Validate(assets,account);
            bool replay=bots.Fallen.Contains(actor);
            var next=replay?run:run with {Companions=bots with {Fallen=bots.Fallen.Add(actor)}};
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(replay?LocalDungeonCombatStatus.Replay:LocalDungeonCombatStatus.Accepted,
                account,assets,next,actor,Apply:!replay){ProvenanceVersion="LocalCompanion/v1"});
        }
        if(run.GmApcs.Any(a=>a.Actor==actor&&LocalGmApcRules.InRoom(a,run)))
        {
            // Administrative temporary actors never generate monster loot, EXP,
            // quest counters or clear eligibility. A repeated death is a no-op.
            assets=await SavedAssets();LocalAssetsRules.Validate(assets,account);
            bool replay=run.DeadActors.Contains(actor);
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(replay?LocalDungeonCombatStatus.Replay:LocalDungeonCombatStatus.Accepted,
                account,assets,run with {DeadActors=run.DeadActors.Add(actor)},actor,Apply:!replay)
                {ProvenanceVersion="LocalGmApc/v1"});
        }
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        int index=actor-first;
        if(index<0||index>=room.Monsters.Length)return Result(LocalDungeonCombatStatus.Rejected,actor,"Object is not a generated spawn in this room");
        if(!LocalChaosStory.AllowDeath(run,room,index,report))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Actor does not belong to the current Aventus battle or ending");
        var monster=room.Monsters[index];
        if(run.Gate==LocalSirocoRun.Gate&&monster is {Type:3,Dummy:false,BlocksRoom:true}
            &&room.X==run.Definition!.BossX&&room.Y==run.Definition.BossY&&!run.DeadActors.Contains(actor)
            &&context.Snapshot.Get<LocalRaidState>()?.Siroco?.SoloGate(run.Definition.Id)==true
            &&(run.SirocoGuardianRun!=run.RunId||LocalSirocoRun.GateExpired(run,_time)))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Siroco guardian requires this visit's timely gate report");
        if(monster.StoryFriend&&room.Monsters.Any(m=>m.ElevatorController))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Elevator scenery is not a combat target");
        if(LocalOperationHope.Controller(run.Definition,monster)&&!LocalDungeonCombatRules.IsBossCleanupReport(report,monster))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Operation Hope controller is not a combat target");
        bool controller=run.Gate==LocalSirocoRun.Gate&&LocalSirocoDamage.Removal(run.Definition!.Id,monster,report);
        if(controller&&run.SirocoDamage!=LocalSirocoDamage.Lethal)
        {
            if(run.DungeonCleared||run.DeadActors.Contains(actor)||room.X!=run.Definition!.BossX||room.Y!=run.Definition.BossY
                ||context.Snapshot.Get<LocalRaidState>() is not {ValidSiroco:true,Timer.Running:true})
                return Result(LocalDungeonCombatStatus.Rejected,actor,"Inactive Siroco controller");
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Deferred,account,assets,
                run with {PendingSirocoDeath=report},actor,Apply:true,Reason:"Awaiting final coffin damage"));
        }
        bool stormCleanup=LocalStormLaneRules.Supported(run.Definition!.Id)&&room.StormCleanup?.Index==index
            ||LocalStormLaneRules.IsArrival(run,room,index,report);
        if(stormCleanup&&!(room.StormCleanup?.Index==index?LocalStormLaneRules.MatchesCleanup(report,character.Id):LocalStormLaneRules.Matches(report)))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Storm Lane dummy requires its bound zero-reward cleanup report");
        bool movieApplies=endingLayer||!LocalStoryBossLayer.SharedLayer(run.Definition,room);
        bool cinematic=movieApplies&&LocalDungeonCinematicDestroy.Rule(room,index) is {} movieRule
            &&(LocalDungeonCinematicDestroy.Matches(report,run.Definition.Id,room.MapId,monster.Code,movieRule)
                ||!endingLayer&&LocalDungeonCinematicDestroy.SceneActor(room,monster)&&LocalDungeonCinematicDestroy.Killed(report));
        if(run.Definition.Id==LocalWeiyangStory.Dungeon&&room.MapId==400000708)
        {
            if(!LocalWisdomStory.Loaded(run))
                return Result(LocalDungeonCombatStatus.Rejected,actor,"Weiyang requires its loaded story layer");
            // A replay already has a completed objective; the exact death receipt below owns it.
            if(!cinematic&&!run.DeadActors.Contains(actor)&&!LocalWeiyangStory.Active(character,quests))
                return Result(LocalDungeonCombatStatus.Rejected,actor,"Weiyang boss requires the active story objective");
        }
        // 过场控制的演员只接受电影销毁或带归属的击杀，两者都不发奖励。
        if(LocalDungeonCinematicDestroy.SceneActor(room,monster)&&movieApplies&&LocalDungeonCinematicDestroy.Rule(room,index) is not null&&!cinematic&&!endingLayer)
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Cinematic control dummy requires a native destruction or attributed death");
        bool terminal=cinematic||LocalDungeonScriptTerminal.IsTarget(run,room,monster);
        if(terminal&&!cinematic&&!LocalDungeonScriptTerminal.ReportMatches(report,run))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Script terminal report differs from its bound native source");
        ushort companion=terminal||stormCleanup?(ushort)0:LocalDungeonCombatRules.ReportedCompanion(run,report);
        // 自爆/自伤死亡（如堕落者的盗贼 1082 石像被自己投掷的手雷炸死）：
        // 客户端以 owner=FFFF 上报且唯一参与者是死者自身。只有已知会自伤的
        // 怪物代码允许走这条无归属免奖励清房路径，避免任意怪物伪造自伤。
        bool selfOnly=LocalDungeonCombatRules.SelfParticipantDeath(report);
        bool selfDestruct=selfOnly&&LocalDungeonCombatRules.AllowsSelfInflictedDeath(monster);
        bool scriptedBoss=!terminal&&!stormCleanup&&!cinematic&&(run.Definition!.Id is 312 or 291100308 or 291100317&&monster.Type>=3
            &&LocalDungeonCombatRules.IsScriptedBossDeath(report,monster.Type,run.Definition.Id)
            ||run.Gate==LocalTutorialRules.Gate&&LocalTutorialRules.EmpireEnding(report,run.Definition.Id,room.MapId,monster)
            ||LocalDungeonCombatRules.IsChaosThroneBossDeath(report,room,index,run.Definition.Id));
        bool transformedBoss=!terminal&&!stormCleanup&&!cinematic&&run.Definition!.Id==5114&&room.MapId==312205&&index==0
            &&LocalDungeonCombatRules.IsTransformedBossRemoval(report,monster.Code,run.Definition.Id);
        bool aicBoss=LocalDungeonCombatRules.IsScriptedStoryBossDeath(report,monster,run.Definition!.Id);
        bool unattributed=controller||scriptedBoss||transformedBoss||aicBoss||companion==0&&!terminal&&!stormCleanup&&LocalDungeonCinematicDestroy.Rule(room,index) is null
            &&(room.X!=run.Definition!.BossX||room.Y!=run.Definition!.BossY||selfDestruct)&&LocalDungeonCombatRules.IsUnattributedDeath(report,monster)
            &&(LocalDungeonCombatRules.UnattributedParticipantsInRoom(run,room,report)
                ||LocalDungeonCombatRules.UnattributedParticipantsInOtherRooms(run,room,report))
            &&(!selfOnly||selfDestruct);
        bool treantCleanup=!terminal&&!stormCleanup&&!unattributed
            &&run.Definition?.Id==164&&LocalDungeonCombatRules.IsTreantBreedingCleanup(room,index,run.Definition.Id)
            &&LocalDungeonCombatRules.IsTreantBreedingRemoval(report);
        // 结尾电影销毁的 Type3 Boss（92 雾都赫伊斯）不是普通清理：房间内必须另有
        // 已正常死亡的战斗 Boss，CommittedCleanupBoss 会强制这条依赖。
        bool cinematicBossCleanup=!terminal&&!stormCleanup&&!unattributed
            &&LocalDungeonCombatRules.IsCinematicBossCleanup(report,room,index,run.Definition!.Id);
        bool cleanup=!terminal&&!stormCleanup&&!unattributed
            &&(LocalDungeonCombatRules.IsBossCleanupReport(report,monster)||treantCleanup||cinematicBossCleanup);
        if(cleanup&&LocalWisdomRules.IsWatcherBoss(run.Definition,monster))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Watcher boss cannot be removed as an uncredited add");
        bool removal=terminal||stormCleanup||cleanup||unattributed;
        if(removal&&monster.EndGuideGuest)
            return Result(LocalDungeonCombatStatus.Rejected,actor,"End Guide guest requires a credited kill");
        string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
        const string deathConflict="Death qualification conflicts with its permanent receipt";
        if(removal || assets is null || !assets.Current(account))
            assets=await SavedAssets();
        else if(assets.Receipts.TryGetValue(key,out var known))
        {
            // 已提交的普通 C39 绑定完整原文。原文不同只可判冲突，任何成功重放
            // （包括 GM 击杀后的客户端回报）仍须读取并核对数据库中的完整收据。
            if(!report.GmAuthorized&&companion==0&&run.DeadActors.Contains(actor)
                &&(report.ReportedOwnerKey==character.Id||run.PartyActors.Contains(report.ReportedOwnerKey))
                &&known.Key==key&&known.Revision>0&&known.Revision<=assets.Revision&&assets.AccountRevision==account.AssetRevision)
            {
                LocalDungeonDeathReceiptInput? saved;
                try{saved=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(known.Input);}
                catch(JsonException){return Result(LocalDungeonCombatStatus.Rejected,actor,"Committed death source is malformed");}
                if(saved is {Source:LocalDungeonCombatRules.Source,Version:LocalDungeonCombatRules.Version,Class:1,Opcode:39}
                    &&saved.RunId==run.RunId&&saved.Actor==actor&&saved.Character==character.Id
                    &&saved.Body!=Convert.ToBase64String(report.CompleteBody.AsSpan()))
                    return Result(LocalDungeonCombatStatus.Rejected,actor,deathConflict);
            }
            assets=await SavedAssets();
        }
        if(LocalWisdomRules.Supported(run.Definition?.Id))
        {
            try{LocalWisdomRules.RequireEntry(assets,run);}
            catch(Exception error) when(error is InvalidDataException or JsonException)
            {return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        if(run.Definition?.Abaddon==true)
        {
            try{LocalAbaddonRules.RequireEntry(assets,run);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        if(LocalStormLaneRules.Supported(run.Definition!.Id))
        {
            try{LocalStormLaneRules.RequireEntry(assets,run);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        if(LocalRubyCurse.Supported(run.Definition!.Id))
        {
            try{LocalRubyCurse.RequireEntry(assets,run);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        LocalDungeonSummonKill? summoned=null;
        if(!removal&&companion==0&&report.ReportedOwnerKey==ushort.MaxValue&&!report.GmAuthorized)
        {
            try
            {
                if(assets.Receipts.TryGetValue(key,out var recorded))
                {
                    var original=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(recorded.Input);
                    if(original?.SummonedActor is not null)
                    {
                        LocalDungeonSummonRules.ValidateCommitted(original,assets,recorded.Revision);
                        summoned=original.SummonedActor;
                    }
                }
                else summoned=LocalDungeonSummonRules.Qualify(account,assets,run,report,
                    (clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))());
            }
            catch(Exception error) when(error is InvalidDataException or JsonException or FormatException)
            {return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        // 客户端本地助手（宠物/召唤/APC）补尾刀时原生 owner=FFFF，但玩家统计行仍在；
        // 若不放行，最后一只怪永远不提交，房间清不掉。
        bool assisted=!removal&&companion==0&&summoned is null
            &&LocalDungeonCombatRules.PlayerAssistedKill(report,monster,character.Id);
        // 普通组队副本：归属可以是本局任一队员（经验/掉落仍按本人运行结算）。
        bool teammate=run.PartyActors.Contains(report.ReportedOwnerKey);
        if(!removal&&companion==0&&summoned is null&&!assisted&&(report.ReportedOwnerKey!=character.Id&&!teammate||report.ReportedOwnerKey is 0 or ushort.MaxValue))
        {
            int diagKind=report.CompleteBody.Length>=33?BinaryPrimitives.ReadUInt16LittleEndian(report.CompleteBody.AsSpan()[31..]):0;
            int diagTail=report.CompleteBody[68+14*report.CompleteBody[30]];
            return Result(LocalDungeonCombatStatus.Rejected,actor,
                $"Report attribution does not match the current player [rows={report.CompleteBody[30]},kind={diagKind:X4},tail={diagTail},type={monster.Type},dummy={monster.Dummy},aic={monster.AiScriptIndex?.ToString()??"null"},player={character.Id},owner={report.ReportedOwnerKey},first={first},idx={index}]");
        }
        if(run.Definition!.ResourceHash.Length!=64||experience.Hash.Length!=64||run.MonsterExperienceTotals.Length!=4)
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Frozen resource provenance is unavailable");
        // New deaths plan from the current owner snapshot; the prepared write
        // rechecks all durable owner/epoch/revision and asset facts in its own
        // transaction. Replays and uncredited cleanup read their durable
        // dependency facts before responding or planning another death.
        LocalScriptTerminalProof? scriptProof=null;
        LocalStormLaneCleanupProof? stormProof=null;
        if(terminal||stormCleanup)
        {
            try
            {
                if(stormCleanup)
                    stormProof=assets.Receipts.TryGetValue(key,out var stormRecorded)
                        ?JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(stormRecorded.Input)?.StormCleanup
                            ??throw new InvalidDataException("Storm Lane cleanup replay lacks its committed qualification")
                        :LocalStormLaneRules.Prepare(account,assets,run,room,actor,report);
                else scriptProof=assets.Receipts.TryGetValue(key,out var recorded)
                    ?JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(recorded.Input)?.ScriptTerminal
                        ??throw new InvalidDataException("Script terminal replay lacks its committed qualification")
                    :cinematic?LocalDungeonCinematicDestroy.Prepare(account,assets,run,room,actor,report,quests)
                    :LocalDungeonScriptTerminal.Prepare(account,assets,run,room,actor,monster,report,quests);
            }
            catch(LocalCinematicAwaitingBossException)
            {
                if(command is not LocalDungeonDeathCommand)return Result(LocalDungeonCombatStatus.Rejected,actor,"Cinematic is awaiting its committed trigger boss");
                if(run.PendingBossCleanup.TryGetValue(actor,out var pending))
                {
                    if(pending.X!=room.X||pending.Y!=room.Y||pending.MapId!=room.MapId||!pending.CompleteBody.AsSpan().SequenceEqual(report.CompleteBody.AsSpan()))
                        return Result(LocalDungeonCombatStatus.Rejected,actor,"Cinematic destruction conflicts with its frozen original report");
                    return Result(LocalDungeonCombatStatus.Deferred,actor,"Cinematic is awaiting its committed trigger boss");
                }
                if(run.PendingBossCleanup.Count>=Math.Min(256,room.Monsters.Length))return Result(LocalDungeonCombatStatus.Rejected,actor,"Deferred cleanup capacity exceeded");
                return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Deferred,account,assets,
                    run with {PendingBossCleanup=run.PendingBossCleanup.Add(actor,new(room.X,room.Y,room.MapId,report.CompleteBody))},actor,Apply:true,
                    Reason:"Cinematic is awaiting its committed trigger boss"));
            }
            catch(Exception error) when(error is InvalidDataException or JsonException)
            {return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        ushort cleanupBoss=0;
        if(cleanup)
        {
            try{cleanupBoss=LocalDungeonCombatRules.CommittedCleanupBoss(account,assets,run,room,cleanupActor:actor,endingReport:report);}
            catch(InvalidDataException error)
            {
                // Native boss cleanup C39 may precede the attributed boss C39 on the
                // same connection. Preserve the report, but award and clear nothing.
                bool waiting=false;
                if(command is LocalDungeonDeathCommand&&room.X==run.Definition.BossX&&room.Y==run.Definition.BossY
                    &&!run.DeadActors.Contains(actor)&&!assets.Receipts.ContainsKey(key))
                {
                    try
                    {
                        for(int n=0;n<room.Monsters.Length;n++)
                            if(room.Monsters[n] is {Type:3,Dummy:false}||LocalWisdomRules.IsWatcherBoss(run.Definition,room.Monsters[n]))
                            {
                                ushort boss=checked((ushort)(first+n));
                                if(run.DeadActors.Contains(boss))LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,boss);
                                else waiting=true;
                            }
                    }
                    catch(InvalidDataException){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
                }
                if(!waiting)return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);
                if(run.PendingBossCleanup.TryGetValue(actor,out var existing))
                {
                    if(existing.X!=room.X||existing.Y!=room.Y||existing.MapId!=room.MapId||!existing.CompleteBody.AsSpan().SequenceEqual(report.CompleteBody.AsSpan()))
                        return Result(LocalDungeonCombatStatus.Rejected,actor,"Deferred cleanup conflicts with its frozen original report");
                    return Result(LocalDungeonCombatStatus.Deferred,actor,"Waiting for committed boss death");
                }
                if(run.PendingBossCleanup.Count>=Math.Min(256,room.Monsters.Length))return Result(LocalDungeonCombatStatus.Rejected,actor,"Deferred cleanup capacity exceeded");
                var pendingRun=run with {PendingBossCleanup=run.PendingBossCleanup.Add(actor,new(room.X,room.Y,room.MapId,report.CompleteBody))};
                return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Deferred,account,assets,pendingRun,actor,
                    Apply:true,Reason:"Waiting for committed boss death"));
            }
        }
        // 智慧的引导：柱子被打掉时客户端按无归属移除上报，但装备、碎片和引导石就在这一步出。
        bool pillar=LocalWisdomRules.IsPillarRewardActor(run,monster)&&(cleanup||!removal);
        if(pillar&&!assets!.Receipts.ContainsKey(key))
        {
            try{LocalWisdomRules.RequirePillarPrerequisites(account,assets,run,room);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        uint basis=removal||monster.EndGuideGuest||monster.ElevatorController||monster.JoustAnchor!=null||run.Definition.DisableExperience||monster.AiScriptIndex is not null||monster.HellPhase==8?0:experience.Reward(run.Definition,monster,run.RewardLevel);
        // Clear and rank EXP derive from the committed kill totals. Apply EV115 only once.
        basis=LocalBurningFatigueRules.Experience(run,basis);
        uint award=LocalPremiumRules.DungeonExperience(account.Premium,basis,_time.GetUtcNow(),run.PcRoomExpPercent);
        string input=LocalDungeonCombatRules.Input(account,run,room,actor,monster,report,experience.Hash,award,cleanupBoss,scriptProof,unattributed,summoned,stormProof);
        if(assets.Receipts.TryGetValue(key,out var prior))
        {
            if(!run.DeadActors.Contains(actor))
                return Result(LocalDungeonCombatStatus.Rejected,actor,deathConflict);
            // A duplicate C39 can cross either contract deadline. Only the original receipt pays.
            for(int mask=0;prior.Input!=input&&basis!=0&&mask<4;mask++)
            {
                uint previous=LocalPremiumRules.DungeonExperience(basis,(mask&1)!=0,(mask&2)!=0,run.PcRoomExpPercent);
                if(previous!=award)input=LocalDungeonCombatRules.Input(account,run,room,actor,monster,report,experience.Hash,
                    previous,cleanupBoss,scriptProof,unattributed,summoned,stormProof);
            }
            if(prior.Input!=input)
            {
                // NOTI38 may make the native client report its own complete C39
                // after this spawn's GM death was already committed. It cannot
                // create another event, reward, drop projection or audit input.
                if(!report.GmAuthorized&&!removal)
                {
                    LocalDungeonDeathReceiptInput? original;
                    try{original=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(prior.Input);}
                    catch(JsonException){return Result(LocalDungeonCombatStatus.Rejected,actor,"Committed death source is malformed");}
                    if(original is {Source:LocalDungeonCombatRules.GmSource,Version:LocalDungeonCombatRules.GmVersion})
                    {
                        try{LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);}
                        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
                        return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Replay,
                            account,assets,run,actor,Reason:"NativeClientAfterGm")
                            {ProvenanceVersion=LocalDungeonCombatRules.GmVersion});
                    }
                }
                return Result(LocalDungeonCombatStatus.Rejected,actor,deathConflict);
            }
            var committed=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
            // Replay exposes only objects still on this room's ground, never
            // recreates an already consumed object or re-runs random selection.
            var remaining=committed.Drops.Where(d=>run.GroundDrops.ContainsKey(d.ObjectKey)).ToImmutableArray();
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Replay,
                account,assets,run,actor){Drops=remaining,DropRuleHash=committed.DropRuleHash,QuestItemsChanged=!prior.Grants.IsDefaultOrEmpty,
                    ProvenanceVersion=stormCleanup?LocalStormLaneRules.SourceVersion(stormProof!):summoned is not null?LocalDungeonSummonRules.Version:unattributed?LocalDungeonCombatRules.UnattributedVersion:terminal?LocalDungeonScriptTerminal.SourceVersion(scriptProof!):report.GmAuthorized?LocalDungeonCombatRules.GmVersion:cleanup?LocalDungeonCombatRules.BossCleanupVersion:companion!=0?LocalDungeonCombatRules.CompanionVersion:LocalDungeonCombatRules.Version});
        }
        if(run.DungeonCleared)return Result(LocalDungeonCombatStatus.Rejected,actor,"The completed run's death and experience facts are frozen");
        if(run.DeadActors.Contains(actor))return Result(LocalDungeonCombatStatus.Rejected,actor,"Death qualification was already consumed");
        if(run.Gate==LocalOzmaGuide.Gate&&LocalOzmaRun.IsThrone(run.Definition.Id)
            &&monster is {Type:3,Dummy:false,Code:109010898}&&run.Definition.IsBossRoom(room)
            &&context.Snapshot.Get<LocalRaidState>() is {ValidOzma:true,Guide.Deathless:true})
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Ozma is deathless until support is cleared");
        if(monster.JoustAnchor!=null)
            return await LocalJoustHunt.DefeatAsync(store,account,assets,run,room,actor,key,input,questItems,
                !removal&&!report.GmAuthorized&&companion==0&&(assisted||summoned!=null||report.ReportedOwnerKey==character.Id),
                _time.GetUtcNow(),token);
        if(run.Gate==LocalClassicRaidRun.FiendGate&&monster is {Type:3,Dummy:false,BlocksRoom:true}
            &&LocalFiendPlanet.InRoom(run.Definition.Id,room.MapId)&&run.FiendPlanet is not {Defeated:true})
        {
            if(run.FiendPlanet is not {} currentPlanet||currentPlanet.Dungeon!=run.Definition.Id||removal
                ||context.Snapshot.Get<LocalRaidState>() is not {ValidClassic:true,Classic:{Prey:false,Single:false},Timer.Running:true})
                return Result(LocalDungeonCombatStatus.Rejected,actor,"Fiend War boss planets are incomplete");
            if(!report.GmAuthorized)
            {
                if(currentPlanet.Mode!=9&&(run.PartyMemberCount!=1||!LocalDungeonCombatRules.PlayerDamageKill(report,character.Id))
                    ||currentPlanet.PendingDeath is {} held&&!held.CompleteBody.SequenceEqual(report.CompleteBody))
                    return Result(LocalDungeonCombatStatus.Rejected,actor,"Fiend War boss planets are incomplete");
                return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Deferred,account,assets,
                    run with {FiendPlanet=currentPlanet with {PendingDeath=report}},actor,Apply:true,Reason:"Awaiting Fiend War boss confirmation"));
            }
            // 授权的服务端清怪命令本身负责提交死亡，不会再有客户端伤害或确认。
            run=run with {FiendPlanet=currentPlanet with {Mode=9,Hp=0,PendingDeath=null}};
        }
        if(run.Definition.Tournament is not null)
        {
            try{LocalTournamentRules.RequireNextDeath(run,actor);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        LocalQuestDropPlan questDrop;
        try{questDrop=removal||run.SoloLesson!=null||!enableServerQuestDropRolls?new([],null):LocalQuestDrops.Plan(account,assets,run,key,monster.Code,
                monster.AiScriptIndex is null?(byte)1:(byte)2,quests,questItems);}
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        bool apcIndependent=!removal&&drops is ILocalDungeonApcDropCatalog apcSource&&apcSource.SupportsApcIndependent(run,monster);
        if(run.Definition.Hope is not null&&!LocalHopeAdmission.HasEntry(assets,run))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Operation Hope admission is absent");
        bool noDrops=!pillar&&(removal||monster.ElevatorController||run.Definition.DedicatedDropsOnly&&run.Definition.Hope is null||!run.Definition.AllowsOrdinaryMonsterDrops||monster.AiScriptIndex is not null&&!apcIndependent||monster.HellPhase==8);
        string dropHash=noDrops?"":drops?.Hash??"";
        if(!noDrops&&drops is not null&&(dropHash.Length!=64||!dropHash.All(Uri.IsHexDigit)))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Prepared ground reward provenance is unavailable");
        bool itemsRestricted=monster.EndGuideGuest||drops is ILocalDungeonItemDropRestrictionCatalog restrictionSource&&restrictionSource.RestrictsItems(monster);
        bool materialEligible=!itemsRestricted&&!nativeDropOnly&&!removal&&!monster.ElevatorController&&!report.GmAuthorized&&companion==0&&report.ReportedOwnerKey==character.Id
            &&materialDrops is not null&&LocalAwakeningMaterialDropRules.Eligible(run,monster);
        if(materialEligible&&(materialDrops!.Hash.Length!=64||!materialDrops.Hash.All(Uri.IsHexDigit)))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Prepared awakening material provenance is unavailable");
        LocalDungeonDropPlan dropPlan;LocalDungeonFirstHuntProof? firstHunt;
        try
        {
            firstHunt=LocalDungeonFirstHuntRules.Plan(account,assets,run,room,actor,monster,!removal&&!monster.ElevatorController&&!monster.EndGuideGuest,drops?.FirstHuntPolicy);
            dropPlan=noDrops||drops is null?new([]):drops.Plan(run,actor,monster,character,firstHunt);
            LocalDungeonLuckRules.ValidateProof(dropPlan.Luck);
        }
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        if(dropPlan.Luck is {} luckProof&&(luckProof.Before!=character.Gameplay.Progression.LuckPoints||luckProof.CharacterLevel!=character.Level))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Luck plan differs from the current character");
        ImmutableArray<LocalDungeonDropReward> rewards=dropPlan.Rewards;
        // 刃影区域禁用普通掉落，专属装备仅给已报名本人实际击杀，复用死亡收据与地面拾取。
        if(!run.Definition.BladeEquipment.IsDefaultOrEmpty&&!removal&&!itemsRestricted&&!run.Definition.DisableDrops
            &&!report.GmAuthorized&&companion==0&&summoned is null&&(report.ReportedOwnerKey==character.Id||assisted)
            &&context.Snapshot.Get<LocalBladeRegistration>()?.Active(account)==true&&drops is ILocalBladeEquipmentCatalog bladeCatalog)
        {
            var draw=new Random(unchecked((int)run.Seed^(int)room.MapId^actor));
            if(LocalBladeEquipment.Roll(run.Definition.BladeEquipment,monster,bladeCatalog,draw) is {} gear)
            {
                rewards=rewards.Add(gear);
                dropHash=LocalAwakeningMaterialDropRules.CombineHash(dropHash,gear.Template!.ResourceHash);
            }
        }
        // 宠物补尾刀时 owner 为 FFFF。只复用上面已核实玩家伤害的普通怪击杀，
        // 不把脚本移除、GM 指令或无玩家统计的死亡算作风暴材料来源。
        if(!nativeDropOnly&&!noDrops&&!itemsRestricted&&!report.GmAuthorized&&companion==0
            &&(report.ReportedOwnerKey==character.Id||assisted)&&LocalStormLaneRules.Supported(run.Definition.Id)&&questItems is not null)
        {
            // 普利昂可同时出矿和时间引导石。固定矿石不消耗领主概率抽取，也不改普通掉落序列。
            int beforeStorm=rewards.Length;
            foreach(var (item,chance) in LocalStormLaneRules.MaterialSources(run.Definition,room,index))
            {
                if(chance<LocalStormLaneRules.MaterialDenominator
                    &&new Random(unchecked((int)run.Seed^actor)).Next(LocalStormLaneRules.MaterialDenominator)>=chance)continue;
                if(rewards.Any(r=>r.Template?.TemplateId==item)||questItems(item) is not {} template)continue;
                rewards=rewards.Add(new(0,template){StackCount=1,PvfDungeonReward=template.PvfGiftItem});
            }
            if(rewards.Length!=beforeStorm)dropHash=LocalAwakeningMaterialDropRules.CombineHash(dropHash,LocalStormLaneRules.MaterialHash);
        }
        // EV2403 is part of the ordinary prefix. Leave room for the world material segment.
        if(!nativeDropOnly&&!noDrops&&!itemsRestricted&&!report.GmAuthorized&&companion==0&&summoned is null
            &&(report.ReportedOwnerKey==character.Id||assisted)&&store is ILocalGoldenSandStore sandStore&&questItems is not null
            &&rewards.Length<LocalDungeonDropRules.MaximumDropsPerDeath-(materialEligible?3:0))
        {
            // Sand is credited on pickup (a barrier). The day read still sees the durable revision.
            var sand=await LocalGoldenSandDrops.RollAsync(sandStore,context.DungeonSaves?.Original??account,run,room,actor,monster,questItems,token);
            if(sand!=null)
            {
                rewards=rewards.Add(sand);
                dropHash=LocalAwakeningMaterialDropRules.CombineHash(dropHash,sand.Template!.ResourceHash);
            }
        }
        // 两个半团本互斥。终图的专项掉落并进普通前缀，后面的材料段证明按合并后的哈希冻结。
        var exileDrop=removal||companion!=0?null:LocalExileRewardRules.PlanDrop(exile,context.Snapshot.Get<LocalExileState>(),account,
            context.Snapshot.Get<LocalChannelState>(),assets,run,room,monster,rewards.Length,questItems??(_=>null),
            exileRandom??(()=>(uint)Random.Shared.NextInt64(1L<<32)),_time.GetUtcNow());
        exileDrop??=removal||companion!=0?null:LocalEvildomWarRewards.PlanDrop(context.Snapshot.Get<LocalEvildomWarState>(),account,
            context.Snapshot.Get<LocalChannelState>(),assets,run,room,monster,rewards.Length,questItems??(_=>null),_time.GetUtcNow());
        if(exileDrop is not null)
        {
            rewards=rewards.AddRange(exileDrop.Rewards);
            dropHash=LocalAwakeningMaterialDropRules.CombineHash(dropHash,exileDrop.Hash);
        }
        LocalAwakeningMaterialDropProof? materialProof=null;
        if(materialEligible)
        {
            if(rewards.Any(LocalAwakeningMaterialDropRules.IsSealReward))
                return Result(LocalDungeonCombatStatus.Rejected,actor,"Ordinary drop prefix cannot contain an awakening seal");
            ImmutableArray<LocalDungeonDropReward> seals;
            try
            {
                seals=LocalOculusRewardRules.Supported(run.Definition.Id)
                    ?materialDrops!.RollOculus(account,assets,context.Snapshot.Get<LocalOculusState>()
                        ??throw new InvalidDataException("Oculus material drops require the current party"),run,actor,monster)
                    :materialDrops!.Roll(run,actor,monster);
            }
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
            try{LocalAwakeningMaterialDropRules.ValidateSelection(seals);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
            materialProof=LocalAwakeningMaterialDropRules.CreateProof(dropHash,materialDrops.Hash,rewards.Length,seals);
            rewards=rewards.AddRange(seals);dropHash=LocalAwakeningMaterialDropRules.CombineHash(dropHash,materialDrops.Hash);
        }
        LocalOculusBossDropPlan? bossDrop=null;
        if(!itemsRestricted&&!removal&&companion==0&&monster.AiScriptIndex is null&&oculus is not null
            &&LocalOculusRewardRules.Supported(run.Definition.Id))
        {
            try
            {
                bossDrop=!nativeDropOnly&&legacyOculusRewards
                    ?LocalOculusBossDropRules.Plan(account,assets,context.Snapshot.Get<LocalChannelState>(),
                        context.Snapshot.Get<LocalOculusState>(),oculus,run,room,actor,monster,
                        questItems??(_=>null),_time.GetUtcNow(),dropHash,rewards.Length,oculusRandom,oculusEquipment)
                    :null;
            }
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
            if(bossDrop is not null){rewards=rewards.AddRange(bossDrop.Rewards);dropHash=bossDrop.Hash;}
        }
        ImmutableArray<LocalDungeonGroundDrop> ground;
        try
        {
            if(run.Definition.WeiyangDrops is {} table&&!removal&&!report.GmAuthorized
                &&(report.ReportedOwnerKey==character.Id||run.PartyActors.Contains(report.ReportedOwnerKey))&&monster.AiScriptIndex is null&&!monster.Dummy)
            {
                rewards=table.Roll(run,room,actor,monster,assets);
                dropHash=rewards.IsEmpty?"":table.Hash;
            }
            ground=removal&&!pillar?ImmutableArray<LocalDungeonGroundDrop>.Empty:LocalDungeonDropRules.Freeze(run,room,actor,character.Id,rewards,_time.GetUtcNow());
        }
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        var nextRun=run with {DeadActors=run.DeadActors.Add(actor),PendingSirocoDeath=null,PendingBossCleanup=run.PendingBossCleanup.Remove(actor),
            TitleGmKill=run.TitleGmKill||report.GmAuthorized,
            NativeSummon=summoned is null?run.NativeSummon:new(summoned.AuthorizationKey,summoned.Actor),
            GroundDrops=run.GroundDrops.AddRange(ground.Select(d=>new KeyValuePair<uint,LocalDungeonGroundDrop>(d.ObjectKey,d))),
            NextGroundSlot=checked(run.NextGroundSlot+ground.Length)};
        // 非阻塞占位房（[monster team] 0）若还有活动 [hunt monster] 目标在本房间，
        // 不能由占位清理/提前清房触发 DungeonCleared，必须等目标击杀收据（任务6210）。
        bool pendingKill=LocalQuestsRules.HasPendingMonsterKillInRoom(character,quests,run,room);
        // 任务要求的 [hunt monster] 目标即使由 ACT 以零行 owner=FFFF reason7 移除，也按
        // 击杀事实记入任务（零奖励/零掉落），并可放行本房间通关。
        bool questTargetRemoval=removal&&monster.Type==3
            &&LocalQuestsRules.IsPendingMonsterKillTarget(character,quests,run,monster.Code);
        bool pendingMonsterHunt=pendingKill
            &&(removal&&!questTargetRemoval||!LocalQuestsRules.CompletesPendingMonsterKillInRoom(character,quests,run,room,monster.Code));
        bool clear=LocalDungeonCombatRules.ClearsRoomOnDeath(run,nextRun,room,pendingMonsterHunt);
        bool pendingPassiveClear=LocalQuestsRules.HasPendingPassiveHuntInRoom(character,quests,nextRun,room);
        bool dungeonClear=LocalDungeonCombatRules.ClearsDungeonOnDeath(run,nextRun,room,clear,pendingPassiveClear,cinematic);
        nextRun=LocalStoryDungeonRules.Record(nextRun,room,clear,dungeonClear);
        if(dungeonClear&&run.Definition.Hope is not null&&!LocalHopeAdmission.CanClear(assets,nextRun))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Operation Hope requires four paid areas and eight cleared rooms");
        nextRun=LocalAbaddonMechanicsRules.Killed(run,nextRun,monster,clear,_time.GetTimestamp(),_time.TimestampFrequency);
        var change=removal?new LocalProgressionChange(character.Level,character.Stats,character.Gameplay.Progression)
            :LocalProgressionRules.AddExperience(character.Job,character.Level,character.Stats,character.Gameplay.Progression,award,progression);
        uint actual=checked((uint)(change.Progression.Experience-character.Gameplay.Progression.Experience));
        if(dropPlan.Luck is {} luck)change=change with {Progression=change.Progression with {LuckPoints=luck.After}};
        // 与死亡收据同事务。重放已在上面返回，脚本清场不按击杀发放。
        if(!removal&&run.Definition.Id==LocalWisdomRules.Watcher&&run.Definition.WatcherPoints.TryGetValue(monster.Code,out int points))
            change=change with {Progression=change.Progression with
                {WatcherGauge=(int)Math.Min(run.Definition.WatcherCap,(long)change.Progression.WatcherGauge+points)}};
        var totals=nextRun.MonsterExperienceTotals.ToArray();
        int kind=Math.Min(monster.Type,(byte)3);totals[kind]=(uint)Math.Min(uint.MaxValue,(ulong)totals[kind]+actual);
        nextRun=nextRun with {MonsterExperienceTotals=totals.ToImmutableArray()};
        if(run.RewardLevel<LocalProgressionRules.MaximumLevel&&change.Level==LocalProgressionRules.MaximumLevel
            &&change.Balance.Proficiency>character.ExperienceBalance.Proficiency)
        {
            ulong excess=Math.Min(actual,change.Balance.Proficiency-character.ExperienceBalance.Proficiency);
            var split=nextRun.ProficiencyKills??LocalDungeonProficiencyKills.Empty;
            nextRun=nextRun with {ProficiencyKills=split.Add(kind,excess,
                LocalDungeonNamedExperienceRules.IsNamed(run.Definition,monster)?monster.Code:null)};
        }
        var nextCharacter=character with {Level=change.Level,Stats=change.Stats,Gameplay=LocalSkillBuilds.ApplyProgression(character.Gameplay,change.Progression)};
        if(change.Level!=character.Level&&(change.Progression.GrowType&15)!=0&&skills is not null)
            nextCharacter=nextCharacter with {Gameplay=LocalSkillsRules.Advance(character.Job,change.Level,
                nextCharacter.Gameplay,change.Progression.GrowType,skills)};
        bool playerKill=!removal&&!assisted&&!report.GmAuthorized&&companion==0&&summoned is null&&!monster.Dummy&&monster.AiScriptIndex is null;
        if(playerKill&&run.Gate==LocalClassicRaidRun.FiendGate&&report.ReportedOwnerKey==character.Id)
            nextCharacter=LocalTitleDungeon.FiendKill(nextCharacter,context.Snapshot.Get<LocalRaidState>(),nextRun);
        // 结尾电影销毁的Boss(如93阿登高地 75043 黎明之眼安祖·赛弗)本身就是该副本的
        // 击杀目标：客户端以冻结电影DESTROY上报(零奖励/零经验)，若目标正是进行中的
        // hunt enemy 任务目标，也要在击杀owner里推进计数，否则任务永远0/1、回调被拒。
        // Noire(3275)有独立电影任务路径，避免重复推进。
        if(run.SoloLesson!=null)
        {
            if(!playerKill||report.ReportedOwnerKey!=character.Id)
                nextRun=nextRun with {SoloLessonInvalid=true};
            if(!nextRun.SoloLessonInvalid)nextCharacter=LocalSoloLessons.Win(nextCharacter,quests,nextRun);
        }
        else if(!removal||questTargetRemoval||cinematic&&monster.Type==3&&!LocalNoireCinematic.Loaded(run))
            nextCharacter=LocalQuestsRules.AdvanceDungeon(nextCharacter,assets,
                new(key,checked((int)run.Definition.Id),LocalQuestDungeonEventKind.MonsterKilled,checked((int)monster.Code),MonsterKind:monster.AiScriptIndex is null?1:2,MapId:room.MapId,Difficulty:run.Definition.Difficulty)
                {Boss=monster.Type==3,Named=LocalDungeonNamedExperienceRules.IsNamed(run.Definition,monster)},quests);
        if(!removal&&run.Definition.Hope is not null)
            nextCharacter=LocalOperationHope.AdvanceMission(nextCharacter,quests,nextRun,monster,key);
        if(cinematic&&LocalNoireCinematic.Loaded(run))nextCharacter=LocalNoireCinematic.Advance(nextCharacter,scriptProof!,key,quests);
        if(run.SoloLesson is null)nextCharacter=LocalStoryDungeonRules.Advance(nextCharacter,assets,nextRun,room,quests,clear,dungeonClear);
        string result=JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(actor,actual,clear,dungeonClear,
            LocalDungeonCombatRules.RoomMaps(room),nextRun.ClearElapsedMilliseconds,nextRun.MonsterExperienceTotals)
            {Drops=ground,DropRuleHash=dropHash,QuestDrop=questDrop.Receipt,MaterialPolicy=materialProof,OculusBossPolicy=bossDrop?.Proof,Luck=dropPlan.Luck,FirstHunt=firstHunt,ApcIndependentPolicy=apcIndependent?LocalDungeonApcDropRules.Create(run,monster,dropHash,rewards):null});
        LocalAssetsSnapshot nextAssets;long abaddonMailId=0,festivalMailId=0;
        LocalDarkBoard? darkBoard=null;long darkMailId=0;
        LocalRaidState? ozma=null;long ozmaMailId=0;
        try
        {
            nextAssets=LocalAssetMutations.PlanChange(account,assets,[],questDrop.Grants,new(),new(key,input,result),nextCharacter);
            if(dungeonClear&&run.Gate==37&&nextCharacter.Gameplay.GuildFestival?.Mission!=null)
                (nextCharacter,nextAssets,festivalMailId)=LocalGuildFestival.Clear(nextCharacter,nextAssets,nextRun,key,questItems,_time.GetUtcNow());
            if(dungeonClear&&LocalRubyCurse.Supported(run.Definition.Id))nextAssets=LocalRubyCurse.AttachClear(nextAssets,nextRun,key);
            if(dungeonClear&&run.Gate==LocalDarkDimension.Gate)
            {
                var now=_time.GetUtcNow();
                var history=await store.ReadAbaddonHistoryAsync(account,token);
                var board=LocalDarkDimension.Read(history,character.Id,now);
                var traceTeam=nextRun.TraceTeam is not null&&nextRun.LastRevived
                    ?await LocalBlackCrowEliteTeam.PrepareAsync(store,account,token,LocalBlackCrowEliteTeam.DarkGroup):null;
                (nextCharacter,nextAssets,darkMailId,darkBoard)=LocalDarkDimension.Complete(nextCharacter,nextAssets,nextRun,key,board,questItems,now,traceTeam);
            }
            if(dungeonClear&&run.Gate==LocalSirocoChallenge.Gate)
                (nextCharacter,nextAssets,ozmaMailId)=LocalSirocoChallenge.Complete(nextCharacter,nextAssets,nextRun,key,_time.GetUtcNow());
            if(dungeonClear&&run.Definition.LegacyStage is {} ordinaryStage)
                (nextCharacter,nextAssets,ozmaMailId)=ordinaryStage.Complete(nextCharacter,nextAssets,nextRun,key,_time.GetUtcNow());
            if(dungeonClear&&run.Definition.Id==LocalCountedDungeon.Revelation)
                (nextCharacter,nextAssets,ozmaMailId)=LocalCountedDungeon.CompleteRevelation(nextCharacter,nextAssets,nextRun,
                    await store.ReadAbaddonHistoryAsync(account,token),_time.GetUtcNow());
            if(dungeonClear&&run.Definition.Aeterna is {} expedition)nextAssets=expedition.Complete(nextAssets,nextRun,key);
            if(dungeonClear&&run.Definition.GriefFloor>0)nextAssets=LocalGriefRules.AttachClear(nextAssets,nextRun,key);
            if(dungeonClear&&run.Definition.GraveFloor>0)nextAssets=LocalGraveRules.AttachClear(nextAssets,nextRun,key);
            if(clear&&run.Definition.Abaddon)nextAssets=LocalAbaddonRules.AttachRoom(nextAssets,nextRun,key);
            if(clear&&run.Definition.Abaddon)
                (nextCharacter,nextAssets,abaddonMailId)=LocalAbaddonMailRules.Floor(nextCharacter,nextAssets,nextRun,key,_time.GetUtcNow());
            if(dungeonClear&&run.SoloLesson is null)nextCharacter=LocalTitleDungeon.Cleared(nextCharacter,nextRun,nextAssets,
                context.Snapshot.Get<LocalTitleConsumable>()?.Run==run.RunId);
            nextAssets=LocalOculusBossDropRules.Attach(nextAssets,key,bossDrop?.Proof);
            if(exileDrop is not null)nextAssets=LocalReceiptAdditions.Append(nextAssets,exileDrop.Receipt);
            nextAssets=LocalDungeonFirstHuntRules.Attach(nextAssets,key,firstHunt);
            if(dungeonClear&&LocalRaid.IsClassicGate(run.Gate))
                (ozma,nextCharacter,nextAssets,ozmaMailId)=LocalClassicRewards.Complete(context.Snapshot.Get<LocalRaidState>(),
                    nextRun,nextCharacter,nextAssets,key,_time,LocalClassicRewards.IsFinalMap(run.Definition.Id)
                        ?await store.ReadAbaddonHistoryAsync(account,token):[]);
            if(dungeonClear&&run.Gate==LocalSirocoRun.Gate)
                (ozma,nextCharacter,nextAssets,ozmaMailId)=LocalSirocoRun.Complete(context.Snapshot.Get<LocalRaidState>(),
                    nextRun,nextCharacter,nextAssets,key,_time);
            if(dungeonClear&&run.Gate==LocalOzmaGuide.Gate)
                (ozma,nextCharacter,nextAssets,ozmaMailId)=LocalOzmaRun.Complete(context.Snapshot.Get<LocalRaidState>(),
                    nextRun,nextCharacter,nextAssets,key,_time);
            if(ozma is not null&&!assets.Receipts.ContainsKey(LocalRaid.ClearKey(nextRun)))
            {
                // 同一局的名册及 GM 标志随攻坚结算转发，其他小队和重连补记都沿用这一份。
                ozma=ozma with {TitleOfficers=report.TitleOfficers,TitleGmClear=ozma.TitleGmClear||nextRun.TitleGmKill};
                nextCharacter=LocalTitleDungeon.RaidCleared(nextCharacter,ozma,run.Definition.Id);
                nextCharacter=LocalQuestsRules.AdvanceRaid(nextCharacter,ozma,run.Definition.Id);
            }
        }
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        IPreparedLocalAssetsWrite write;
        LocalPetGrowthPlan? growth=null;
        if(clear&&petGrowth is not null)
        {
            growth=LocalPetGrowthRules.Plan(account,assets,nextCharacter,nextAssets,run,actor,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),petGrowth);
            if(growth is not null){nextCharacter=growth.Character;nextAssets=growth.Assets;}
        }
        // 战令击杀证明只认本人亲手击杀；组队副本里归属为队友的击杀照常结算经验/掉落，
        // 但不计入本人战令（证明校验要求 owner==本人，否则提交抛异常并终止会话导致掉线）。
        var battlePassCombat=playerKill&&report.ReportedOwnerKey==character.Id
            ?new LocalBattlePassCombatProof(run,nextRun,room,actor)
                {PendingPassiveHunt=pendingPassiveClear,PendingMonsterHunt=pendingMonsterHunt}:null;
        var window=context.DungeonSaves;
        // An event drop can be queried against its durable daily cap immediately after C39.
        bool partyKill=playerKill&&teammate&&growth is null&&!dungeonClear&&!run.InCinematicLayer;
        if(window!=null&&(growth!=null||dungeonClear||battlePassCombat==null&&!partyKill||ground.Any(drop=>drop.Reward.GoldenSand)))
        {
            await window.FlushAsync();
            window=null;
        }
        try{write=window!=null&&store is ILocalDungeonSaveStore batch
            ?await batch.PrepareDungeonStepAsync(window,account,assets,nextCharacter,nextAssets,battlePassCombat,
                partyKill?(nextRun,room,actor):null,token)
            :battlePassCombat is not null
            ?await store.PrepareBattlePassCombatAsync(account,assets,nextCharacter,nextAssets,battlePassCombat,growth,token)
            :partyKill
                ?await store.PreparePartyKillAsync(account,assets,nextCharacter,nextAssets,nextRun,room,actor,token)
            :growth is null?await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token)
            :await store.PreparePetGrowthAsync(account,assets,growth,token);}
        catch(LocalEntryPersistenceException){return Result(LocalDungeonCombatStatus.Rejected,actor,"Preparation rolled back");}
        try
        {
            if(abaddonMailId==0&&ozmaMailId==0&&darkMailId==0&&festivalMailId==0)LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);
            else LocalCommerceExecutor.ValidatePrepared(account,assets,nextCharacter,
                LocalBattlePassGameplayProgress.Normalize(write,account,assets,nextCharacter,nextAssets),write.ProposedAccount,write.ProposedAssets);
            bool questChanged=!questDrop.Grants.IsEmpty||!LocalItemRules.SameProfile(character.Gameplay with {Progression=nextCharacter.Gameplay.Progression},nextCharacter.Gameplay);
            var accepted=new CommandEffect("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,
                write.ProposedAccount,write.ProposedAssets,nextRun,actor,actual,questChanged,change.Level!=character.Level,true)
                {Drops=ground,DropRuleHash=dropHash,QuestItemsChanged=!questDrop.Grants.IsEmpty,DungeonClearCommitted=dungeonClear,
                    ElevatorStopped=monster.ElevatorController,
                    WatcherGaugeChanged=change.Progression.WatcherGauge!=character.Gameplay.Progression.WatcherGauge,
                    PetGrowth=growth?.Notification,Ozma=ozma,OzmaMailId=ozmaMailId,DarkBoard=darkBoard,DarkMailId=darkMailId,
                    FestivalMailId=festivalMailId,
                    ProvenanceVersion=stormCleanup?LocalStormLaneRules.SourceVersion(stormProof!):summoned is not null?LocalDungeonSummonRules.Version:unattributed?LocalDungeonCombatRules.UnattributedVersion:terminal?LocalDungeonScriptTerminal.SourceVersion(scriptProof!):report.GmAuthorized?LocalDungeonCombatRules.GmVersion:cleanup?LocalDungeonCombatRules.BossCleanupVersion:companion!=0?LocalDungeonCombatRules.CompanionVersion:LocalDungeonCombatRules.Version});
            return new("LocalDungeonCombat",Prepared:new LocalDungeonPreparedEffect(write,accepted,
                Result(LocalDungeonCombatStatus.Rejected,actor,"Commit rolled back")));
        }
        catch{write.Dispose();throw;}
    }
}
