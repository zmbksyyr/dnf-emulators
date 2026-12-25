using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class BattlePassCombatProofTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Battle Pass combat proof binds first generated player death and excludes untrusted sources",Proof);
        yield return("Battle Pass combat SQLite death progress rollback replay and reconnect share one transaction",()=>Transaction(false));
        yield return("Battle Pass Chester clear shares rollback replay and reconnect across mission periods",()=>Transaction(true));
        yield return("Battle Pass destination clears distinguish Storm Lane, Wisdom and Chester by committed dungeon",Destinations);
    }
    private sealed class Experience:ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('E',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>25;
    }
    private static async Task Transaction(bool chester)
    {
        var f=await QuestCinematicTests.Fixture.Create(chester?"battlepass-chester":"battlepass-combat-progress");
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(1,new(1,3,200,1,"monster",-1))
            .SetItem(2,new(2,3,200,2,"boss",-1)).SetItem(3,new(3,3,200,5,"without revival",-1))};
        if(chester)definition=definition with
        {
            DailyMissionRows=[ImmutableArray.Create(1,2,3,4,5,15)],
            WeeklyMissionRows=[ImmutableArray.Create(23,24,25,26,27,35)],
            Missions=definition.Missions.SetItem(15,new(15,1,200,52,"Chester daily",-1))
                .SetItem(35,new(35,15,4500,52,"Chester weekly",-1))
                .SetItem(67,new(67,80,2000,52,"Chester season",-1))
        };
        f.Store.BindBattlePassDefinition(definition,()=>now);
        var refresh=LocalBattlePassMissionRules.PlanRefresh(f.Account,f.Assets,definition,now);
        using(var write=await f.Store.PrepareBattlePassMissionAsync(f.Account,f.Assets,refresh,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,100,[new(200,20,3)]);
        var dungeon=new LocalDungeonDefinition(chester?100000176u:10u,1,0,0,0,room){ResourceHash=new('A',64)};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,chester?184:0,[],dungeon)
            {RunId=Guid.NewGuid(),RewardLevel=22,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        ushort actor=LocalDungeonNavigation.ActorBase(run);
        var raw=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(raw,actor);BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4),f.Account.Selected.Id);
        var command=new LocalDungeonDeathCommand(actor,f.Account.Selected.Id,raw.ToImmutableArray());
        CommandContext Context()=>new(f.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets).Add(typeof(LocalDungeonState),run)));
        var combat=new LocalDungeonCombatExecutor(f.Store,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
        var before=f.Assets;string facts=f.Facts();var initialPass=f.Account.Premium.BattlePass;
        f.Sql("CREATE TRIGGER fail_combat_mission BEFORE UPDATE ON local_account_battle_pass BEGIN SELECT RAISE(ABORT,'combat progress rollback'); END");
        var failed=await combat.ExecuteAsync(command,Context(),default);
        Check.True(failed.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)failed.Outcome!).Result);
        Check.Equal(facts,f.Facts());Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        Check.Equal(initialPass,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.BattlePass);
        Check.True(run.DeadActors.IsEmpty);Check.True(!run.DungeonCleared);
        f.Sql("DROP TRIGGER fail_combat_mission");
        var discarded=await combat.ExecuteAsync(command,Context(),default);Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();
        Check.Equal(facts,f.Facts());Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        var effect=await combat.ExecuteAsync(command,Context(),default);Check.True(effect.Prepared is not null);
        using(effect.Prepared!)
        {
            var accepted=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;
            Check.True(effect.Prepared.Commit() is null);f.Account=accepted.Account;f.Assets=accepted.Assets!;run=accepted.Run;
            Check.Equal(25U,accepted.ExperienceAward);
        }
        Check.True(run.DungeonCleared);Check.True(run.DeadActors.Contains(actor));
        foreach(int id in new[]{1,2,3})Check.Equal(1,f.Account.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==id).Progress);
        if(chester)
        {
            var missions=f.Account.Premium.BattlePass.MissionState;
            Check.Equal(1,missions.Daily.Single(r=>r.Id==15).Progress);
            Check.Equal(1,missions.Weekly.Single(r=>r.Id==35).Progress);
            Check.Equal(1,missions.Season.Single(r=>r.Id==67).Progress);
        }
        string key=LocalDungeonCombatRules.DeathKey(run,room,actor);Check.Equal(f.Assets.Revision,f.Assets.Receipts[key].Revision);
        Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,run,room,actor).DungeonCleared);
        var saved=f.Account.Premium.BattlePass;long revision=f.Assets.Revision;ulong experience=f.Account.Selected!.Gameplay.Progression.Experience;
        var replay=await combat.ExecuteAsync(command,Context(),default);Check.True(replay.Prepared is null);
        Check.Equal(revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
        await f.Reconnect(Guid.NewGuid());Check.Equal(saved,f.Account.Premium.BattlePass);
        Check.Equal(experience,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(1,f.Assets.Receipts.Count(row=>row.Key==key));
    }
    private static Task Destinations()
    {
        var owner=Guid.NewGuid();
        var c=new LocalCharacter(1,0,"destinations",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[c],c);
        ImmutableArray<LocalBattlePassMissionEvent> Clear(uint id,int gate,bool revived=false,bool last=true)
        {
            var before=new LocalAssetsSnapshot(owner,1,1,1,[]);
            // 裂缝注视者的真领主在 PVF 里是 [normal]，通关和领主击杀都按它算。
            var room=new LocalDungeonRoom(0,0,100000176,[id==LocalWisdomRules.Watcher?new(109013264,100,0):new(200,100,3)]);
            var def=new LocalDungeonDefinition(id,1,0,(byte)(last?0:1),0,room){ResourceHash=new('A',64)};
            var run=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Ready,gate,[],def)
            {
                RunId=Guid.NewGuid(),RewardLevel=100,RequestedDungeon=100000003,
                InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))
            };
            if(revived)
            {
                string key=$"revive:{run.RunId:N}:1";
                before=before with {Receipts=before.Receipts.Add(key,new(key,"existing","coin:-1;hp/mp:maximum",1))};
            }
            ushort actor=LocalDungeonNavigation.ActorBase(run);
            var raw=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(raw,actor);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4),c.Id);
            var command=new LocalDungeonDeathCommand(actor,c.Id,raw.ToImmutableArray());
            var nextRun=run with {DeadActors=run.DeadActors.Add(actor),ClearedRooms=run.ClearedRooms.Add((0,0)),DungeonCleared=last};
            var death=LocalDungeonCombatRules.DeathKey(run,room,actor);
            var input=LocalDungeonCombatRules.Input(account,run,room,actor,room.Monsters[0],command,new string('B',64),0);
            var result=JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(actor,0,true,last,[room.MapId],
                nextRun.ClearElapsedMilliseconds,[0,0,0,0]));
            var next=before with {Receipts=before.Receipts.Add(death,new(death,input,result))};
            return new LocalBattlePassCombatProof(run,nextRun,room,actor).Events(account,before,next);
        }
        foreach(uint id in LocalStormLaneRules.AllIds)
            Check.True(Clear(id,182).SequenceEqual([new(1),new(2),new(5),new(8,Parameter:93)]));
        foreach(uint id in new uint[]{100000151,100002511,100002512})
            Check.True(Clear(id,182,true).SequenceEqual([new(1),new(2),new(8,Parameter:95)]));
        for(uint id=100000176;id<=100000181;id++)
            Check.True(Clear(id,184).SequenceEqual([new(1),new(2),new(5),new(52)]));
        foreach(uint id in new uint[]{100000004,100000175,100000182,100000197,100000212})
            Check.True(Clear(id,182).All(e=>e.EventType is not (8 or 52)));
        Check.True(Clear(100000003,183).All(e=>e.EventType!=8));
        Check.True(Clear(100000176,184,last:false).SequenceEqual([new(1),new(2)]));
        return Task.CompletedTask;
    }
    private static Task Proof()
    {
        var owner=Guid.NewGuid();var c=new LocalCharacter(1,0,"battlepass-combat",0,20,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
        {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[c],c);
        var before=new LocalAssetsSnapshot(owner,1,1,0,[]);
        var room=new LocalDungeonRoom(0,0,100,[new(200,20,3)]);
        var definition=new LocalDungeonDefinition(10,1,0,0,0,room){ResourceHash=new string('A',64)};
        var run=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Ready,0,[],definition)
        {RunId=Guid.NewGuid(),RewardLevel=20,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        ushort actor=LocalDungeonNavigation.ActorBase(run);
        var nextRun=run with {DeadActors=run.DeadActors.Add(actor),ClearedRooms=run.ClearedRooms.Add((0,0)),DungeonCleared=true,ClearElapsedMilliseconds=500};
        var raw=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(raw,actor);BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4),c.Id);
        var command=new LocalDungeonDeathCommand(actor,c.Id,raw.ToImmutableArray());
        string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
        string input=LocalDungeonCombatRules.Input(account,run,room,actor,room.Monsters[0],command,new string('B',64),0);
        string result=JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(actor,0,true,true,[100],500,[0,0,0,0]));
        var receipt=new LocalRewardReceipt(key,input,result);
        var next=before with {Receipts=before.Receipts.Add(key,receipt)};
        var proof=new LocalBattlePassCombatProof(run,nextRun,room,actor);
        Check.True(proof.Events(account,before,next).SequenceEqual(new[]{new LocalBattlePassMissionEvent(1),new LocalBattlePassMissionEvent(2),new LocalBattlePassMissionEvent(5)}));
        var materialized=next with {Revision=1,Receipts=next.Receipts.SetItem(key,receipt with {Revision=1})};
        proof.ValidateMaterialized(account,before,materialized);
        Check.Throws<InvalidDataException>(()=>proof.ValidateMaterialized(account,before,next));
        string revived=$"revive:{run.RunId:N}:1";
        var afterRevive=before with {Receipts=before.Receipts.Add(revived,new(revived,"existing","coin:-1;hp/mp:maximum",1))};
        Check.True(proof.Events(account,afterRevive,next with {Receipts=next.Receipts.Add(revived,afterRevive.Receipts[revived])})
            .SequenceEqual(new[]{new LocalBattlePassMissionEvent(1),new LocalBattlePassMissionEvent(2)}));
        Check.Throws<InvalidDataException>(()=>proof.Events(account,materialized,next));
        Check.Throws<InvalidDataException>(()=>(proof with {BeforeRun=run with {DeadActors=run.DeadActors.Add(actor)}}).Events(account,before,next));
        Check.Throws<InvalidDataException>(()=>(proof with {Actor=(ushort)(actor+1)}).Events(account,before,next));
        Check.Throws<InvalidDataException>(()=>(proof with {BeforeRun=run with {RunId=Guid.NewGuid()}}).Events(account,before,next));
        var parsed=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(input)!;
        void Reject(LocalDungeonDeathReceiptInput changed)
        {
            var altered=next with {Receipts=next.Receipts.SetItem(key,receipt with {Input=JsonSerializer.Serialize(changed)})};
            Check.Throws<InvalidDataException>(()=>proof.Events(account,before,altered));
        }
        Reject(parsed with {Source=LocalDungeonCombatRules.GmSource,Version=LocalDungeonCombatRules.GmVersion,Class=0,Opcode=0});
        Reject(parsed with {Version=LocalDungeonCombatRules.BossCleanupVersion,CleanupBossActor=(ushort)(actor+1)});
        Reject(parsed with {Version=LocalDungeonCombatRules.UnattributedVersion});
        Reject(parsed with {Version=LocalDungeonCombatRules.CompanionVersion,CompanionActor=(ushort)(actor+1)});
        Reject(parsed with {Dummy=true});Reject(parsed with {AiScriptIndex=1});Reject(parsed with {Code=999});
        var notCleared=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(result)! with {DungeonCleared=false};
        Check.Throws<InvalidDataException>(()=>proof.Events(account,before,next with {Receipts=next.Receipts.SetItem(key,receipt with {Result=JsonSerializer.Serialize(notCleared)})}));
        Check.True(proof.Events(account,before,next).All(fact=>fact.EventType is not (0 or 6)));
        var ordinaryRoom=room with {Monsters=[new(201,20,0)]};
        var clearedRun=run with {Definition=definition with {Start=ordinaryRoom},Room=ordinaryRoom,DungeonCleared=true,
            ClearedRooms=run.ClearedRooms.Add((0,0)),ClearElapsedMilliseconds=500};
        var ordinaryInput=LocalDungeonCombatRules.Input(account,clearedRun,ordinaryRoom,actor,ordinaryRoom.Monsters[0],command,new string('B',64),0);
        var ordinaryResult=JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(actor,0,false,false,[100],500,[0,0,0,0]));
        var ordinaryNext=next with {Receipts=next.Receipts.SetItem(key,new(key,ordinaryInput,ordinaryResult))};
        var postClearProof=new LocalBattlePassCombatProof(clearedRun,clearedRun with {DeadActors=clearedRun.DeadActors.Add(actor)},ordinaryRoom,actor);
        Check.True(postClearProof.Events(account,before,ordinaryNext).SequenceEqual(new[]{new LocalBattlePassMissionEvent(1)}));
        return Task.CompletedTask;
    }
}
