using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class ScriptTerminalTransactionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Awakening cinematic terminal SQLite rollback replay and historical town claim",()=>Lifecycle(false));
        yield return("Awakening ACT terminal requires three committed APC deaths before historical town claim",()=>Lifecycle(true));
        yield return("Awakening terminal exact death replay remains valid after same-run quest claim",()=>Lifecycle(false,true));
    }
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('E',64);
        public uint Reward(uint monsterLevel,uint characterLevel,uint type,decimal multiplier)=>throw new InvalidOperationException("Script and APC deaths cannot request EXP");
    }
    private static async Task Lifecycle(bool battle,bool claimInRun=false)
    {
        ushort id=battle?(ushort)6422:(ushort)12301;uint dungeon=battle?100000194U:100000325U;
        uint map=battle?100000355U:100001118U,target=battle?100000442U:100001118U;byte x=battle?(byte)1:(byte)0;
        var quest=LocalQuestCatalog.Parse(id,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]",target+"\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n"+dungeon+" -1\n[/dungeon info]\n")
            with {MinimumLevel=95,MaximumLevel=100,AdvancementChain=4};
        var quests=new LocalGameplayRulesTests.QuestCatalog(quest);
        string file=Path.Combine(Program.Work,"SCRIPT-TERMINAL-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(file);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0x21,156,156,0,100,80),LocalQuestState.Empty,true)};
        using(var write=await store.PrepareCreateAsync(account,"TERMINAL",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var character=account.Selected! with {Level=100};character=LocalQuestsRules.Accept(character,assets,quest,quests);
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,character,assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var dummy=new LocalDungeonMonster(107009972,100,3){Dummy=true};
        ImmutableArray<LocalDungeonMonster> monsters=battle?[dummy,new(25437,95,0){AiScriptIndex=0},
            new(5449,95,0){AiScriptIndex=1},new(10456,95,0){AiScriptIndex=2}]:[dummy];
        var room=new LocalDungeonRoom(x,0,map,monsters){MapAliases=battle?ImmutableHashSet.Create(target):ImmutableHashSet<uint>.Empty};
        var definition=new LocalDungeonDefinition(dungeon,95,0,x,0,room)
            {Rooms=[room],ResourceHash=new('D',64),QuestConnections=ImmutableHashSet.Create(id),DisableDrops=battle,UsesOrdinaryRewards=false};
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,battle?186:185,[dungeon],definition)
            {RunId=Guid.NewGuid(),RewardLevel=100,Room=room,InitializedRooms=ImmutableHashSet.Create((x,(byte)0))};
        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
        var combat=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
        var questOwner=new LocalQuestsExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        LocalDungeonDeathCommand Death(ushort actor,bool terminal)
        {
            ushort owner=terminal&&!battle?ushort.MaxValue:account.Selected!.Id;byte[] body=new byte[terminal?74:88];
            BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
            body[30]=terminal?(byte)0:(byte)1;if(terminal)body[68]=battle?(byte)0:(byte)7;
            return new(actor,owner,body.ToImmutableArray());
        }
        async Task Deny(LocalDungeonDeathCommand report)
        {
            var result=await combat.ExecuteAsync(report,Context(),default);Check.True(result.Prepared is null);
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)result.Outcome!).Result);
        }
        async Task CommitDeath(LocalDungeonDeathCommand report)
        {
            var effect=await combat.ExecuteAsync(report,Context(),default);Check.True(effect.Prepared is not null);
            using(effect.Prepared!)
            {
                var next=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;Check.True(effect.Prepared.Commit() is null);
                account=next.Account;assets=next.Assets!;run=next.Run;
            }
        }
        void Trigger(bool enabled)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=file,Pooling=false}.ToString());db.Open();using var sql=db.CreateCommand();
            sql.CommandText=enabled?"CREATE TRIGGER terminal_failure BEFORE UPDATE OF receipts_json ON local_entry_characters WHEN NEW.receipts_json<>OLD.receipts_json BEGIN SELECT RAISE(ABORT,'terminal failure'); END;":"DROP TRIGGER terminal_failure";
            sql.ExecuteNonQuery();
        }
        var terminalReport=Death(402,true);var invalid=terminalReport.CompleteBody.ToArray();invalid[68]=battle?(byte)7:(byte)0;
        await Deny(terminalReport with {CompleteBody=invalid.ToImmutableArray()});
        if(battle)for(ushort actor=403;actor<=405;actor++)
        {
            await Deny(terminalReport);await CommitDeath(Death(actor,false));Check.True(!run.DungeonCleared);
            Check.Equal(1U,account.Selected!.Gameplay.Quests.Active[id].Remaining[0]);
        }
        int before=assets.Receipts.Count;Trigger(true);await Deny(terminalReport);Trigger(false);
        Check.Equal(before,(await store.ReadAssetsAsync(account,default)).Receipts.Count);Check.True(!run.DungeonCleared);
        Check.Equal(1U,(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Gameplay.Quests.Active[id].Remaining[0]);
        await CommitDeath(terminalReport);Check.True(run.DungeonCleared);Check.True(run.GroundDrops.IsEmpty);
        Check.Equal(0U,account.Selected!.Gameplay.Quests.Active[id].Remaining[0]);Check.Equal(0U,account.Selected.Gameplay.Progression.Experience);
        Check.True(assets.Items.IsEmpty);Check.True(run.MonsterExperienceTotals.All(value=>value==0));
        var committed=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,402);
        Check.True(committed.Drops.IsEmpty);Check.True(committed.QuestDrop is null);
        long revision=assets.Revision;var replay=await combat.ExecuteAsync(terminalReport,Context(),default);
        Check.True(replay.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)replay.Outcome!).Result);
        Check.Equal(revision,((LocalDungeonCombatOutcome)replay.Outcome!).Assets!.Revision);
        if(claimInRun)
        {
            var inRunClaim=await questOwner.ExecuteAsync(new LocalQuestCompleteCommand(id),Context(),default);Check.True(inRunClaim.Prepared is not null);
            using(inRunClaim.Prepared!)
            {
                var next=(LocalGameplayOutcome)inRunClaim.Prepared!.Success.Outcome!;Check.True(inRunClaim.Prepared.Commit() is null);
                account=next.Account;assets=next.Assets!;
            }
            Check.True(!account.Selected!.Gameplay.Quests.Active.ContainsKey(id));
            var afterClaim=await combat.ExecuteAsync(terminalReport,Context(),default);
            Check.True(afterClaim.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)afterClaim.Outcome!).Result);
            Check.Equal(assets.Revision,((LocalDungeonCombatOutcome)afterClaim.Outcome!).Assets!.Revision);return;
        }
        Guid originRun=run.RunId;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        assets=await store.ReadAssetsAsync(account,default);run=LocalDungeonState.Empty;
        Check.Equal(originRun,LocalQuestsRules.RequireCompletedScriptTerminal(account.Selected!,assets,quest,quests,account));
        var missing=assets with {Receipts=assets.Receipts.Remove(assets.Receipts.Values.First(row=>row.Key.StartsWith("dungeon-death:",StringComparison.Ordinal)).Key)};
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedScriptTerminal(account.Selected!,missing,quest,quests,account));
        Trigger(true);var failedClaim=await questOwner.ExecuteAsync(new LocalQuestCompleteCommand(id),Context(),default);Trigger(false);
        Check.True(failedClaim.Prepared is null);Check.True(!((await store.ReadAssetsAsync(account,default)).Receipts.ContainsKey("quest:"+id)));
        var claim=await questOwner.ExecuteAsync(new LocalQuestCompleteCommand(id),Context(),default);Check.True(claim.Prepared is not null);
        using(claim.Prepared!)
        {
            var next=(LocalGameplayOutcome)claim.Prepared!.Success.Outcome!;Check.True(claim.Prepared.Commit() is null);account=next.Account;assets=next.Assets!;
        }
        Check.True(account.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0);
        var frozen=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(assets.Receipts["quest:"+id].Result)!;Check.Equal(originRun,frozen.DungeonRunId);
        var repeated=await questOwner.ExecuteAsync(new LocalQuestCompleteCommand(id),Context(),default);
        Check.True(repeated.Prepared is null);Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)repeated.Outcome!).Result);
        Check.Equal(assets.Revision,((LocalGameplayOutcome)repeated.Outcome!).Assets!.Revision);
    }
}
