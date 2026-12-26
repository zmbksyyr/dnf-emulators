using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class DungeonCombatTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dungeon ordinary PVF grammar freezes team blockers layered quest maps and selected boss provenance",CatalogGrammar);
        yield return("Dungeon native no-drop death notice and character-state projection retain exact widths",DeathWire);
        yield return("Dungeon delegated death SQLite rollback retains HP EXP task-map quest and permanent full report as one commit",()=>DeathTransaction(1));
        yield return("Dungeon tenfold monster EXP commits once and rejects replay under a changed event qualification",()=>DeathTransaction(10));
        yield return("Dungeon restricted advancement deaths preserve quest transaction and replay without EXP or random drops",()=>DeathTransaction(1,rewardRestricted:true));
        yield return("Dungeon hostile APC boss uses permanent combat receipts without monster EXP or item rewards",()=>DeathTransaction(1,hostileApc:true));
        yield return("Dungeon companion attribution binds only positive AIC statistics to loaded run actors and never blocks a room",CompanionAttribution);
        yield return("Dungeon cross-room companion ordinary death commits EXP quest drops once with SQLite rollback and complete receipts",()=>DeathTransaction(1,true,false));
        yield return("Dungeon cross-room companion boss death commits clear rewards once with SQLite rollback and complete receipts",()=>DeathTransaction(1,true));
        yield return("Dungeon Golem AIC2012 ordinary death retains companion transaction rollback and replay boundaries",()=>DeathTransaction(1,true,false,new(2012,23,5,1)));
        yield return("Dungeon Golem AIC6114 boss death retains companion transaction rollback and replay boundaries",()=>DeathTransaction(1,true,true,new(6114,23,5,0)));
        yield return("Dungeon passive770 collision reserves distinct monster identities and opens the next room once",()=>DeathTransaction(1,boss:false,passiveCollision:true));
        yield return("Dungeon enemy-only death from another room removes the last blocking spawn without rewards",EnemyOnlyRoomDeath);
    }
    private const string Dungeon="""
        [basis level]
        5
        [minimum required level]
        1
        [experience increasing point]
        1.25
        [maze info]
        [size]
        2 1
        [greed]
        `BE`
        [start map]
        0 0
        [/start map]
        [boss map]
        1 0
        [/boss map]
        [map specification]
        `map` 0 0 100 103
        `layered` 1 0 76124 76125 76126
        `map` 1 0 101
        `boss` 1 0 102 104
        [/map specification]
        """;
    private const string Map="""
        [monster team]
        1 0
        [monster]
        1 1 0 20 20 0 0 0 `[normal]` `[boss]`
        2 0 3 30 30 0 0 0 `[normal]` `[normal]`
        [/monster]
        """;
    private static Task CatalogGrammar()
    {
        var reads=new List<uint>();
        var definition=LocalDungeonCatalog.ParseDefinition(3,Dungeon,id=>{reads.Add(id);return id==102?Map:"";},id=>id is 1 or 2)!;
        Check.True(reads.SequenceEqual(new uint[]{100,102}));Check.Equal(1.25m,definition.ExperienceMultiplier);
        var boss=definition.Rooms.Single(room=>room.X==1);
        Check.Equal(102U,boss.MapId);Check.True(boss.MapAliases.SetEquals(new uint[]{101,76124,76125,76126}));
        Check.True(boss.Monsters[0].BlocksRoom);Check.True(!boss.Monsters[1].BlocksRoom);
        Check.Equal((byte)5,boss.Monsters[0].Level);Check.Equal((byte)3,boss.Monsters[1].Level);
        Check.Equal((byte)3,boss.Monsters[0].Type);Check.Equal(64,definition.ResourceHash.Length);
        var dummy=LocalDungeonCatalog.ParseDefinition(3,Dungeon,id=>id==102?Map.Replace("`[normal]` `[boss]`","`[fixed]` `[dummy]` `[boss]`",StringComparison.Ordinal):"",id=>true)!;
        var dummyBoss=dummy.Rooms.Single(row=>row.X==1).Monsters[0];
        Check.True(dummyBoss.Dummy);Check.Equal((byte)3,dummyBoss.Type);Check.True(dummyBoss.BlocksRoom);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(3,Dungeon,
            id=>id==102?Map.Replace("`[normal]` `[boss]`","`[fixed]` `[dummy]`",StringComparison.Ordinal):"",id=>true));
        Check.True(definition.SelectableDifficulties.IsEmpty);
        var flagged=LocalDungeonCatalog.ParseDefinition(3,Dungeon+"\n[difficulty level]\n1 1 1 1 0\n",id=>id==102?Map:"",id=>true)!;
        Check.True(flagged.SelectableDifficulties.SequenceEqual(new byte[]{0,1,2,3}));
        Check.Equal((byte)0,flagged.SelectDifficulty(0)!.Difficulty);
        Check.Equal((byte)3,flagged.SelectDifficulty(3)!.Difficulty);
        Check.True(flagged.SelectDifficulty(3)!.StoryExperience is null);
        Check.True(flagged.SelectDifficulty(4) is null);
        var frozenQuest=flagged with {QuestConnections=ImmutableHashSet.Create((ushort)3145)};
        Check.True(frozenQuest.SelectDifficulty(3) is null);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(3,Dungeon+"\n[difficulty level]\n1 1 0\n",id=>id==102?Map:"",id=>true));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(3,Dungeon+"\n[difficulty level]\n1 1 2 1 0\n",id=>id==102?Map:"",id=>true));
        var same=LocalDungeonCatalog.ParseDefinition(3,Dungeon,id=>id==102?Map:"",id=>true)!;
        Check.Equal(definition.ResourceHash,same.ResourceHash);
        var changed=LocalDungeonCatalog.ParseDefinition(3,Dungeon,id=>id==102?Map.Replace("\r\n","\n",StringComparison.Ordinal).Replace("1 0\n","1 1\n",StringComparison.Ordinal):"",id=>true)!;
        Check.True(definition.ResourceHash!=changed.ResourceHash);Check.True(changed.Rooms.Single(r=>r.X==1).Monsters[1].BlocksRoom);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(3,Dungeon,id=>Map,id=>id==1));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(3,Dungeon.Replace("`layered` 1 0","`layered` 2 0",StringComparison.Ordinal),id=>Map,id=>true));
        var wrapped=LocalDungeonCatalog.ParseDefinition(3,Dungeon.Replace("76124 76125 76126","76124\n76125\n76126",StringComparison.Ordinal),id=>id==102?Map:"",id=>true)!;
        Check.True(wrapped.Rooms.Single(r=>r.X==1).MapAliases.SetEquals(boss.MapAliases));
        Check.Throws<OverflowException>(()=>LocalDungeonCatalog.ParseDefinition(3,Dungeon.Replace("76126","4294967296",StringComparison.Ordinal),id=>Map,id=>true));
        string taskMaze=Dungeon+"\n[maze info]\n[quest connection]\n0 3145 -1\n[size]\n2 1\n[greed]\n`BE`\n"
            +"[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n"
            +"[map specification]\n`map` 0 0 76121\n`boss` 1 0 76126\n[/map specification]\n";
        var task=LocalDungeonCatalog.ParseDefinition(3,taskMaze,id=>id==76126?Map:"",id=>true,1)!;
        Check.Equal((byte)1,task.MazeIndex);Check.True(task.QuestConnections.SetEquals(new ushort[]{3145}));
        Check.Equal(76121U,task.Start.MapId);Check.Equal(76126U,task.Rooms.Single(r=>r.X==1).MapId);
        Check.True(task.Rooms.All(r=>r.MapAliases.IsEmpty));
        return Task.CompletedTask;
    }
    private static Task DeathWire()
    {
        Check.Bytes(Convert.FromHexString("920100000000FF00"),LocalDungeonPackets.DeathNotice(402));
        Check.Bytes([0,0x92,1],LocalDungeonPackets.DeathRejected(402));Check.Bytes([0,255,255],LocalDungeonPackets.DeathRejected(uint.MaxValue));
        byte[] body=LocalDungeonPackets.Loaded(5,0x0102030405060708UL,36,7);
        byte[] expected=new byte[91];Convert.FromHexString("050807060504030201000000002400240007000700").CopyTo(expected,0);
        Check.Bytes(expected,body);
        return Task.CompletedTask;
    }
    private sealed class Experience(int eventMultiplier=1) : ILocalDungeonExperienceCatalog
    {public string Hash=>new(eventMultiplier==1?'E':'F',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>new LocalExperienceEventPolicy(eventMultiplier).Apply(25);}
    private sealed class CompanionDrops : ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);public int Calls {get;private set;}
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        {Calls++;return [new(9)];}
    }
    // Synthetic C39 follows the independently decoded N=2 layout: two 14-byte
    // rows at body31 (class, actor, U64 counter, U16 counter), with AIC actor405.
    private static byte[] CompanionBody(uint actor=406,ushort owner=ushort.MaxValue,ushort companion=405)
    {
        byte[] body=new byte[102];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);body[30]=2;
        Convert.FromHexString("110101001B000000000000000300").CopyTo(body,31);
        Convert.FromHexString("11F1950101000000000000000100").CopyTo(body,45);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(47),companion);body[^1]=0xA5;return body;
    }
    private static Task CompanionAttribution()
    {
        foreach(var companion in new LocalDungeonCompanion[]{new(65006,20,5,0),new(2012,23,5,0),new(2012,23,5,1),new(6114,23,5,0),
            new(27011,95,5,4){CreditsPlayerKills=true}})
            CompanionAttribution(companion);
        return Task.CompletedTask;
    }
    private static void CompanionAttribution(LocalDungeonCompanion companion)
    {
        var origin=new LocalDungeonRoom(0,0,100,[new(1,20,0),new(1,20,0),new(1,20,0)])
            {Companions=[companion]};
        var current=new LocalDungeonRoom(1,0,101,[new(70,20,0)]);
        var future=new LocalDungeonRoom(2,0,102,[new(71,20,3)]){Companions=[companion]};
        var definition=new LocalDungeonDefinition(3,1,0,2,0,origin){Rooms=[origin,current,future]};
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[3U],definition)
            {RunId=Guid.NewGuid(),Room=current,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0),((byte)1,(byte)0))};
        var body=CompanionBody();
        LocalDungeonDeathCommand Report(byte[] bytes)=>new(406,BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4)),bytes.ToImmutableArray());
        Check.True(LocalDungeonCombatRules.BodyMatches(Report(body)));Check.True(current.Companions.IsEmpty);
        Check.Equal((ushort)405,LocalDungeonCombatRules.ReportedCompanion(run,Report(body)));
        Check.True(LocalDungeonCombatRules.HasCompanionParticipation(Report(body),405));
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(run with {InitializedRooms=run.InitializedRooms.Remove((0,0))},Report(body)));
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(run with {RunId=Guid.NewGuid(),ActorFirst=600},Report(body)));
        Check.Equal((ushort)408,LocalDungeonCombatRules.ReportedCompanion(run with {InitializedRooms=run.InitializedRooms.Add((2,0))},Report(CompanionBody(companion:408))));
        foreach(var unsupported in new[]{companion with {Code=65007,CreditsPlayerKills=false},companion with {Type=0},companion with {Level=0},
            companion with {ScriptIndex=companion.Code==2012?(byte)2:(byte)1,CreditsPlayerKills=false}})
        {
            var changed=origin with {Companions=[unsupported]};
            var invalidRun=run with {Definition=definition with {Start=changed,Rooms=[changed,current,future]}};
            if(unsupported.Type!=5||unsupported.Level==0)
                Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReportedCompanion(invalidRun,Report(body)));
            else Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(invalidRun,Report(body)));
        }
        foreach(var invalid in new[]{CompanionBody(owner:1),CompanionBody(owner:405),CompanionBody(companion:404),
            CompanionBody(companion:408),CompanionBody(companion:999)})
            Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(run,Report(invalid)));
        foreach(int offset in new[]{45,49,57})
        {
            var invalid=(byte[])body.Clone();
            if(offset==45)BinaryPrimitives.WriteUInt16LittleEndian(invalid.AsSpan(offset),0x0111);
            else if(offset==49)BinaryPrimitives.WriteUInt64LittleEndian(invalid.AsSpan(offset),0);
            else BinaryPrimitives.WriteUInt16LittleEndian(invalid.AsSpan(offset),0);
            // 0x0111 also credits native character companions that explicitly allow it.
            Check.Equal((ushort)(offset==45&&companion.CreditsPlayerKills?405:0),LocalDungeonCombatRules.ReportedCompanion(run,Report(invalid)));
        }
        byte[] empty=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(empty,406);BinaryPrimitives.WriteUInt16LittleEndian(empty.AsSpan(4),ushort.MaxValue);
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(run,Report(empty)));
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(run,new(406,ushort.MaxValue,[])));
        var malformed=(byte[])body.Clone();malformed[30]=1;
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(run,Report(malformed)));
        var clearedOrigin=run with {Room=origin,DeadActors=ImmutableHashSet.Create((ushort)402,(ushort)403,(ushort)404)};
        Check.True(LocalDungeonCombatRules.RoomCleared(clearedOrigin,origin));Check.True(!clearedOrigin.DeadActors.Contains(405));
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(clearedOrigin,1,0));
        Check.Equal(current,LocalDungeonNavigation.Destination(clearedOrigin with {ClearedRooms=clearedOrigin.ClearedRooms.Add((0,0))},1,0));
    }
    private sealed class DeathReplayStore(ILocalAssetsStore store):ILocalAssetsStore
    {
        public int Reads {get;private set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {
            Reads++;
            return store.ReadAssetsAsync(expected,token);
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>throw new InvalidOperationException("A duplicate death must never write assets");
    }
    private static async Task DeathTransaction(int experienceMultiplier,bool companion=false,bool boss=true,LocalDungeonCompanion? companionTemplate=null,bool rewardRestricted=false,bool hostileApc=false,bool enemyAic=false,bool passiveCollision=false)
    {
        string file=Path.Combine(Program.Work,"DELEGATED-COMBAT-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(file);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true){DuelSkills=new([new(10,1,13)],7,3)}};
        using(var write=await store.PrepareCreateAsync(account,"COMBAT",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var quest=LocalQuestCatalog.Parse(3145,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","76126\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n3 -1\n[/dungeon info]\n");
        var apcQuest=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","hunt enemy",StringComparison.Ordinal)
            .Replace("100\n[/int data]","3 -1 1 2 1\n[/int data]",StringComparison.Ordinal));
        var monsterQuest=LocalQuestCatalog.Parse(101,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","hunt monster",StringComparison.Ordinal)
            .Replace("100\n[/int data]","3 -1 1 1\n[/int data]",StringComparison.Ordinal));
        var quests=new LocalGameplayRulesTests.QuestCatalog(enemyAic?[quest,apcQuest,monsterQuest]:[quest]);
        var accepted=LocalQuestsRules.Accept(account.Selected!,assets,quest,quests);
        if(enemyAic)
        {
            accepted=LocalQuestsRules.Accept(accepted,assets,apcQuest,quests);
            accepted=LocalQuestsRules.Accept(accepted,assets,monsterQuest,quests);
        }
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,accepted,assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        byte roomX=companion?(byte)1:(byte)0,type=boss?(byte)3:(byte)0;
        var room=new LocalDungeonRoom(roomX,0,76126,[new(1,5,type){AiScriptIndex=enemyAic?(byte)0:null},new(2,3,0,false)]);
        if(hostileApc)room=room with {Monsters=room.Monsters.SetItem(0,new(2005,50,3){AiScriptIndex=1})};
        if(passiveCollision)room=room with {PassiveObjectCodes=[770]};
        var origin=companion?new LocalDungeonRoom(0,0,100,[new(1,20,0),new(1,20,0),new(1,20,0)])
            {Companions=[companionTemplate??new(65006,20,5,0)]}:room;
        var destination=new LocalDungeonRoom(companion?(byte)2:(byte)1,0,76127,[new(3,5,3)]);
        var definition=new LocalDungeonDefinition(3,1,1,boss?roomX:destination.X,0,origin)
            {Rooms=companion?[origin,room,destination]:passiveCollision?[room,destination]:[room],ResourceHash=new('A',64),QuestConnections=ImmutableHashSet.Create((ushort)3145),
                DisableExperience=rewardRestricted,DisableDrops=rewardRestricted,DisableClearReward=rewardRestricted,UsesOrdinaryRewards=!rewardRestricted};
        var initialDead=companion?ImmutableHashSet.Create((ushort)402,(ushort)403,(ushort)404):ImmutableHashSet<ushort>.Empty;
        ushort actorFirst=402;
        if(passiveCollision)
        {
            var space=new LocalDungeonActorSpace(account.OwnerGuid,770);
            Check.Equal((ushort)402,space.Reserve(account.OwnerGuid,definition).First);
            actorFirst=space.Reserve(account.OwnerGuid,definition,dynamicCount:3).First;
            Check.Equal((ushort)771,actorFirst);
        }
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[3U],definition)
        {RunId=Guid.NewGuid(),ActorFirst=actorFirst,RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),Room=room,DeadActors=initialDead,
            ClearedRooms=companion?ImmutableHashSet.Create(((byte)0,(byte)0)):ImmutableHashSet<(byte,byte)>.Empty,
            InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0),(roomX,(byte)0))};
        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
        uint expectedAward=rewardRestricted||hostileApc||enemyAic?0U:experienceMultiplier==10?250U:25U;
        var drops=companion||rewardRestricted||hostileApc?new CompanionDrops():null;
        var combat=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(experienceMultiplier),new FoundationExecutor(),true,drops);
        ushort actor=companion?(ushort)406:actorFirst,owner=companion?ushort.MaxValue:account.Selected.Id;
        byte[] body=companion?CompanionBody():new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);body[30]=companion?(byte)2:(byte)1;body[^1]=0xA5;
        var command=new LocalDungeonDeathCommand(actor,owner,body.ToImmutableArray());
        if(experienceMultiplier==1&&!companion&&!rewardRestricted&&!hostileApc&&!passiveCollision)
        {
            run=run with {InCinematicLayer=true};
            var cinematicDeath=await combat.ExecuteAsync(command,Context(),default);
            Check.True(cinematicDeath.Prepared is null);
            // Scripted removals are acknowledged without awarding a kill or advancing the room.
            var cinematic=(LocalDungeonCombatOutcome)cinematicDeath.Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,cinematic.Result);
            Check.True(cinematic.StateChanges.IsEmpty&&cinematic.ExperienceAward==0&&cinematic.Drops.IsDefaultOrEmpty);
            Check.Equal(run,cinematic.Run);
            Check.Equal(0,(await store.ReadAssetsAsync(account,default)).Receipts.Count);
            run=run with {InCinematicLayer=false};
        }
        foreach(var invalid in new[]{command with {ReportedOwnerKey=0},command with {ActorKey=(uint)(actor+1)},command with {CompleteBody=[]}})
        {var denied=await combat.ExecuteAsync(invalid,Context(),default);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)denied.Outcome!).Result);Check.True(denied.Prepared is null);}
        var disabled=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor());
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await disabled.ExecuteAsync(command,Context(),default)).Outcome!).Result);
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=file,Pooling=false}.ToString()))
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER synthetic_death_failure BEFORE UPDATE OF receipts_json ON local_character_receipts WHEN NEW.receipts_json<>OLD.receipts_json BEGIN SELECT RAISE(ABORT,'synthetic death failure'); END;";sql.ExecuteNonQuery();}
        var failed=await combat.ExecuteAsync(command,Context(),default);Check.True(failed.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)failed.Outcome!).Result);
        var unchanged=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(0UL,unchanged.Selected!.Gameplay.Progression.Experience);Check.Equal(100U,unchanged.Selected.Gameplay.Progression.Hp);
        Check.Equal(1U,unchanged.Selected.Gameplay.Quests.Active[3145].Remaining[0]);Check.Equal(0,(await store.ReadAssetsAsync(account,default)).Receipts.Count);
        Check.True(run.DeadActors.SetEquals(initialDead));Check.True(!run.DungeonCleared);Check.True(run.GroundDrops.IsEmpty);
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=file,Pooling=false}.ToString()))
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="DROP TRIGGER synthetic_death_failure";sql.ExecuteNonQuery();}
        var effect=await combat.ExecuteAsync(command,Context(),default);Check.True(effect.Prepared is not null);
        using(effect.Prepared!)
        {
            var next=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;
            Check.True(run.DeadActors.SetEquals(initialDead));Check.Equal(0,assets.Receipts.Count);Check.True(run.GroundDrops.IsEmpty);
            Check.True(effect.Prepared.Commit() is null);account=next.Account;assets=next.Assets!;run=next.Run;
            Check.Equal(expectedAward,next.ExperienceAward);Check.True(next.QuestChanged);
            Check.Equal(companion?LocalDungeonCombatRules.CompanionVersion:LocalDungeonCombatRules.Version,next.ProvenanceVersion);
        }
        Check.True(run.DeadActors.SetEquals(initialDead.Add(actor)));Check.True(run.ClearedRooms.Contains((roomX,0)));Check.Equal(boss,run.DungeonCleared);
        if(passiveCollision)Check.Equal(destination,LocalDungeonNavigation.Destination(run,1,0));
        Check.Equal(0U,account.Selected!.Gameplay.Quests.Active[3145].Remaining[0]);Check.Equal((ulong)expectedAward,account.Selected.Gameplay.Progression.Experience);
        Check.Equal(expectedAward,run.MonsterExperienceTotals[type]);Check.Equal(1,assets.Receipts.Count);
        Check.Equal((ushort)(expectedAward==250?17:7),account.Selected.Gameplay.DuelSkills!.Sp);
        Check.Equal((ushort)3,account.Selected.Gameplay.DuelSkills.Tp);
        Check.Equal(new LocalLearnedSkill(10,1,13),account.Selected.Gameplay.DuelSkills.Skills.Single());
        if(enemyAic)
        {
            Check.Equal(0U,account.Selected!.Gameplay.Quests.Active[100].Remaining[0]);
            Check.Equal(1U,account.Selected.Gameplay.Quests.Active[101].Remaining[0]);
        }
        var key=LocalDungeonCombatRules.DeathKey(run,room,actor);var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(assets.Receipts[key].Input)!;
        Check.Bytes(body,Convert.FromBase64String(input.Body));Check.Equal(LocalDungeonCombatRules.Source,input.Source);
        Check.Equal(expectedAward,input.ExperienceAward);Check.True(LocalDungeonCombatRules.SupportedDeathSource(input));
        Check.Equal(companion?LocalDungeonCombatRules.CompanionVersion:LocalDungeonCombatRules.Version,input.Version);
        Check.Equal(companion?(ushort)405:(ushort)0,input.CompanionActor);Check.Equal((ushort)0,input.CleanupBossActor);
        Check.True(assets.Receipts[key].Revision==account.Selected.Revision);
        var committed=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
        Check.Equal(boss,committed.DungeonCleared);Check.True(committed.RoomCleared);
        if(rewardRestricted||hostileApc){Check.Equal(0,drops!.Calls);Check.True(committed.Drops.IsEmpty);Check.True(string.IsNullOrEmpty(committed.DropRuleHash));}
        Check.Equal(hostileApc?(byte?)1:enemyAic?(byte?)0:null,input.AiScriptIndex);
        if(companion)
        {
            Check.Equal(drops!.Hash,committed.DropRuleHash);var drop=committed.Drops.Single();
            Check.Equal(new LocalDungeonDropReward(9),drop.Reward);Check.Equal(account.Selected.Id,drop.OwnerActorKey);
            Check.Equal(actor,drop.MonsterActor);Check.Equal(key,drop.DeathKey);Check.Equal(drop,run.GroundDrops.Values.Single());
            Check.Equal(2,run.NextGroundSlot);Check.Equal(0L,assets.Gold);
            foreach(var corrupt in new[]{input with {CompanionActor=0},input with {CompanionActor=406},
                input with {Version=LocalDungeonCombatRules.Version},input with {CleanupBossActor=actor},
                input with {Body=Convert.ToBase64String(CompanionBody(companion:999))}})
            {
                var altered=assets with {Receipts=assets.Receipts.SetItem(key,assets.Receipts[key] with {Input=JsonSerializer.Serialize(corrupt)})};
                Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(account,altered,run,room,actor));
            }
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(account,assets,
                run with {InitializedRooms=run.InitializedRooms.Remove((0,0))},room,actor));
            if(boss)Check.Equal(actor,LocalDungeonCombatRules.CommittedCleanupBoss(account,assets,run,room));
            else Check.Equal(destination,LocalDungeonNavigation.Destination(run,2,0));
        }
        else
        {
            Check.True(!assets.Receipts[key].Input.Contains("\"CompanionActor\":",StringComparison.Ordinal));
            var legacyBody=(byte[])body.Clone();
            BinaryPrimitives.WriteUInt16LittleEndian(legacyBody.AsSpan(4),ushort.MaxValue);
            BinaryPrimitives.WriteUInt16LittleEndian(legacyBody.AsSpan(31),0x0111);
            BinaryPrimitives.WriteUInt16LittleEndian(legacyBody.AsSpan(33),account.Selected!.Id);
            BinaryPrimitives.WriteUInt64LittleEndian(legacyBody.AsSpan(35),668);
            BinaryPrimitives.WriteUInt16LittleEndian(legacyBody.AsSpan(43),11);
            legacyBody[^1]=0;
            var legacy=input with {Body=Convert.ToBase64String(legacyBody)};
            var legacyReport=new LocalDungeonDeathCommand(actor,ushort.MaxValue,legacyBody.ToImmutableArray());
            // Type3(Boss/AIC) 的 owner=FFFF 不得借用助手补尾刀规则（剧情终点合同）；
            // 普通怪物(前置房间)的玩家 0x0111 参战统计仍应被接受（黑色火山前置房间）。
            Check.Equal(!boss,LocalDungeonCombatRules.PlayerAssistedKill(legacyReport,room.Monsters[actor-actorFirst],account.Selected!.Id));
            var historical=assets with {Receipts=assets.Receipts.SetItem(key,assets.Receipts[key] with {Input=JsonSerializer.Serialize(legacy)})};
            if(boss)Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(account,historical,run,room,actor));
            else Check.Equal(boss,LocalDungeonCombatRules.ReadCommittedDeath(account,historical,run,room,actor).DungeonCleared);
        }
        long revision=account.Selected.Revision;
        int rolls=drops?.Calls??0;
        var repeated=new DeathReplayStore(store);
        combat=new LocalDungeonCombatExecutor(repeated,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(experienceMultiplier),new FoundationExecutor(),true,drops);
        var replay=await combat.ExecuteAsync(command,Context(),default);Check.True(replay.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)replay.Outcome!).Result);
        Check.Equal(1,repeated.Reads);
        Check.Equal(0U,((LocalDungeonCombatOutcome)replay.Outcome!).ExperienceAward);Check.Equal(revision,((LocalDungeonCombatOutcome)replay.Outcome!).Account.Selected!.Revision);
        Check.Equal(companion?LocalDungeonCombatRules.CompanionVersion:LocalDungeonCombatRules.Version,((LocalDungeonCombatOutcome)replay.Outcome!).ProvenanceVersion);
        Check.Equal(rolls,drops?.Calls??0);
        if(experienceMultiplier==10)
        {
            var ordinaryCombat=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
            var changedRate=await ordinaryCombat.ExecuteAsync(command,Context(),default);
            Check.True(changedRate.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)changedRate.Outcome!).Result);
            Check.Equal((ulong)expectedAward,((LocalDungeonCombatOutcome)changedRate.Outcome!).Account.Selected!.Gameplay.Progression.Experience);
        }
        body[^1]^=1;var conflict=await combat.ExecuteAsync(command with {CompleteBody=body.ToImmutableArray()},Context(),default);
        var rejection=(LocalDungeonCombatOutcome)conflict.Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Rejected,rejection.Result);
        Check.True(conflict.Prepared is null&&rejection.StateChanges.IsEmpty);
        Check.Equal(companion?2:1,repeated.Reads);
        if(experienceMultiplier==10)
        {
            var current=assets;
            assets=current with {Revision=current.Revision-1};
            var stale=await combat.ExecuteAsync(command with {CompleteBody=body.ToImmutableArray()},Context(),default);
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)stale.Outcome!).Result);
            Check.Equal(2,repeated.Reads);
            assets=current with {Receipts=current.Receipts.SetItem(key,current.Receipts[key] with {Input="{"})};
            var malformed=await combat.ExecuteAsync(command,Context(),default);
            Check.Equal("Committed death source is malformed",((LocalDungeonCombatOutcome)malformed.Outcome!).Reason!);
            assets=current;
        }
        Check.Equal(rolls,drops?.Calls??0);
        var reopened=new SqliteStateStore(file);await reopened.InitializeLocalEntryAsync(default);
        var durable=await reopened.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);var durableAssets=await reopened.ReadAssetsAsync(durable,default);
        Check.Equal(revision,durable.Selected!.Revision);Check.Equal((ulong)expectedAward,durable.Selected.Gameplay.Progression.Experience);
        Check.Equal(0U,durable.Selected.Gameplay.Quests.Active[3145].Remaining[0]);Check.Equal(1,durableAssets.Receipts.Count);
        Check.Equal(assets.Receipts[key].Input,durableAssets.Receipts[key].Input);
    }
}
