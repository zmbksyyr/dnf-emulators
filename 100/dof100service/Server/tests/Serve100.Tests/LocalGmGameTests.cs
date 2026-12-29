using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// GM authorization and audit use independent synthetic resources and isolated real SQLite only.
internal static class LocalGmGameTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM strict text grammar default-disabled account policy scene and durable owner fences",Authorization);
        yield return("GM item grant uses shared capacity carrying UID audit exact replay and SQLite rollback",Items);
        yield return("GM quest acceptance recursively clears only required prerequisites without rewards and preserves unrelated tasks",Quests);
        yield return("GM quest ready survives reload and grants normal rewards only once on player hand-in",QuestReady);
        yield return("GM room kill preserves normal death EXP drop task receipts and rejects stale actor plans",Kill);
        yield return("GM unknown COMMIT retires session and cold read recovers one committed grant",UnknownCommit);
        foreach(var test in LocalGmCeraTests.Cases())yield return test;
        foreach(var test in LocalGmApcTests.Cases())yield return test;
        foreach(var test in LocalGmAcquisitionTests.Cases())yield return test;
        foreach(var test in LocalGmProgressionTests.Cases())yield return test;
        foreach(var test in LocalGmWalletDecreaseTests.Cases())yield return test;
        foreach(var test in GmWebServiceTests.Cases())yield return test;
        foreach(var test in LocalGmQuestUncompleteTests.Cases())yield return test;
        foreach(var test in LocalGmMailAttributeTests.Cases())yield return test;
    }
    private static readonly string Hash=new('A',64);
    private static LocalItemTemplate Stack=>new(110,LocalItemKind.Stackable,65,120,ushort.MaxValue,5,0,1,1,Hash);
    private static LocalItemTemplate Weapon=>new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,Hash);
    private static LocalGmCommand Intent(string text)=>new(text,Guid.NewGuid().ToString("N"));
    private sealed class Carry : ILocalAssetCarryPolicy
    {public long GoldCarryLimit(byte level)=>10000;public long ItemWeight(uint template)=>10;}
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>25;}
    internal sealed class Drops : ILocalDungeonDropCatalog
    {public int Rolls;public string Hash=>new('D',64);public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster){Rolls++;return [new(7)];}}
    internal sealed class Fixture
    {
        public required string Path;public required SqliteStateStore Store;public required LocalAccountSnapshot Account;
        public required LocalAssetsSnapshot Assets;public LocalDungeonState? Run;
        public CommandContext Context=>new(Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets)
            .Add(typeof(LocalDungeonState),Run??LocalDungeonState.Empty)));
        public LocalGmExecutor Executor(ILocalQuestCatalog? quests=null,LocalGmPolicy? policy=null,ILocalAssetsStore? store=null,Drops? drops=null,
            Func<uint,LocalGiftSpecialProduct?>? specialItems=null,Func<uint,LocalGmApcDefinition?>? apcs=null,
            ILocalProgressionCatalog? progression=null,ILocalSkillCatalog? skills=null)
        {
            quests??=new LocalGameplayRulesTests.QuestCatalog();store??=Store;
            var combat=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),false,drops);
            return new(store,quests,id=>id==110?Stack:id==120?Weapon:null,policy??new LocalGmPolicy(["local"]),combat,specialItems,apcs,apcs is not null,
                progression:progression??new LocalGameplayRulesTests.ProgressionCatalog(),skills:skills??new LocalGameplayRulesTests.SkillsCatalog());
        }
        public CommandEffect Apply(CommandEffect effect)
        {
            using var prepared=effect.Prepared;var actual=prepared is null?effect:prepared.Commit()??prepared.Success;
            foreach(var state in actual.Outcome!.StateChanges)
                switch(state){case LocalAccountSnapshot account:Account=account;break;case LocalAssetsSnapshot assets:Assets=assets;break;case LocalDungeonState run:Run=run;break;}
            return actual;
        }
        public async Task<LocalGmOutcome> Gm(LocalGmCommand command,ILocalQuestCatalog? quests=null)
            =>(LocalGmOutcome)Apply(await Executor(quests).ExecuteAsync(command,Context,default)).Outcome!;
        public async Task Save(LocalCharacter character,LocalAssetsSnapshot assets)
        {using var write=await Store.PrepareGameplayChangeAsync(Account,Assets,character,assets,default);write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;}
        public async Task ColdUnchanged(LocalAssetsSnapshot assets)
        {var cold=await new SqliteStateStore(Path).ReadAssetsAsync(Account,default);Check.Equal(assets.Revision,cold.Revision);Check.True(LocalItemRules.SameAssets(assets,cold));}
    }
    internal static async Task<Fixture> New(string name,Guid? owner=null,ILocalAssetCarryPolicy? carry=null,long weight=1000)
    {
        string path=System.IO.Path.Combine(Program.Work,"gm-"+name+"-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path,carry);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(owner??Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        template=template with {Stats=new(template.Stats.Values.SetItem("inventory_limit",weight)),
            Gameplay=new([new(12,1,0)],new(0,13,0,0,144,156,20261014,100,80),LocalQuestState.Empty,true)};
        using(var write=await store.PrepareCreateAsync(account,"GmTest",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){write.Commit();account=write.Proposed;}
        return new(){Path=path,Store=store,Account=account,Assets=await store.ReadAssetsAsync(account,default)};
    }
    private static void Sql(string path,string text)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());
        db.Open();using var command=db.CreateCommand();command.CommandText=text;command.ExecuteNonQuery();
    }
    private static async Task Authorization()
    {
        foreach(string text in new[]{"//item 110","//item 110 7","//quest 1","//questclear2 29999","//kill"})
            Check.True(LocalGmParser.TryParse(text,out _,out _));
        foreach(string text in new[]{"//item","//item -1","//item +110","//item 0","//item 4294967295","//item 110 0","//item 110 1 extra",
            "//quest 30000","//quest 1 2","//questclear2 65535","//kill 1","//ITEM 110","//item 110\n//kill","//item 110\t1","/item 110"})
            Check.True(!LocalGmParser.TryParse(text,out _,out _),text);
        string[] names=["local"];var frozen=new LocalGmPolicy(names);names[0]="other";Check.True(frozen.CanUse("local"));Check.True(!frozen.CanUse("LOCAL"));
        var f=await New("authorization");var before=f.Assets;var command=Intent("//item 110");
        var disabled=await f.Executor(policy:new LocalGmPolicy([])).ExecuteAsync(command,f.Context,default);
        Check.Equal(LocalGmStatus.Forbidden,((LocalGmOutcome)disabled.Outcome!).Result);Check.True(disabled.Prepared is null);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(new("//item 110","sequence:1"))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//item 999"))).Result);
        var original=f.Account;f.Account=original with {Phase=LocalEntryPhase.CharacterList};Check.Equal(LocalGmStatus.Rejected,(await f.Gm(command)).Result);f.Account=original;
        // 角色已载入即可发放，不要求先到达城镇。
        var loading=await New("authorization-loading");
        using(var write=await loading.Store.PrepareSaveAsync(loading.Account,loading.Account with {Phase=LocalEntryPhase.TownLoading},false,default)){write.Commit();loading.Account=write.Proposed;}
        Check.Equal(LocalGmStatus.Granted,(await loading.Gm(Intent("//item 110"))).Result);Check.Equal(1u,loading.Assets.Items.Single().Count);
        var context=f.Context with {SessionId=Guid.NewGuid()};
        Check.Equal(LocalGmStatus.LeaseLost,((LocalGmOutcome)(await f.Executor().ExecuteAsync(command,context,default)).Outcome!).Result);
        await f.ColdUnchanged(before);
        var stale=f.Context;await f.Save(f.Account.Selected!,f.Assets with {Gold=1});
        Check.Equal(LocalGmStatus.LeaseLost,((LocalGmOutcome)(await f.Executor().ExecuteAsync(command,stale,default)).Outcome!).Result);
        using(var takeover=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))takeover.Commit();
        Check.Equal(LocalGmStatus.LeaseLost,(await f.Gm(command)).Result);
    }
    private static async Task Items()
    {
        var f=await New("items");var command=Intent("//item 110 7");var grant=await f.Gm(command);
        Check.Equal(LocalGmStatus.Granted,grant.Result);Check.Equal(2,grant.Grants.Length);Check.True(grant.Grants.All(g=>g.InstanceId!=Guid.Empty));
        Check.True(f.Assets.Items.Select(i=>i.Count).SequenceEqual(new uint[]{5,2}));var uid=f.Assets.Items[1].InstanceId;
        var receipt=f.Assets.Receipts.Values.Single();var audit=JsonSerializer.Deserialize<LocalGmAuditInput>(receipt.Input)!;
        Check.Equal("GameMaster",audit.Source);Check.Equal("AuthorizedLocalGm/v1",audit.Version);Check.Equal(command.Text,audit.Text);
        Check.Equal(7u,audit.Grant!.Count);Check.True(receipt.Grants.SequenceEqual(grant.Grants));
        var before=f.Assets;Check.Equal(LocalGmStatus.Replay,(await f.Gm(command)).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(command with {Text="//item 110 8"})).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Granted,(await f.Gm(Intent("//item 110"))).Result);Check.Equal(uid,f.Assets.Items[1].InstanceId);Check.Equal(3u,f.Assets.Items[1].Count);
        var weapon=await f.Gm(Intent("//item 120"));Check.Equal(LocalGmStatus.Granted,weapon.Result);
        var asset=f.Assets.Weapons.Single();Check.True(asset.Weapon.InstanceId!=Guid.Empty);Check.Equal((ushort)45,asset.Weapon.Durability);Check.Equal(119,asset.Raw119.Length);
        Sql(f.Path,"CREATE TRIGGER gm_fail BEFORE INSERT ON local_receipt_entries BEGIN SELECT RAISE(ABORT,'GM rollback'); END;");
        before=f.Assets;var failed=await f.Gm(Intent("//item 110"));Check.Equal(LocalGmStatus.PersistenceFailure,failed.Result);Check.True(!failed.Apply);await f.ColdUnchanged(before);
        Sql(f.Path,"DROP TRIGGER gm_fail");
        var plan=await f.Executor().ExecuteAsync(Intent("//item 110"),f.Context,default);Check.True(plan.Prepared is not null);plan.Prepared!.Dispose();await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//item 110 4294967295"))).Result);await f.ColdUnchanged(before);
        var full=await New("full");await full.Save(full.Account.Selected!,LocalAssetMutations.PlanGrant(full.Account,full.Assets,new LocalAssetGrant(Weapon,32,new(77,45))));
        before=full.Assets;Check.Equal(LocalGmStatus.Rejected,(await full.Gm(Intent("//item 120"))).Result);await full.ColdUnchanged(before);
        var heavy=await New("weight",carry:new Carry(),weight:15);Check.Equal(LocalGmStatus.Rejected,(await heavy.Gm(Intent("//item 110 2"))).Result);await heavy.ColdUnchanged(heavy.Assets);
    }
    private static async Task QuestReady()
    {
        var f=await New("quest-ready");
        var q=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","seeking")
            .Replace("100\n[/int data]","110 2\n[/int data]")) with {GoldRequirement=50,GoldAward=20,Rewards=[new(110,3)]};
        var catalog=new LocalGameplayRulesTests.QuestCatalog(q){Award=1};
        var target=new LocalGmSelection(f.Account.OwnerGuid,f.Account.Account,f.Account.Selected!.Id,f.Account.Epoch,null);
        var gm=f.Executor(catalog,policy:new LocalGmPolicy([]));
        var player=new LocalQuestsExecutor(f.Store,catalog,new LocalGameplayRulesTests.ProgressionCatalog(),
            id=>id==110?Stack:null,new FoundationExecutor());
        async Task<LocalGmStatus> Ready(Guid op)=>
            ((LocalGmOutcome)f.Apply(await gm.ExecuteAsync(new LocalGmWebCommand(new LocalGmQuestBatchCommand(target.Account,target.Character,
                LocalGmWebQuestAction.Ready,[q.Id],op)),f.Context,default)).Outcome!).Result;
        async Task<LocalGameplayOutcome> Play(SessionCommand command)=>
            (LocalGameplayOutcome)f.Apply(await player.ExecuteAsync(command,f.Context,default)).Outcome!;
        Check.Equal(LocalGmStatus.Rejected,await Ready(Guid.NewGuid()));
        Check.Equal(LocalGameplayStatus.Accepted,(await Play(new LocalQuestAcceptCommand(q.Id))).Result);
        Check.Equal(LocalGameplayStatus.Rejected,(await Play(new LocalQuestCompleteCommand(q.Id))).Result);
        var before=f.Assets;var progress=f.Account.Selected!.Gameplay.Progression;
        Guid operation=Guid.NewGuid();
        Check.Equal(LocalGmStatus.Granted,await Ready(operation));
        Check.Equal(LocalGmStatus.Replay,await Ready(operation));
        Check.Equal(LocalGmStatus.Unchanged,await Ready(Guid.NewGuid()));
        f.Account=await new SqliteStateStore(f.Path).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var saved=f.Account.Selected!;
        Check.True(saved.Gameplay.Quests.Active[q.Id].GmReady&&!saved.Gameplay.Quests.Cleared.ContainsKey(q.Id));
        Check.Equal(0u,LocalQuestsRules.Remaining(saved,f.Assets,q,catalog));
        Check.Equal(progress,saved.Gameplay.Progression);Check.Equal(before.Gold,f.Assets.Gold);
        Check.True(f.Assets.Items.IsEmpty&&!f.Assets.Receipts.ContainsKey("quest:100"));
        Check.Equal(LocalGameplayStatus.Progressed,(await Play(new LocalQuestTriggerCommand(q.Id,0,0))).Result);
        var claimed=await Play(new LocalQuestCompleteCommand(q.Id));
        Check.True(claimed.Result==LocalGameplayStatus.Completed,claimed.Reason??claimed.Status);
        Check.Equal(before.Gold+20,f.Assets.Gold);Check.Equal(3u,f.Assets.Items.Single().Count);
        Check.True(f.Account.Selected!.Gameplay.Progression.Experience>progress.Experience);
        Check.True(!f.Account.Selected.Gameplay.Quests.Active.ContainsKey(q.Id)&&f.Account.Selected.Gameplay.Quests.Cleared[q.Id]==1);
        var after=f.Assets;
        Check.Equal(LocalGameplayStatus.Completed,(await Play(new LocalQuestCompleteCommand(q.Id))).Result);
        Check.Equal(LocalGmStatus.Rejected,await Ready(Guid.NewGuid()));
        await f.ColdUnchanged(after);
    }
    private static async Task Quests()
    {
        var f=await New("quests");
        var first=LocalQuestCatalog.Parse(98,LocalGameplayRulesTests.MeetNpc) with
            {GoldAward=500,Materials=[new(110,2)],Rewards=[new(110,3)]};
        var prerequisite=first with {Id=99,Required=[[98]]};
        var q=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc) with
            {MinimumLevel=50,Required=[[99]],AwakeningAward=new(0,0),Materials=[new(110,2)],Rewards=[new(110,3)]};
        var foreign=first with {Id=101,Job=1};
        var alternative=first with {Id=102,Required=[[105],[99]]};
        var blocked=first with {Id=106,Required=[[105,101],[999]]};
        var catalog=new LocalGameplayRulesTests.QuestCatalog(first,prerequisite,q,foreign,alternative,first with {Id=105},blocked);
        var original=f.Account.Selected!;var before=f.Assets;var accept=Intent("//quest 100");
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//quest 106"),catalog)).Result);
        Check.Equal(original,f.Account.Selected!);await f.ColdUnchanged(before);
        Sql(f.Path,"CREATE TRIGGER gm_accept_fail BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'GM prerequisite rollback'); END;");
        Check.Equal(LocalGmStatus.PersistenceFailure,(await f.Gm(accept,catalog)).Result);
        Check.Equal(original,f.Account.Selected!);await f.ColdUnchanged(before);
        Sql(f.Path,"DROP TRIGGER gm_accept_fail");
        var unchanged=await new SqliteStateStore(f.Path).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(unchanged.Selected!.Gameplay.Quests is {Active.IsEmpty:true,Cleared.IsEmpty:true});
        Check.True(original.Level<q.MinimumLevel);
        Check.Equal(LocalGmStatus.QuestAccepted,(await f.Gm(accept,catalog)).Result);
        var state=f.Account.Selected!.Gameplay.Quests;
        Check.Equal((byte)1,state.Cleared[98]);Check.Equal((byte)1,state.Cleared[99]);
        Check.Equal((ushort)100,state.Active.Keys.Single());Check.Equal(1u,state.Active[100].Remaining.Single());
        Check.True(!state.Cleared.ContainsKey(100)&&!f.Assets.Receipts.ContainsKey("quest:98")&&!f.Assets.Receipts.ContainsKey("quest:99"));
        Check.Equal(before.Gold,f.Assets.Gold);Check.True(f.Assets.Items.IsEmpty);
        Check.Equal(original.Gameplay.Progression,f.Account.Selected.Gameplay.Progression);
        before=f.Assets;Check.Equal(LocalGmStatus.Replay,(await f.Gm(accept,catalog)).Result);
        Check.Equal(LocalGmStatus.Unchanged,(await f.Gm(Intent("//quest 100"),catalog)).Result);
        await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//quest 101"),catalog)).Result);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//quest 999"),catalog)).Result);
        Check.Equal(LocalGmStatus.QuestAccepted,(await f.Gm(Intent("//quest 102"),catalog)).Result);
        Check.True(!f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(105));
        await f.Gm(Intent("//item 110 2"));var held=f.Assets.Items.Single();
        Sql(f.Path,"CREATE TRIGGER gm_quest_fail BEFORE UPDATE OF gameplay_json ON local_entry_characters WHEN NEW.gameplay_json<>OLD.gameplay_json BEGIN SELECT RAISE(ABORT,'GM quest rollback'); END;");
        before=f.Assets;Check.Equal(LocalGmStatus.PersistenceFailure,(await f.Gm(Intent("//questclear2 100"),catalog)).Result);await f.ColdUnchanged(before);
        Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(100));Sql(f.Path,"DROP TRIGGER gm_quest_fail");
        Check.Equal(LocalGmStatus.QuestCleared,(await f.Gm(Intent("//questclear2 100"),catalog)).Result);
        var character=f.Account.Selected!;Check.Equal((byte)1,character.Gameplay.Quests.Cleared[100]);Check.True(!character.Gameplay.Quests.Active.ContainsKey(100));
        Check.True(character.Gameplay.Quests.Active.ContainsKey(102));Check.Equal(original.Gameplay.Progression,character.Gameplay.Progression);
        Check.Equal(original.Level,character.Level);Check.True(character.Gameplay.Skills.SequenceEqual(original.Gameplay.Skills));Check.True(LocalItemRules.Same(held,f.Assets.Items.Single()));
        Check.True(!f.Assets.Receipts.ContainsKey("quest:100"));before=f.Assets;
        Check.Equal(LocalGmStatus.Unchanged,(await f.Gm(Intent("//questclear2 100"),catalog)).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//quest 100"),catalog)).Result);
        var cold=await new SqliteStateStore(f.Path).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);Check.Equal((byte)1,cold.Selected!.Gameplay.Quests.Cleared[100]);
        var unsupported=q with {Id=103,Kind=LocalQuestKind.Unsupported,UnsupportedReason="unsupported synthetic objective"};
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//quest 103"),new LocalGameplayRulesTests.QuestCatalog(unsupported))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await f.Gm(Intent("//questclear2 103"),new LocalGameplayRulesTests.QuestCatalog(unsupported))).Result);
        var full=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with {Active=Enumerable.Range(1000,20).ToImmutableDictionary(i=>(ushort)i,_=>new LocalActiveQuest(Hash,[1],ImmutableHashSet<string>.Empty))}}};
        Check.Throws<InvalidDataException>(()=>LocalGmQuestRules.Accept(full,q with {Id=104},catalog));
    }
    private static async Task Kill()
    {
        var f=await New("kill");var quest=LocalQuestCatalog.Parse(200,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map").Replace("100\n[/int data]","76126\n[/int data]"));
        var catalog=new LocalGameplayRulesTests.QuestCatalog(quest);await f.Gm(Intent("//quest 200"),catalog);
        Check.Equal(LocalGmStatus.Rejected,((LocalGmOutcome)(await f.Executor(catalog).ExecuteAsync(new LocalGmKillPlanCommand(),f.Context,default)).Outcome!).Result);
        var room=new LocalDungeonRoom(0,0,76126,[new(1,5,3),new(2,3,0,false)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=Hash};
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3u],definition)
            {RunId=Guid.NewGuid(),RewardLevel=1,Room=room,StartedAtTimestamp=Stopwatch.GetTimestamp(),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var drops=new Drops();var executor=f.Executor(catalog,drops:drops);
        // 发放不要求回城；同一任务已接取时不重复写入。
        Check.Equal(LocalGmStatus.Granted,(await f.Gm(Intent("//item 110"))).Result);Check.Equal(1u,f.Assets.Items.Single().Count);
        var held=f.Assets;Check.Equal(LocalGmStatus.Unchanged,(await f.Gm(Intent("//quest 200"),catalog)).Result);await f.ColdUnchanged(held);
        var plan=(LocalGmOutcome)(await executor.ExecuteAsync(new LocalGmKillPlanCommand(),f.Context,default)).Outcome!;
        Check.Equal(LocalGmStatus.KillPlanned,plan.Result);Check.True(plan.KillActors.SequenceEqual(new ushort[]{403,402}));var before=f.Assets;
        Check.Equal(LocalGmStatus.Rejected,((LocalGmOutcome)(await executor.ExecuteAsync(new LocalGmKillActorCommand(Guid.NewGuid(),402),f.Context,default)).Outcome!).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Rejected,((LocalGmOutcome)(await executor.ExecuteAsync(new LocalGmKillActorCommand(plan.KillRunId,999),f.Context,default)).Outcome!).Result);await f.ColdUnchanged(before);
        Sql(f.Path,"CREATE TRIGGER gm_kill_fail BEFORE INSERT ON local_receipt_entries BEGIN SELECT RAISE(ABORT,'GM death rollback'); END;");
        var failure=await executor.ExecuteAsync(new LocalGmKillActorCommand(plan.KillRunId,403),f.Context,default);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)failure.Outcome!).Result);Check.True(failure.Prepared is null);await f.ColdUnchanged(before);Check.True(f.Run.DeadActors.IsEmpty);
        Sql(f.Path,"DROP TRIGGER gm_kill_fail");
        foreach(ushort actor in plan.KillActors)
        {
            var effect=await executor.ExecuteAsync(new LocalGmKillActorCommand(plan.KillRunId,actor),f.Context,default);Check.True(effect.Prepared is not null);
            var accepted=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;Check.Equal(LocalDungeonCombatStatus.Accepted,accepted.Result);Check.Equal(25u,accepted.ExperienceAward);
            Check.Equal("AuthorizedLocalGmKill/v1",accepted.ProvenanceVersion);Check.Equal(1,accepted.Drops.Length);
        }
        Check.True(f.Run.DungeonCleared);Check.True(f.Run.DeadActors.SetEquals(new ushort[]{402,403}));Check.Equal(2,f.Run.GroundDrops.Count);
        Check.Equal(50u,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(0u,f.Account.Selected.Gameplay.Quests.Active[200].Remaining.Single());
        Check.Equal(3,drops.Rolls); // One rolled plan was proved rolled back; only the two later deaths committed.
        foreach(ushort actor in plan.KillActors)
        {
            var receipt=f.Assets.Receipts[LocalDungeonCombatRules.DeathKey(f.Run,room,actor)];var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
            Check.Equal("GameMaster",input.Source);Check.Equal((byte)0,input.Class);Check.Equal((ushort)0,input.Opcode);
            Check.Equal(25u,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,actor).ExperienceAward);
        }
        var native=new LocalDungeonCombatExecutor(f.Store,catalog,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true,drops);
        byte[] nativeBody=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(nativeBody,402);
        BinaryPrimitives.WriteUInt16LittleEndian(nativeBody.AsSpan(4),f.Account.Selected!.Id);nativeBody[30]=1;nativeBody[^1]=0xA5;
        var nativeDeath=new LocalDungeonDeathCommand(402,f.Account.Selected.Id,nativeBody.ToImmutableArray());before=f.Assets;
        Sql(f.Path,"CREATE TRIGGER gm_native_no_write BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'native replay must not write'); END;");
        foreach(byte tail in new byte[]{0xA5,0x7E})
        {
            nativeBody[^1]=tail;var replay=await native.ExecuteAsync(nativeDeath with {CompleteBody=nativeBody.ToImmutableArray()},f.Context,default);
            var outcome=(LocalDungeonCombatOutcome)replay.Outcome!;Check.Equal(LocalDungeonCombatStatus.Replay,outcome.Result);
            Check.Equal("NativeClientAfterGm",outcome.Reason!);Check.Equal("AuthorizedLocalGmKill/v1",outcome.ProvenanceVersion);
            Check.Equal(0u,outcome.ExperienceAward);Check.True(outcome.Drops.IsEmpty&&outcome.StateChanges.IsEmpty&&replay.Prepared is null);
            Check.True(ReferenceEquals(f.Run,outcome.Run));await f.ColdUnchanged(before);Check.Equal(3,drops.Rolls);
        }
        foreach(var bad in new[]{nativeDeath with {ReportedOwnerKey=0},nativeDeath with {ReportedOwnerKey=checked((ushort)(f.Account.Selected.Id+1))},
            nativeDeath with {CompleteBody=nativeDeath.CompleteBody.RemoveAt(0)}})
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await native.ExecuteAsync(bad,f.Context,default)).Outcome!).Result);
        byte[] wrongPlayer=(byte[])nativeBody.Clone();ushort otherPlayer=checked((ushort)(f.Account.Selected.Id+1));
        BinaryPrimitives.WriteUInt16LittleEndian(wrongPlayer.AsSpan(4),otherPlayer);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await native.ExecuteAsync(
            new LocalDungeonDeathCommand(402,otherPlayer,wrongPlayer.ToImmutableArray()),f.Context,default)).Outcome!).Result);
        var currentRun=f.Run;f.Run=currentRun with {RunId=Guid.NewGuid()};
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await native.ExecuteAsync(nativeDeath,f.Context,default)).Outcome!).Result);f.Run=currentRun;
        byte[] cleanupBody=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(cleanupBody,403);BinaryPrimitives.WriteUInt16LittleEndian(cleanupBody.AsSpan(4),ushort.MaxValue);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await native.ExecuteAsync(new LocalDungeonDeathCommand(403,ushort.MaxValue,cleanupBody.ToImmutableArray()),f.Context,default)).Outcome!).Result);
        Sql(f.Path,"DROP TRIGGER gm_native_no_write");
        string gmKey=LocalDungeonCombatRules.DeathKey(currentRun,room,402);var originalReceipt=before.Receipts[gmKey];
        var gmInput=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(originalReceipt.Input)!;
        // Independent fixture corruption verifies that a source label alone cannot authorize this replay.
        SetReceipts(f.Path,before.Receipts.SetItem(gmKey,originalReceipt with {Input=JsonSerializer.Serialize(gmInput with {Class=1})}));
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await native.ExecuteAsync(nativeDeath,f.Context,default)).Outcome!).Result);
        SetReceipts(f.Path,before.Receipts);await f.ColdUnchanged(before);Check.Equal(3,drops.Rolls);
        before=f.Assets;var duplicate=await executor.ExecuteAsync(new LocalGmKillActorCommand(plan.KillRunId,402),f.Context,default);
        Check.Equal(LocalGmStatus.Rejected,((LocalGmOutcome)duplicate.Outcome!).Result);await f.ColdUnchanged(before);Check.Equal(3,drops.Rolls);
        Check.True(((LocalGmOutcome)(await executor.ExecuteAsync(new LocalGmKillPlanCommand(),f.Context,default)).Outcome!).KillActors.IsEmpty);
        f.Run=f.Run with {Phase=LocalDungeonPhase.Loading};Check.Equal(LocalGmStatus.Rejected,((LocalGmOutcome)(await executor.ExecuteAsync(new LocalGmKillPlanCommand(),f.Context,default)).Outcome!).Result);
        // Ordinary client deaths still require the exact original full body.
        var ordinary=await New("native-strict");var ordinaryRoom=new LocalDungeonRoom(0,0,100,[new(1,5,3)]);
        var ordinaryDefinition=new LocalDungeonDefinition(3,1,0,0,0,ordinaryRoom){Rooms=[ordinaryRoom],ResourceHash=Hash};
        ordinary.Run=new(ordinary.Account.OwnerGuid,ordinary.Account.Epoch,ordinary.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3u],ordinaryDefinition)
            {RunId=Guid.NewGuid(),RewardLevel=1,Room=ordinaryRoom,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var strict=new LocalDungeonCombatExecutor(ordinary.Store,new LocalGameplayRulesTests.QuestCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
        BinaryPrimitives.WriteUInt16LittleEndian(nativeBody.AsSpan(4),ordinary.Account.Selected.Id);
        var firstNative=new LocalDungeonDeathCommand(402,ordinary.Account.Selected.Id,nativeBody.ToImmutableArray());
        Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)ordinary.Apply(await strict.ExecuteAsync(firstNative,ordinary.Context,default)).Outcome!).Result);
        var normalBefore=ordinary.Assets;nativeBody[^1]^=1;
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await strict.ExecuteAsync(firstNative with {CompleteBody=nativeBody.ToImmutableArray()},ordinary.Context,default)).Outcome!).Result);
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)(await strict.ExecuteAsync(firstNative,ordinary.Context,default)).Outcome!).Result);
        await ordinary.ColdUnchanged(normalBefore);
    }
    private static void SetReceipts(string path,ImmutableDictionary<string,LocalRewardReceipt> receipts)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();
        using var command=db.CreateCommand();command.CommandText="UPDATE local_character_receipts SET receipts_json=$receipts";
        command.Parameters.AddWithValue("$receipts",JsonSerializer.Serialize(receipts));command.ExecuteNonQuery();
    }
    private sealed record BootstrapCommand : SessionCommand;
    private sealed record BootstrapOutcome(Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticBootstrap";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets];}
    private sealed class Bootstrap : ICommandExecutor
    {
        public Fixture Fixture=null!;public ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is BootstrapCommand?ValueTask.FromResult(new CommandEffect("SyntheticGmBootstrap",new BootstrapOutcome(Fixture))):Inner.ExecuteAsync(command,context,token);
    }
    private sealed class UnknownStore(ILocalAssetsStore inner,IOException cause) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>inner.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>new UnknownWrite(await inner.PrepareGameplayChangeAsync(expected,before,character,next,token),cause);
        private sealed class UnknownWrite(IPreparedLocalAssetsWrite inner,IOException cause) : IPreparedLocalAssetsWrite
        {public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;public void Commit(){inner.Commit();throw cause;}public void Dispose()=>inner.Dispose();}
    }
    private static async Task UnknownCommit()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(4,bootstrap);var f=await New("unknown",owner.Id);
        var cause=new IOException("Synthetic GM committed but response was lost");bootstrap.Fixture=f;bootstrap.Inner=f.Executor(store:new UnknownStore(f.Store,cause));
        await owner.SubmitAsync(new BootstrapCommand());var command=Intent("//item 110");
        try{await owner.SubmitAsync(command);throw new InvalidOperationException("GM uncertain COMMIT was swallowed");}
        catch(IOException error){Check.True(ReferenceEquals(cause,error));}
        Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(cause,owner.UncertainCommit!.Cause));
        Check.Equal(0,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Length);
        await Check.ThrowsAsync<OperationCanceledException>(()=>owner.SubmitAsync(Intent("//item 110")));
        var coldStore=new SqliteStateStore(f.Path);var account=await coldStore.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,default);var assets=await coldStore.ReadAssetsAsync(account,default);
        Check.Equal(1,assets.Items.Length);Check.Equal(1u,assets.Items.Single().Count);Check.Equal(1,assets.Receipts.Count);
        f.Account=account;f.Assets=assets;Check.Equal(LocalGmStatus.Replay,(await f.Gm(command)).Result);await f.ColdUnchanged(assets);
    }
}
