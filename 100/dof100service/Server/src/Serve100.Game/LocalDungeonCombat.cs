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
}
public sealed record LocalDungeonPendingCleanup(byte X,byte Y,uint MapId,ImmutableArray<byte> CompleteBody);
public sealed record LocalDungeonDrainCleanupCommand(Guid RunId,ushort Actor) : SessionCommand;
public sealed record LocalDungeonDeathReceiptInput(string Source,string Version,string Account,Guid OwnerGuid,long Epoch,
    ushort Character,Guid RunId,uint Dungeon,byte MazeIndex,byte RoomX,byte RoomY,uint MapId,ImmutableArray<uint> Maps,
    ushort Actor,uint Code,byte Level,byte Type,bool BlocksRoom,string ResourceHash,decimal ExperienceMultiplier,
    byte RewardLevel,string ExperienceHash,uint ExperienceAward,byte Class,ushort Opcode,string Body)
{
    // Omitted for ordinary v1 receipts so their original complete input remains stable.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort CleanupBossActor { get; init; }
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
    public LocalPetGrowthNotification? PetGrowth {get;init;}
    public bool DungeonClearCommitted {get;init;}
    public uint? PassiveObjectCode {get;init;}
    public ImmutableArray<LocalDungeonGroundDrop> Drops { get; init; }=[];
    public string DropRuleHash { get; init; }="";
    public string ProvenanceVersion { get; init; }=LocalDungeonCombatRules.Version;
    public LocalOculusState? Oculus { get; init; }
    public long AbaddonMailId {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Result==LocalDungeonCombatStatus.Deferred?[Run]:!Apply||Assets is null?[]:Oculus is {} party?[Account,Assets,Run,party]:[Account,Assets,Run];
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
            var report=new LocalDungeonDeathCommand(input.Actor,ushort.MaxValue,body);
            if(!IsUnattributedDeath(report,new(input.Code,input.Level,input.Type,input.BlocksRoom){Dummy=input.Dummy,AiScriptIndex=input.AiScriptIndex})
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
        return room.Monsters.Select((m,i)=>(m,i)).All(row=>!row.m.BlocksRoom||run.DeadActors.Contains(checked((ushort)(first+row.i))));
    }
    public static ImmutableArray<uint> RoomMaps(LocalDungeonRoom room)=>room.MapAliases.Prepend(room.MapId).Distinct().Order().ToImmutableArray();
    public static string DeathKey(LocalDungeonState run,LocalDungeonRoom room,ushort actor)=>$"dungeon-death:{run.RunId:N}:{run.Definition!.MazeIndex}:{room.X}:{room.Y}:{actor}";
    public static string RoomKey(LocalDungeonState run,LocalDungeonRoom room)=>$"dungeon-room-clear:{run.RunId:N}:{run.Definition!.MazeIndex}:{room.X}:{room.Y}";
    public static LocalCharacter AdvanceRoom(LocalCharacter character,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,ILocalQuestCatalog quests)
    {
        foreach(uint map in RoomMaps(room))character=LocalQuestsRules.AdvanceDungeon(character,assets,
            new(RoomKey(run,room)+":"+map,checked((int)run.Definition!.Id),LocalQuestDungeonEventKind.RoomCleared,MapId:map,Difficulty:run.Definition.Difficulty),quests);
        return character;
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
                    CompanionActor=report.GmAuthorized||unattributedDeath||cleanupBossActor!=0||scriptTerminal is not null||summoned is not null||stormCleanup is not null?(ushort)0:ReportedCompanion(run,report),AiScriptIndex=monster.AiScriptIndex,Dummy=monster.Dummy,ScriptTerminal=scriptTerminal,SummonedActor=summoned,StormCleanup=stormCleanup});
    private static string ReportVersion(LocalDungeonState run,LocalDungeonDeathCommand report,ushort cleanupBossActor)=>
        report.GmAuthorized?GmVersion:cleanupBossActor!=0?BossCleanupVersion:ReportedCompanion(run,report)!=0?CompanionVersion:Version;
    // The native statistics identify a participant, not necessarily the final killer.
    // This explicit local policy credits an otherwise unowned death only when the
    // report names an explicitly supported actor generated in this run's loaded rooms.
    public static bool HasCompanionParticipation(LocalDungeonDeathCommand report,ushort actor)=>
        HasCompanionParticipation(report,actor,0xF111)||HasCompanionParticipation(report,actor,0x0211);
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
                if(HasCompanionParticipation(report,actor,0xF111))return actor;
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
                if(origin.Monsters[i] is not {BlocksRoom:false,Type:<3,Dummy:false,AiScriptIndex:null})continue;
                ushort actor=checked((ushort)(first+i));
                if(actor!=report.ActorKey&&HasCompanionParticipation(report,actor,0x0211))return actor;
            }
        }
        return 0;
    }
    public static bool IsBossCleanupReport(LocalDungeonDeathCommand report,LocalDungeonMonster monster)=>
        BodyMatches(report)&&report.ReportedOwnerKey==ushort.MaxValue&&report.CompleteBody[30]==0&&(monster.Type<3||monster.Dummy);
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
    // Native 03CE2ACE keeps FFFF when no associated attacker exists; it is
    // independent of the reason byte written at 03CE33F9. Observed ordinary
    // room reports have reason0, not cinematic DESTROY reason7. Accept the
    // death only under the existing local delegation policy; no kill credit.
    public static bool IsUnattributedDeath(LocalDungeonDeathCommand report,LocalDungeonMonster monster)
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
            if(actor==report.ActorKey)return false;
            if(index>=0&&index<room.Monsters.Length)
            {
                if(room.Monsters[index] is not {Type:<3,Dummy:false,AiScriptIndex:null})return false;
                continue;
            }
            // 房间外敌人造成的死亡（如克雷发电站101：前一个房间的普通怪被Boss房
            // 业火之菲茨的火焰烧死，原生只给 0x0211 敌方统计行、owner=FFFF）。
            // 只接受同一副本内其它房间真实生成的普通怪actor；凭空编造的参与者
            // 仍然拒绝。这类统计行没有玩家/APC 归属，不能给奖励，但受害怪仍是
            // 本房间的普通阻塞怪；允许记移除，否则最后一只永远卡住房门。
            if(BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(31+14*i,2))!=0x0211
                ||!GeneratedOrdinaryActor(run,room,actor))return false;
        }
        return true;
    }
    // A local compatibility policy, not proof of the native client's death cause:
    // uncredited ordinary/dummy objects may finish only an already defeated boss room.
    // Every non-dummy boss must have an earlier attributed permanent death receipt.
    public static ushort CommittedCleanupBoss(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room,long beforeRevision=long.MaxValue)
    {
        if(run.Definition is not {} definition||room.X!=definition.BossX||room.Y!=definition.BossY)
            throw new InvalidDataException("Uncredited cleanup is outside the boss room");
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room}),dependency=0;
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if(room.Monsters[i].Type!=3||room.Monsters[i].Dummy)continue;
            ushort boss=checked((ushort)(first+i));
            if(!run.DeadActors.Contains(boss)||!assets.Receipts.TryGetValue(DeathKey(run,room,boss),out var receipt)
                ||receipt.Revision>=beforeRevision)
                throw new InvalidDataException("Uncredited cleanup requires an earlier committed death for every boss");
            ReadCommittedDeath(account,assets,run,room,boss);
            if(dependency==0)dependency=boss;
        }
        if(dependency==0)throw new InvalidDataException("Uncredited cleanup has no generated boss dependency");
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
            if(run.Definition?.Id==LocalWisdomRules.Dungeon)LocalWisdomRules.RequireEntry(assets,run);
            if(LocalStormLaneRules.Supported(run.Definition!.Id))LocalStormLaneRules.RequireEntry(assets,run);
            if(LocalRubyCurse.Supported(run.Definition!.Id))LocalRubyCurse.RequireEntry(assets,run);
            if(run.Definition.Abaddon)LocalAbaddonRules.RequireEntry(assets,run);
            var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)??throw new InvalidDataException("Death input is absent");
            if(!SupportedDeathSource(input))throw new InvalidDataException("Committed death source is invalid");
            var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)??throw new InvalidDataException("Death result is absent");
            var body=Convert.FromBase64String(input.Body).ToImmutableArray();
            if(body.Length<74)throw new InvalidDataException("Committed death report is incomplete");
            bool gm=input.Source==GmSource&&input.Version==GmVersion;
            var report=new LocalDungeonDeathCommand(actor,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]),body){GmAuthorized=gm};
            if(gm&&(input.CleanupBossActor!=0||body.Length!=74||body[30]!=0))throw new InvalidDataException("Committed GM death source is invalid");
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
                if(ReportedCompanion(run with {Room=room,InCinematicLayer=false},report)!=input.CompanionActor)
                    throw new InvalidDataException("Committed companion attribution is invalid");
            }
            else if(input.Version==UnattributedVersion)
            {
                if(room.X==run.Definition!.BossX&&room.Y==run.Definition.BossY
                    ||!UnattributedParticipantsInRoom(run,room,report)
                    ||LocalDungeonCinematicDestroy.Rule(room,index) is not null||LocalDungeonScriptTerminal.IsTarget(run,room,room.Monsters[index]))
                    throw new InvalidDataException("Unattributed death cannot bypass boss or script qualification");
            }
            else if(input.CleanupBossActor==0)
            {
                if(report.ReportedOwnerKey!=account.Selected!.Id||report.ReportedOwnerKey is 0 or ushort.MaxValue)
                    throw new InvalidDataException("Committed player death attribution is invalid");
            }
            else
            {
                bool treant=input.Dungeon==164&&IsTreantBreedingCleanup(room,index,input.Dungeon)&&IsTreantBreedingRemoval(report);
                if(!(IsBossCleanupReport(report,room.Monsters[index])||treant)||input.ExperienceAward!=0||result.ExperienceAward!=0
                    ||result.Drops.IsDefault||!LocalWisdomRules.IsPillarRewardActor(run,room.Monsters[index])
                        &&(!result.Drops.IsEmpty||result.DropRuleHash.Length!=0))
                    throw new InvalidDataException("Uncredited cleanup cannot grant experience or drops");
                if(CommittedCleanupBoss(account,assets,run,room,receipt.Revision)!=input.CleanupBossActor)
                    throw new InvalidDataException("Cleanup differs from its committed boss dependency");
            }
            if(!BodyMatches(report)||Input(account,run with {Room=room,InCinematicLayer=false},room,actor,room.Monsters[index],report,input.ExperienceHash,input.ExperienceAward,input.CleanupBossActor,input.ScriptTerminal,input.Version==UnattributedVersion,input.SummonedActor,input.StormCleanup)!=receipt.Input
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
            LocalDungeonApcDropRules.ValidateCommitted(run,room.Monsters[index],input,ordinary);
            if((run.Definition!.DisableExperience||room.Monsters[index].AiScriptIndex is not null)&&(input.ExperienceAward!=0||result.ExperienceAward!=0)
                ||(run.Definition.DisableDrops||room.Monsters[index].AiScriptIndex is not null&&ordinary.ApcIndependentPolicy is null)&&(!ordinary.Drops.IsEmpty||ordinary.DropRuleHash.Length!=0))
                throw new InvalidDataException("Committed death violates the dungeon reward restrictions");
            LocalDungeonDropRules.ValidateDrops(run,room,actor,account.Selected!.Id,result.Drops);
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
    ILocalDungeonObjectDropCatalog? objectDrops=null,ILocalPetGrowthCatalog? petGrowth=null) : ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalDungeonDeathCommand or LocalDungeonDrainCleanupCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalDungeonCombatStatus status,ushort actor=0,string? reason=null)=>new("LocalDungeonCombat",
            new LocalDungeonCombatOutcome(status,account,assets,run,actor,Reason:reason));
        LocalDungeonDeathCommand report;
        if(command is LocalDungeonDrainCleanupCommand drain)
        {
            if(drain.RunId!=run.RunId||run.Room is not {} current||!run.PendingBossCleanup.TryGetValue(drain.Actor,out var pending)
                ||pending.X!=current.X||pending.Y!=current.Y||pending.MapId!=current.MapId||pending.CompleteBody.Length<6)
                return Result(LocalDungeonCombatStatus.Rejected,drain.Actor,"Deferred cleanup no longer belongs to the current run and room");
            report=new(drain.Actor,BinaryPrimitives.ReadUInt16LittleEndian(pending.CompleteBody.AsSpan()[4..]),pending.CompleteBody);
        }
        else report=(LocalDungeonDeathCommand)command;
        if(!enabled&&!report.GmAuthorized)return Result(LocalDungeonCombatStatus.Rejected,reason:"Local client combat delegation is disabled");
        if(LocalAbaddonMechanicsRules.Failed(run))return Result(LocalDungeonCombatStatus.Rejected,reason:"Abaddon attempt has failed");
        if(!LocalEntryRules.Owns(account,context.SessionId)||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready
            ||run.InCinematicLayer&&!LocalDungeonScriptTerminal.AwakeningLayerLoaded(run)&&!LocalNoireCinematic.Loaded(run)&&!LocalWisdomStory.Loaded(run)||run.RunId==Guid.Empty||run.Death is not null||account.Selected is not {Gameplay.Initialized:true} character
            ||character.Gameplay.Progression.Hp==0)return Result(LocalDungeonCombatStatus.Rejected,reason:"No living player in a current loaded run");
        if(!LocalDungeonCombatRules.BodyMatches(report)||report.ActorKey==0)
            return Result(LocalDungeonCombatStatus.Rejected,reason:"Report identity or complete body is invalid");
        var room=LocalWisdomStory.Room(run);
        if(!run.InitializedRooms.Contains((room.X,room.Y)))return Result(LocalDungeonCombatStatus.Rejected,reason:"The current room was not confirmed loaded");
        if(context.Snapshot.Get<LocalDungeonSettlementState>() is {} settlement&&settlement.Current(account,run)
            &&(settlement.ExitOption is not null||!run.DungeonCleared||!LocalDungeonCombatRules.IsSettlementAltar(run,room,report.ActorKey)))
            return Result(LocalDungeonCombatStatus.Rejected,reason:"The run is already in settlement");
        if(!run.InCinematicLayer&&room.PassiveObjectCodes.Contains(report.ActorKey))
            return await LocalDungeonPassiveCombat.ExecuteAsync(store,quests,report,account,assets,run,room,token,questItems,
                nativeDropOnly?false:enableServerQuestDropRolls,objectDrops);
        if(report.ActorKey>=ushort.MaxValue)return Result(LocalDungeonCombatStatus.Rejected,reason:"Generated actor exceeds its native identity range");
        ushort actor=checked((ushort)report.ActorKey);
        if(run.InCinematicLayer&&actor!=LocalDungeonNavigation.ActorBase(run with {Room=room}))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Only the shared script terminal belongs to this layer");
        if(run.Definition?.Id==LocalWisdomRules.Dungeon)
        {
            int wisdomIndex=actor-LocalDungeonNavigation.ActorBase(run);
            if(wisdomIndex>=0&&wisdomIndex<room.Monsters.Length&&room.Monsters[wisdomIndex].HellPhase>1
                &&!(room.Monsters[wisdomIndex].HellPhase==8&&LocalDungeonCombatRules.IsBossCleanupReport(report,room.Monsters[wisdomIndex])))
            {
                ushort phase=room.Monsters[wisdomIndex].HellPhase;
                if(room.Monsters.Select((monster,index)=>(monster,index)).Any(row=>row.monster.HellPhase>0&&row.monster.HellPhase<phase
                    &&!run.DeadActors.Contains(checked((ushort)(LocalDungeonNavigation.ActorBase(run)+row.index)))))
                    return Result(LocalDungeonCombatStatus.Rejected,actor,"Wisdom pillar still has a living earlier phase");
            }
        }
        if(run.GmApcs.Any(a=>a.Actor==actor&&LocalGmApcRules.InRoom(a,run)))
        {
            // Administrative temporary actors never generate monster loot, EXP,
            // quest counters or clear eligibility. A repeated death is a no-op.
            assets=await store.ReadAssetsAsync(account,token);LocalAssetsRules.Validate(assets,account);
            bool replay=run.DeadActors.Contains(actor);
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(replay?LocalDungeonCombatStatus.Replay:LocalDungeonCombatStatus.Accepted,
                account,assets,run with {DeadActors=run.DeadActors.Add(actor)},actor,Apply:!replay){ProvenanceVersion="LocalGmApc/v1"});
        }
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        int index=actor-first;
        if(index<0||index>=room.Monsters.Length)return Result(LocalDungeonCombatStatus.Rejected,actor,"Object is not a generated spawn in this room");
        var monster=room.Monsters[index];
        bool stormCleanup=LocalStormLaneRules.Supported(run.Definition!.Id)&&room.StormCleanup?.Index==index
            ||LocalStormLaneRules.IsArrival(run,room,index,report);
        if(stormCleanup&&!(room.StormCleanup?.Index==index?LocalStormLaneRules.MatchesCleanup(report,character.Id):LocalStormLaneRules.Matches(report)))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Storm Lane dummy requires its bound zero-reward cleanup report");
        bool cinematic=LocalDungeonCinematicDestroy.Rule(room,index) is not null&&LocalDungeonCinematicDestroy.Matches(report);
        // A cinematic control dummy may only be removed by its frozen DESTROY,
        // never by an ordinary attributed kill (including a testing plugin).
        if(monster.Dummy&&LocalDungeonCinematicDestroy.Rule(room,index) is not null&&!cinematic)
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Cinematic control dummy requires its native destruction report");
        bool terminal=cinematic||LocalDungeonScriptTerminal.IsTarget(run,room,monster);
        if(terminal&&!cinematic&&!LocalDungeonScriptTerminal.ReportMatches(report,run))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Script terminal report differs from its bound native source");
        ushort companion=terminal||stormCleanup?(ushort)0:LocalDungeonCombatRules.ReportedCompanion(run,report);
        bool unattributed=companion==0&&!terminal&&!stormCleanup&&LocalDungeonCinematicDestroy.Rule(room,index) is null
            &&(room.X!=run.Definition!.BossX||room.Y!=run.Definition.BossY)&&LocalDungeonCombatRules.IsUnattributedDeath(report,monster)
            &&LocalDungeonCombatRules.UnattributedParticipantsInRoom(run,room,report);
        bool treantCleanup=!terminal&&!stormCleanup&&!unattributed
            &&run.Definition?.Id==164&&LocalDungeonCombatRules.IsTreantBreedingCleanup(room,index,run.Definition.Id)
            &&LocalDungeonCombatRules.IsTreantBreedingRemoval(report);
        bool cleanup=!terminal&&!stormCleanup&&!unattributed
            &&(LocalDungeonCombatRules.IsBossCleanupReport(report,monster)||treantCleanup);
        bool removal=terminal||stormCleanup||cleanup||unattributed;
        string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
        if(removal || assets is null || !assets.Current(account) || assets.Receipts.ContainsKey(key))
            assets=await store.ReadAssetsAsync(account,token);
        if(run.Definition?.Id==LocalWisdomRules.Dungeon)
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
        if(!removal&&companion==0&&summoned is null&&(report.ReportedOwnerKey!=character.Id||report.ReportedOwnerKey is 0 or ushort.MaxValue))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Report attribution does not match the current player");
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
            try{cleanupBoss=LocalDungeonCombatRules.CommittedCleanupBoss(account,assets,run,room);}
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
                            if(room.Monsters[n] is {Type:3,Dummy:false})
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
        uint award=removal||run.Definition.DisableExperience||monster.AiScriptIndex is not null||monster.HellPhase==8?0:experience.Reward(run.Definition,monster,run.RewardLevel);
        string input=LocalDungeonCombatRules.Input(account,run,room,actor,monster,report,experience.Hash,award,cleanupBoss,scriptProof,unattributed,summoned,stormProof);
        if(assets.Receipts.TryGetValue(key,out var prior))
        {
            if(!run.DeadActors.Contains(actor))
                return Result(LocalDungeonCombatStatus.Rejected,actor,"Death qualification conflicts with its permanent receipt");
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
                return Result(LocalDungeonCombatStatus.Rejected,actor,"Death qualification conflicts with its permanent receipt");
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
        if(run.Definition.Tournament is not null)
        {
            try{LocalTournamentRules.RequireNextDeath(run,actor);}
            catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        }
        LocalQuestDropPlan questDrop;
        try{questDrop=removal||!enableServerQuestDropRolls?new([],null):LocalQuestDrops.Plan(account,assets,run,key,monster.Code,
                monster.AiScriptIndex is null?(byte)1:(byte)2,quests,questItems);}
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        bool apcIndependent=!removal&&drops is ILocalDungeonApcDropCatalog apcSource&&apcSource.SupportsApcIndependent(run,monster);
        bool noDrops=removal||!run.Definition.AllowsOrdinaryMonsterDrops||monster.AiScriptIndex is not null&&!apcIndependent||monster.HellPhase==8;
        string dropHash=noDrops?"":drops?.Hash??"";
        if(!noDrops&&drops is not null&&(dropHash.Length!=64||!dropHash.All(Uri.IsHexDigit)))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Prepared ground reward provenance is unavailable");
        bool itemsRestricted=drops is ILocalDungeonItemDropRestrictionCatalog restrictionSource&&restrictionSource.RestrictsItems(monster);
        bool materialEligible=!itemsRestricted&&!nativeDropOnly&&!removal&&!report.GmAuthorized&&companion==0&&report.ReportedOwnerKey==character.Id
            &&materialDrops is not null&&LocalAwakeningMaterialDropRules.Eligible(run,monster);
        if(materialEligible&&(materialDrops!.Hash.Length!=64||!materialDrops.Hash.All(Uri.IsHexDigit)))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Prepared awakening material provenance is unavailable");
        LocalDungeonDropPlan dropPlan;LocalDungeonFirstHuntProof? firstHunt;
        try
        {
            firstHunt=LocalDungeonFirstHuntRules.Plan(account,assets,run,room,actor,monster,!removal,drops?.FirstHuntPolicy);
            dropPlan=noDrops||drops is null?new([]):drops.Plan(run,actor,monster,character,firstHunt);
            LocalDungeonLuckRules.ValidateProof(dropPlan.Luck);
        }
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        if(dropPlan.Luck is {} luckProof&&(luckProof.Before!=character.Gameplay.Progression.LuckPoints||luckProof.CharacterLevel!=character.Level))
            return Result(LocalDungeonCombatStatus.Rejected,actor,"Luck plan differs from the current character");
        ImmutableArray<LocalDungeonDropReward> rewards=dropPlan.Rewards;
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
        try{ground=removal?ImmutableArray<LocalDungeonGroundDrop>.Empty:LocalDungeonDropRules.Freeze(run,room,actor,character.Id,rewards,_time.GetUtcNow());}
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        var nextRun=run with {DeadActors=run.DeadActors.Add(actor),PendingBossCleanup=run.PendingBossCleanup.Remove(actor),
            NativeSummon=summoned is null?run.NativeSummon:new(summoned.AuthorizationKey,summoned.Actor),
            GroundDrops=run.GroundDrops.AddRange(ground.Select(d=>new KeyValuePair<uint,LocalDungeonGroundDrop>(d.ObjectKey,d))),
            NextGroundSlot=checked(run.NextGroundSlot+ground.Length)};
        bool clear=LocalDungeonCombatRules.RoomCleared(nextRun,room)
            &&(LocalWisdomStory.Loaded(run)?!run.DungeonCleared:!run.ClearedRooms.Contains((room.X,room.Y)));
        if(clear)nextRun=nextRun with {ClearedRooms=nextRun.ClearedRooms.Add((room.X,room.Y))};
        bool dungeonClear=!run.DungeonCleared&&clear&&room.X==run.Definition.BossX&&room.Y==run.Definition.BossY
            &&(run.Definition.Tournament is not null?LocalTournamentRules.Completed(nextRun)
                :room.Monsters.Select((m,i)=>(m,i)).Any(row=>row.m.Type==3&&nextRun.DeadActors.Contains(checked((ushort)(first+row.i)))));
        if(dungeonClear)nextRun=nextRun with {DungeonCleared=true,ClearElapsedMilliseconds=Elapsed(run.StartedAtTimestamp)};
        nextRun=LocalAbaddonMechanicsRules.Killed(run,nextRun,monster,clear,_time.GetTimestamp(),_time.TimestampFrequency);
        var change=removal?new LocalProgressionChange(character.Level,character.Stats,character.Gameplay.Progression)
            :LocalProgressionRules.AddExperience(character.Job,character.Level,character.Stats,character.Gameplay.Progression,award,progression);
        uint actual=checked((uint)(change.Progression.Experience-character.Gameplay.Progression.Experience));
        if(dropPlan.Luck is {} luck)change=change with {Progression=change.Progression with {LuckPoints=luck.After}};
        var totals=nextRun.MonsterExperienceTotals.ToArray();
        int kind=Math.Min(monster.Type,(byte)3);totals[kind]=(uint)Math.Min(uint.MaxValue,(ulong)totals[kind]+actual);
        nextRun=nextRun with {MonsterExperienceTotals=totals.ToImmutableArray()};
        var nextCharacter=character with {Level=change.Level,Stats=change.Stats,Gameplay=LocalSkillBuilds.ApplyProgression(character.Gameplay,change.Progression)};
        if(change.Level!=character.Level&&(change.Progression.GrowType&15)!=0&&skills is not null)
            nextCharacter=nextCharacter with {Gameplay=LocalSkillsRules.Advance(character.Job,change.Level,
                nextCharacter.Gameplay,change.Progression.GrowType,skills)};
        // 结尾电影销毁的Boss(如93阿登高地 75043 黎明之眼安祖·赛弗)本身就是该副本的
        // 击杀目标：客户端以冻结电影DESTROY上报(零奖励/零经验)，若目标正是进行中的
        // hunt enemy 任务目标，也要在击杀owner里推进计数，否则任务永远0/1、回调被拒。
        // Noire(3275)有独立电影任务路径，避免重复推进。
        if(!removal||cinematic&&monster.Type==3&&!LocalNoireCinematic.Loaded(run))
            nextCharacter=LocalQuestsRules.AdvanceDungeon(nextCharacter,assets,
                new(key,checked((int)run.Definition.Id),LocalQuestDungeonEventKind.MonsterKilled,checked((int)monster.Code),MonsterKind:monster.AiScriptIndex is null?1:2,MapId:room.MapId,Difficulty:run.Definition.Difficulty),quests);
        if(cinematic&&LocalNoireCinematic.Loaded(run))nextCharacter=LocalNoireCinematic.Advance(nextCharacter,scriptProof!,key,quests);
        if(clear)nextCharacter=LocalDungeonCombatRules.AdvanceRoom(nextCharacter,assets,nextRun,room,quests);
        if(dungeonClear)nextCharacter=LocalQuestsRules.AdvanceDungeon(nextCharacter,assets,
            new($"dungeon-clear:{run.RunId:N}",checked((int)run.Definition.Id),LocalQuestDungeonEventKind.DungeonCleared,MapId:room.MapId,Difficulty:run.Definition.Difficulty),quests);
        string result=JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(actor,actual,clear,dungeonClear,
            LocalDungeonCombatRules.RoomMaps(room),nextRun.ClearElapsedMilliseconds,nextRun.MonsterExperienceTotals)
            {Drops=ground,DropRuleHash=dropHash,QuestDrop=questDrop.Receipt,MaterialPolicy=materialProof,OculusBossPolicy=bossDrop?.Proof,Luck=dropPlan.Luck,FirstHunt=firstHunt,ApcIndependentPolicy=apcIndependent?LocalDungeonApcDropRules.Create(run,monster,dropHash,rewards):null});
        LocalAssetsSnapshot nextAssets;long abaddonMailId=0;
        try
        {
            nextAssets=LocalAssetMutations.PlanChange(account,assets,[],questDrop.Grants,new(),new(key,input,result),nextCharacter);
            if(dungeonClear&&LocalRubyCurse.Supported(run.Definition.Id))nextAssets=LocalRubyCurse.AttachClear(nextAssets,nextRun,key);
            if(clear&&run.Definition.Abaddon)nextAssets=LocalAbaddonRules.AttachRoom(nextAssets,nextRun,key);
            if(clear&&run.Definition.Abaddon)
                (nextCharacter,nextAssets,abaddonMailId)=LocalAbaddonMailRules.Floor(nextCharacter,nextAssets,nextRun,key,_time.GetUtcNow());
            nextAssets=LocalOculusBossDropRules.Attach(nextAssets,key,bossDrop?.Proof);
            nextAssets=LocalDungeonFirstHuntRules.Attach(nextAssets,key,firstHunt);
        }
        catch(InvalidDataException error){return Result(LocalDungeonCombatStatus.Rejected,actor,error.Message);}
        IPreparedLocalAssetsWrite write;
        LocalPetGrowthPlan? growth=null;
        if(clear&&petGrowth is not null)
        {
            growth=LocalPetGrowthRules.Plan(account,assets,nextCharacter,nextAssets,run,actor,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),petGrowth);
            if(growth is not null){nextCharacter=growth.Character;nextAssets=growth.Assets;}
        }
        var battlePassCombat=!removal&&!report.GmAuthorized&&companion==0&&summoned is null&&!monster.Dummy&&monster.AiScriptIndex is null
            ?new LocalBattlePassCombatProof(run,nextRun,room,actor):null;
        try{write=battlePassCombat is not null
            ?await store.PrepareBattlePassCombatAsync(account,assets,nextCharacter,nextAssets,battlePassCombat,growth,token)
            :growth is null?await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token)
            :await store.PreparePetGrowthAsync(account,assets,growth,token);}
        catch(LocalEntryPersistenceException){return Result(LocalDungeonCombatStatus.Rejected,actor,"Preparation rolled back");}
        try
        {
            if(abaddonMailId==0)LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);
            else LocalCommerceExecutor.ValidatePrepared(account,assets,nextCharacter,
                LocalBattlePassGameplayProgress.Normalize(write,account,assets,nextCharacter,nextAssets),write.ProposedAccount,write.ProposedAssets);
            bool questChanged=!questDrop.Grants.IsEmpty||!LocalItemRules.SameProfile(character.Gameplay with {Progression=nextCharacter.Gameplay.Progression},nextCharacter.Gameplay);
            var accepted=new CommandEffect("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,
                write.ProposedAccount,write.ProposedAssets,nextRun,actor,actual,questChanged,change.Level!=character.Level,true)
                {Drops=ground,DropRuleHash=dropHash,QuestItemsChanged=!questDrop.Grants.IsEmpty,DungeonClearCommitted=dungeonClear,
                    ProvenanceVersion=stormCleanup?LocalStormLaneRules.SourceVersion(stormProof!):summoned is not null?LocalDungeonSummonRules.Version:unattributed?LocalDungeonCombatRules.UnattributedVersion:terminal?LocalDungeonScriptTerminal.SourceVersion(scriptProof!):report.GmAuthorized?LocalDungeonCombatRules.GmVersion:cleanup?LocalDungeonCombatRules.BossCleanupVersion:companion!=0?LocalDungeonCombatRules.CompanionVersion:LocalDungeonCombatRules.Version});
            return new("LocalDungeonCombat",Prepared:new LocalDungeonPreparedEffect(write,accepted,
                Result(LocalDungeonCombatStatus.Rejected,actor,"Commit rolled back")));
        }
        catch{write.Dispose();throw;}
    }
    private static uint Elapsed(long started)
    {
        long now=Stopwatch.GetTimestamp();
        return started<=0||now<started?0:(uint)Math.Min(uint.MaxValue,(now-started)*1000d/Stopwatch.Frequency);
    }
}
