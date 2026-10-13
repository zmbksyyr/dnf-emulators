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

internal static class DungeonCombatTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dungeon ordinary PVF grammar freezes team blockers layered quest maps and selected boss provenance",CatalogGrammar);
        yield return("Dungeon native no-drop death notice and character-state projection retain exact widths",DeathWire);
        yield return("Dungeon delegated death SQLite rollback retains HP EXP task-map quest and permanent full report as one commit",()=>DeathTransaction(1));
        yield return("Dungeon tenfold monster EXP commits once and rejects replay under a changed event qualification",()=>DeathTransaction(10));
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
        `map` 0 0 100
        `layered` 1 0 76126
        `map` 1 0 101
        `boss` 1 0 102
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
        Check.Equal(102U,boss.MapId);Check.True(boss.MapAliases.SetEquals(new uint[]{101,76126}));
        Check.True(boss.Monsters[0].BlocksRoom);Check.True(!boss.Monsters[1].BlocksRoom);
        Check.Equal((byte)5,boss.Monsters[0].Level);Check.Equal((byte)3,boss.Monsters[1].Level);
        Check.Equal((byte)3,boss.Monsters[0].Type);Check.Equal(64,definition.ResourceHash.Length);
        var same=LocalDungeonCatalog.ParseDefinition(3,Dungeon,id=>id==102?Map:"",id=>true)!;
        Check.Equal(definition.ResourceHash,same.ResourceHash);
        var changed=LocalDungeonCatalog.ParseDefinition(3,Dungeon,id=>id==102?Map.Replace("1 0\n","1 1\n",StringComparison.Ordinal):"",id=>true)!;
        Check.True(definition.ResourceHash!=changed.ResourceHash);Check.True(changed.Rooms.Single(r=>r.X==1).Monsters[1].BlocksRoom);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(3,Dungeon,id=>Map,id=>id==1));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(3,Dungeon.Replace("`layered` 1 0","`layered` 2 0",StringComparison.Ordinal),id=>Map,id=>true));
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
        byte[] body=LocalDungeonPackets.Loaded(5,1234,36,7);Check.Equal(87,body.Length);
        Check.Equal(1234U,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1)));
        Check.Equal((ushort)36,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(9)));
        Check.Equal((ushort)36,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(11)));
        Check.Equal((ushort)7,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(13)));
        Check.Equal((ushort)7,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(15)));
        return Task.CompletedTask;
    }
    private sealed class Experience(int eventMultiplier=1) : ILocalDungeonExperienceCatalog
    {public string Hash=>new(eventMultiplier==1?'E':'F',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>new LocalExperienceEventPolicy(eventMultiplier).Apply(25);}
    private static async Task DeathTransaction(int experienceMultiplier)
    {
        string file=Path.Combine(Program.Work,"DELEGATED-COMBAT-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(file);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        using(var write=await store.PrepareCreateAsync(account,"COMBAT",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var quest=LocalQuestCatalog.Parse(3145,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","76126\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n3 -1\n[/dungeon info]\n");
        var quests=new LocalGameplayRulesTests.QuestCatalog(quest);
        var accepted=LocalQuestsRules.Accept(account.Selected!,assets,quest,quests);
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,accepted,assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,76126,[new(1,5,3),new(2,3,0,false)]);
        var definition=new LocalDungeonDefinition(3,1,1,0,0,room){Rooms=[room],ResourceHash=new('A',64),QuestConnections=ImmutableHashSet.Create((ushort)3145)};
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[3U],definition)
        {RunId=Guid.NewGuid(),RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
        uint expectedAward=experienceMultiplier==10?250U:25U;
        var combat=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(experienceMultiplier),new FoundationExecutor(),true);
        byte[] body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,402);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),account.Selected.Id);body[30]=1;body[^1]=0xA5;
        var command=new LocalDungeonDeathCommand(402,account.Selected.Id,body.ToImmutableArray());
        foreach(var invalid in new[]{command with {ReportedOwnerKey=0},command with {ActorKey=403},command with {CompleteBody=[]}})
        {var denied=await combat.ExecuteAsync(invalid,Context(),default);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)denied.Outcome!).Result);Check.True(denied.Prepared is null);}
        var disabled=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor());
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await disabled.ExecuteAsync(command,Context(),default)).Outcome!).Result);
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=file,Pooling=false}.ToString()))
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER synthetic_death_failure BEFORE UPDATE OF receipts_json ON local_entry_characters WHEN NEW.receipts_json<>OLD.receipts_json BEGIN SELECT RAISE(ABORT,'synthetic death failure'); END;";sql.ExecuteNonQuery();}
        var failed=await combat.ExecuteAsync(command,Context(),default);Check.True(failed.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)failed.Outcome!).Result);
        var unchanged=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(0U,unchanged.Selected!.Gameplay.Progression.Experience);Check.Equal(100U,unchanged.Selected.Gameplay.Progression.Hp);
        Check.Equal(1U,unchanged.Selected.Gameplay.Quests.Active[3145].Remaining[0]);Check.Equal(0,(await store.ReadAssetsAsync(account,default)).Receipts.Count);
        Check.True(run.DeadActors.IsEmpty);Check.True(!run.DungeonCleared);
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=file,Pooling=false}.ToString()))
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="DROP TRIGGER synthetic_death_failure";sql.ExecuteNonQuery();}
        var effect=await combat.ExecuteAsync(command,Context(),default);Check.True(effect.Prepared is not null);
        using(effect.Prepared!)
        {
            var next=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;
            Check.True(run.DeadActors.IsEmpty);Check.Equal(0,assets.Receipts.Count);
            Check.True(effect.Prepared.Commit() is null);account=next.Account;assets=next.Assets!;run=next.Run;
            Check.Equal(expectedAward,next.ExperienceAward);Check.True(next.QuestChanged);
        }
        Check.True(run.DeadActors.SetEquals(new ushort[]{402}));Check.True(run.ClearedRooms.Contains((0,0)));Check.True(run.DungeonCleared);
        Check.Equal(0U,account.Selected!.Gameplay.Quests.Active[3145].Remaining[0]);Check.Equal(expectedAward,account.Selected.Gameplay.Progression.Experience);
        Check.Equal(expectedAward,run.MonsterExperienceTotals[3]);Check.Equal(1,assets.Receipts.Count);
        var key=LocalDungeonCombatRules.DeathKey(run,room,402);var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(assets.Receipts[key].Input)!;
        Check.Bytes(body,Convert.FromBase64String(input.Body));Check.Equal(LocalDungeonCombatRules.Source,input.Source);
        Check.Equal(expectedAward,input.ExperienceAward);
        Check.True(assets.Receipts[key].Revision==account.Selected.Revision);
        Check.True(LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,402).DungeonCleared);
        long revision=account.Selected.Revision;
        var replay=await combat.ExecuteAsync(command,Context(),default);Check.True(replay.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)replay.Outcome!).Result);
        Check.Equal(0U,((LocalDungeonCombatOutcome)replay.Outcome!).ExperienceAward);Check.Equal(revision,((LocalDungeonCombatOutcome)replay.Outcome!).Account.Selected!.Revision);
        if(experienceMultiplier==10)
        {
            var ordinaryCombat=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
            var changedRate=await ordinaryCombat.ExecuteAsync(command,Context(),default);
            Check.True(changedRate.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)changedRate.Outcome!).Result);
            Check.Equal(expectedAward,((LocalDungeonCombatOutcome)changedRate.Outcome!).Account.Selected!.Gameplay.Progression.Experience);
        }
        body[^1]^=1;var conflict=await combat.ExecuteAsync(command with {CompleteBody=body.ToImmutableArray()},Context(),default);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)conflict.Outcome!).Result);
        var reopened=new SqliteStateStore(file);await reopened.InitializeLocalEntryAsync(default);
        var durable=await reopened.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);var durableAssets=await reopened.ReadAssetsAsync(durable,default);
        Check.Equal(revision,durable.Selected!.Revision);Check.Equal(expectedAward,durable.Selected.Gameplay.Progression.Experience);
        Check.Equal(0U,durable.Selected.Gameplay.Quests.Active[3145].Remaining[0]);Check.Equal(1,durableAssets.Receipts.Count);
        Check.Equal(assets.Receipts[key].Input,durableAssets.Receipts[key].Input);
    }
}
