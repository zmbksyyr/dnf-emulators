using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class FateIntroductionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate introduction source shapes retain exact NPC prerequisite and gold restrictions",SourceShapes);
        yield return("Fate introduction real quest transactions complete both NPC objectives once at level100",Completion);
        yield return("Fate introduction final boss advances the accepted dungeon quest once in its node transaction",FinalBoss);
        yield return("Fate introduction capped gold discards only overflow and never refills on replay or reconnect",GoldOverflow);
        yield return("Fate introduction SQLite prepare and deferred COMMIT failures preserve objective wallet and receipt",Rollback);
    }
    // Independent minimal structural fixtures. Source probe contains
    // decisionsuntodestiny2_1/2.qst; dialogue, names and presentation are omitted.
    private static string Source(ushort id)=>"[grade]\n`[special]`\n[difficulty]\n`M`\n"+
        "[npc index]\n400001285\n[complete npc index]\n"+(id==8884?"400001285":"400001287")+"\n"+
        "[event]\n1\n[synchronization account quest]\n1\n"+
        (id==8885?"[pre required quest]\n8884\n[/pre required quest]\n":"")+
        "[sub type]\n-1\n[level]\n100 10000\n[type]\n`[meet npc]`\n[int data]\n"+
        (id==8884?"400001285":"400001287")+"\n[/int data]\n"+
        "[reward type]\n`[item]`\n[reward int data]\n0 100\n[/reward int data]\n[show quest on event]\n4171\n";
    private static Task SourceShapes()
    {
        foreach(ushort id in new ushort[]{8884,8885})
        {
            var q=LocalQuestCatalog.Parse(id,Source(id));Check.True(q.FateIntroduction);Check.Equal(100U,q.GoldAward);
            Check.Equal(LocalQuestKind.MeetNpc,q.Kind);Check.Equal(-1,q.Subtype);Check.Equal("special",q.Grade);
            Check.Equal((byte)100,q.MinimumLevel);Check.Equal(byte.MaxValue,q.MaximumLevel);
            Check.Equal(id==8884?400001285:400001287,q.Data.Single());
            Check.True(q.Materials.IsEmpty&&q.Rewards.IsEmpty&&q.RewardRows.IsEmpty);Check.True(q.UnsupportedReason is null);
            Check.Equal(64,q.Hash.Length);
            if(id==8884)Check.True(q.Required.IsEmpty);
            else Check.Equal((ushort)8884,q.Required.Single().Single());
            // The early activity policy needs no fabricated level100 EXP table.
            Check.Equal(0U,new LocalQuestCatalog(null!).ExperienceReward(q,100));
            string source=Source(id);
            foreach(string invalid in new[]{source.Replace("[event]\n1\n","[event]\n2\n"),
                source.Replace("[show quest on event]\n4171\n","[show quest on event]\n4172\n"),
                source.Replace("[synchronization account quest]\n1\n","[synchronization account quest]\n0\n"),
                source.Replace("[npc index]\n400001285\n","[npc index]\n400001286\n"),
                source.Replace("[complete npc index]\n"+(id==8884?"400001285":"400001287"),"[complete npc index]\n400001286"),
                source.Replace("[int data]\n"+(id==8884?"400001285":"400001287"),"[int data]\n400001286"),
                source.Replace("[level]\n100 10000\n","[level]\n99 10000\n"),
                source.Replace("`[special]`","`[normal]`"),source.Replace("`[meet npc]`","`[clear map]`"),
                source.Replace("0 100\n[/reward int data]","0 99\n[/reward int data]"),
                source.Replace("[reward type]\n`[item]`\n[reward int data]\n0 100\n[/reward int data]\n","")})
                Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(id,invalid));
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8886,source));
        }
        string second=Source(8885);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8885,second.Replace("[pre required quest]\n8884\n[/pre required quest]\n","")));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8885,second.Replace("[pre required quest]\n8884\n","[pre required quest]\n8883\n")));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8884,Source(8884)+"[pre required quest]\n8883\n[/pre required quest]\n"));
        return Task.CompletedTask;
    }
    private static string FinalSource()=>Source(8885)
        .Replace("400001285","400001287").Replace("[pre required quest]\n8884","[pre required quest]\n8885")
        .Replace("[meet npc]","[clear a dungeon]").Replace("[int data]\n400001287","[sub type]\n6\n[int data]\n400001963 -1");
    private sealed class Catalog : ILocalQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All {get;}=[LocalQuestCatalog.Parse(8884,Source(8884)),LocalQuestCatalog.Parse(8885,Source(8885)),
            LocalQuestCatalog.Parse(8886,FinalSource())];
        public LocalQuestDefinition? Get(ushort id)=>All.SingleOrDefault(q=>q.Id==id);
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)
        {Check.True((quest.FateIntroduction||quest.FateDungeon)&&level==100);return 0;}
    }
    private sealed class FateCatalog : ILocalFateCatalog
    {public LocalFateDefinition Definition {get;}=FateRulesTests.Definition();}
    private static async Task FinalBoss()
    {
        var quest=LocalQuestCatalog.Parse(8886,FinalSource());
        Check.Equal(LocalQuestKind.FateDungeon,LocalQuestCatalog.Parse(18886,FinalSource().Replace("8885","18885")).Kind);
        Check.Equal(LocalQuestKind.FateDungeon,quest.Kind);Check.Equal(6,quest.Subtype);Check.Equal(100U,quest.GoldAward);
        foreach(string invalid in new[]{FinalSource().Replace("400001963","400001964"),FinalSource().Replace("[sub type]\n6","[sub type]\n7"),
            FinalSource().Replace("[sub type]\n-1","[sub type]\n2"),FinalSource().Replace("0 100\n","0 101\n")})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8886,invalid));
        await using var f=await Fixture.Create();
        await f.Apply(new LocalQuestAcceptCommand(8884));await f.Apply(new LocalQuestTriggerCommand(8884,0,0));
        await f.Apply(new LocalQuestCompleteCommand(8884));await f.Apply(new LocalQuestAcceptCommand(8885));
        await f.Character(c=>c with {Town=135,Area=0,X=454,Y=207});
        await f.Rejected(new LocalQuestAcceptCommand(8886));
        await f.Apply(new LocalQuestTriggerCommand(8885,0,0));await f.Apply(new LocalQuestCompleteCommand(8885));
        await f.Apply(new LocalQuestAcceptCommand(8886));await f.Rejected(new LocalQuestTriggerCommand(8886,0,0));
        await f.Rejected(new LocalQuestCompleteCommand(8886));
        var before=await f.Assets();
        var catalog=new FateCatalog();
        var executor=new LocalFateExecutor(f.Store,catalog,new FoundationExecutor(),entropy:_=>0,quests:new Catalog());
        var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),before);
        async Task<LocalFateOutcome> Play(SessionCommand command,LocalFateStatus expected,bool discard=false)
        {
            var effect=await executor.ExecuteAsync(command,new(f.Account.OwnerGuid,new(true,0,null,states)),default);
            using var prepared=effect.Prepared;
            var result=(LocalFateOutcome)(prepared?.Success??effect).Outcome!;
            Check.True(result.Result==expected,$"{command}: {result.Result} {result.Reason}");
            if(!discard)
            {
                Check.True(prepared?.Commit() is null);
                foreach(var item in result.StateChanges)states=states.SetItem(item.GetType(),item);
            }
            return result;
        }
        await Play(new LocalFateAuthorizeCommand(),LocalFateStatus.Authorized);
        var entered=await Play(new LocalDungeonEnterCommand(catalog.Definition.DungeonId,true,0),LocalFateStatus.Entered);
        await Play(new LocalDungeonLoadedCommand(),LocalFateStatus.Loaded);
        await Play(FateRulesTests.Node(4,2),LocalFateStatus.Rejected);
        for(int phase=0;phase<5;phase++)
        for(int node=0;node<(phase==4?2:3);node++)
        {
            var step=await Play(FateRulesTests.Node(phase,node),LocalFateStatus.Node);
            Check.True(step.ActiveQuests.IsEmpty);Check.Equal(1U,step.Account.Selected!.Gameplay.Quests.Active[8886].Remaining.Single());
        }
        var final=FateRulesTests.Node(4,2);
        await Play(final,LocalFateStatus.Node,discard:true);
        var durable=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(1U,durable.Selected!.Gameplay.Quests.Active[8886].Remaining.Single());
        var ready=await Play(final,LocalFateStatus.Node);
        Check.Equal(((ushort)8886,0U),ready.ActiveQuests.Single());Check.Equal(before.Gold,ready.Assets!.Gold);
        Check.True(!ready.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(8886));
        var duplicate=await Play(final,LocalFateStatus.NodeReplay);
        Check.True(duplicate.ActiveQuests.IsEmpty);Check.Equal(ready.Assets.Receipts.Count,duplicate.Assets!.Receipts.Count);
        await Play(new LocalFateResultCommand(new byte[8].ToImmutableArray()),LocalFateStatus.Result);
        await Play(new LocalFateResultExitCommand(1,2,[1,2,1]),LocalFateStatus.Returned);
        await f.Reconnect();await f.Character(c=>c with {Town=38,Area=1});await f.Rejected(new LocalQuestCompleteCommand(8886));
        await f.Character(c=>c with {Town=135,Area=0});
        var claim=await f.Apply(new LocalQuestCompleteCommand(8886));Check.Equal(before.Gold+100,claim.Assets!.Gold);
        Check.Equal(entered.Dungeon.RunId,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(claim.Assets.Receipts["quest:8886"].Result)!.DungeonRunId);
        await f.Reconnect();await f.Replay(8886,claim);
    }
    private static async Task Completion()
    {
        await using var f=await Fixture.Create();var before=f.Account.Selected!;var original=await f.Assets();
        await f.Rejected(new LocalQuestAcceptCommand(8885));
        await f.Character(c=>c with {Level=99});await f.Rejected(new LocalQuestAcceptCommand(8884));
        await f.Character(c=>c with {Level=100,Town=135,Area=0});await f.Rejected(new LocalQuestAcceptCommand(8884));
        await f.Character(c=>c with {Town=38,Area=0});await f.Rejected(new LocalQuestAcceptCommand(8884));
        await f.Character(c=>c with {Town=38,Area=1});
        var accept=await f.Apply(new LocalQuestAcceptCommand(8884));Check.Equal(LocalGameplayStatus.Accepted,accept.Result);Check.Equal(1U,accept.Remaining);
        Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(8884));Check.Equal(original.Gold,(await f.Assets()).Gold);
        await f.Rejected(new LocalQuestAcceptCommand(8885));await f.Rejected(new LocalQuestCompleteCommand(8884));
        await f.Character(c=>c with {Town=135,Area=0});await f.Rejected(new LocalQuestTriggerCommand(8884,0,0));
        await f.Character(c=>c with {Town=38,Area=1});
        await f.Rejected(new LocalQuestTriggerCommand(8884,1,0));await f.Rejected(new LocalQuestTriggerCommand(8884,0,1));
        var ready=await f.Apply(new LocalQuestTriggerCommand(8884,0,0));Check.Equal(LocalGameplayStatus.Progressed,ready.Result);Check.Equal(0U,ready.Remaining);
        var prepared=await f.Execute(new LocalQuestCompleteCommand(8884));Check.True(prepared.Prepared is not null);
        using(prepared.Prepared!)
        {
            var preview=(LocalGameplayOutcome)prepared.Prepared!.Success.Outcome!;
            Check.Equal(original.Gold+100,preview.Assets!.Gold);Check.Equal((byte)100,preview.Account.Selected!.Level);
        }
        Check.Equal(original.Gold,(await f.Assets()).Gold);Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(8884));
        Check.Equal(0,(await f.Assets()).Receipts.Count);
        var first=await f.Apply(new LocalQuestCompleteCommand(8884));AssertClaim(first,8884,original.Gold+100,before);
        await f.Replay(8884,first);await f.Rejected(new LocalQuestAcceptCommand(8884));
        var secondAccept=await f.Apply(new LocalQuestAcceptCommand(8885));Check.Equal(LocalGameplayStatus.Accepted,secondAccept.Result);
        await f.Rejected(new LocalQuestTriggerCommand(8885,0,0));
        await f.Character(c=>c with {Town=135,Area=1});await f.Rejected(new LocalQuestTriggerCommand(8885,0,0));
        await f.Character(c=>c with {Town=135,Area=0});
        var secondReady=await f.Apply(new LocalQuestTriggerCommand(8885,0,0));Check.Equal(0U,secondReady.Remaining);
        var second=await f.Apply(new LocalQuestCompleteCommand(8885));AssertClaim(second,8885,original.Gold+200,before);
        Check.Equal(2,second.Assets!.Receipts.Count);Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[8884]);
        Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[8885]);Check.True(f.Account.Selected.Gameplay.Quests.Active.IsEmpty);
        await f.Replay(8885,second);
        await f.Reconnect();var restored=await f.Assets();Check.Equal(original.Gold+200,restored.Gold);Check.Equal(2,restored.Receipts.Count);
        Check.Equal((byte)100,f.Account.Selected!.Level);Check.Equal(before.Gameplay.Progression.Experience,f.Account.Selected.Gameplay.Progression.Experience);
        await f.Replay(8884);await f.Replay(8885);Check.Equal(original.Gold+200,(await f.Assets()).Gold);
    }
    private static void AssertClaim(LocalGameplayOutcome outcome,ushort id,long gold,LocalCharacter before,uint awarded=100)
    {
        Check.Equal(LocalGameplayStatus.Completed,outcome.Result);Check.Equal(0U,outcome.ExperienceAward);Check.Equal(gold,outcome.Assets!.Gold);
        var selected=outcome.Account.Selected!;Check.Equal((byte)100,selected.Level);
        Check.Equal(before.Gameplay.Progression,selected.Gameplay.Progression);
        Check.True(before.Stats.Values.Count==selected.Stats.Values.Count&&before.Stats.Values.All(row=>selected.Stats.Get(row.Key)==row.Value));
        Check.Equal((byte)1,selected.Gameplay.Quests.Cleared[id]);Check.True(!selected.Gameplay.Quests.Active.ContainsKey(id));
        Check.True(outcome.Assets.Items.IsEmpty&&outcome.Assets.Weapons.IsEmpty);Check.Equal(0L,outcome.Assets.Coin);Check.Equal(0L,outcome.Assets.Cera);
        var receipt=outcome.Assets.Receipts["quest:"+id];Check.Equal(selected.Revision,receipt.Revision);
        var frozen=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(receipt.Result)!;
        Check.Equal(id,frozen.QuestId);Check.Equal(awarded,frozen.GoldAward);Check.Equal(100U-awarded,frozen.DiscardedGoldAward);Check.Equal(0U,frozen.ExperienceAward);
        Check.Equal((byte)100,frozen.Level);Check.Equal(before.Gameplay.Progression.Sp,frozen.Sp);Check.True(frozen.Rewards.IsEmpty);
    }
    private sealed class CarryPolicy : ILocalAssetCarryPolicy
    {
        public long GoldCarryLimit(byte level)=>level==100?400_000_000:300_000_000;
        public long ItemWeight(uint id)=>0;
    }
    private static async Task GoldOverflow()
    {
        foreach(var (balance,awarded) in new (long,uint)[]{(399_999_800,100),(399_999_900,100),(399_999_950,50),
            (400_000_000,0),(2_100_000_000,0),(uint.MaxValue,0)})
        {
            await using var f=await Fixture.Create(balance,new CarryPolicy());
            await f.Apply(new LocalQuestAcceptCommand(8884));await f.Apply(new LocalQuestTriggerCommand(8884,0,0));
            var before=f.Account.Selected!;var assets=await f.Assets();
            // The completed character's level determines the cap, including a quest that levels up.
            Check.Equal(0U,LocalQuestsRules.GoldReward(before with {Level=99},assets,100));
            Check.Equal(awarded,LocalQuestsRules.GoldReward(before,assets,100));
            var effect=await f.Execute(new LocalQuestCompleteCommand(8884));Check.True(effect.Prepared is not null);
            using(effect.Prepared!)AssertClaim((LocalGameplayOutcome)effect.Prepared!.Success.Outcome!,8884,balance+awarded,before,awarded);
            Check.True(LocalItemRules.SameAssets(assets,await f.Assets()));
            var claimed=await f.Apply(new LocalQuestCompleteCommand(8884));AssertClaim(claimed,8884,balance+awarded,before,awarded);
            await f.Replay(8884,claimed);
            // Free space after claiming: the discarded portion must never become claimable later.
            await f.Spend(balance+awarded-200_000_000);
            await f.Replay(8884,claimed);await f.Reconnect();await f.Replay(8884,claimed);
            Check.Equal(200_000_000L,(await f.Assets()).Gold);
            Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[8884]);
        }
    }
    private static async Task Rollback()
    {
        foreach(bool commit in new[]{false,true})
        foreach(long balance in new[]{0L,399_999_950L,2_100_000_000L})
        {
            uint awarded=balance==0?100U:balance==399_999_950?50U:0U;
            await using var f=await Fixture.Create(balance,new CarryPolicy());await f.Apply(new LocalQuestAcceptCommand(8884));await f.Apply(new LocalQuestTriggerCommand(8884,0,0));
            var account=f.Account;var assets=await f.Assets();
            if(commit)Sql(f.File,"CREATE TABLE intro_fault_parent(id INTEGER PRIMARY KEY); CREATE TABLE intro_fault_child(id INTEGER REFERENCES intro_fault_parent(id) DEFERRABLE INITIALLY DEFERRED);"+
                "CREATE TRIGGER intro_fault AFTER INSERT ON local_receipt_entries BEGIN INSERT INTO intro_fault_child VALUES(999); END;");
            else Sql(f.File,"CREATE TRIGGER intro_fault BEFORE INSERT ON local_receipt_entries BEGIN SELECT RAISE(ABORT,'intro prepare rollback'); END;");
            var effect=await f.Execute(new LocalQuestCompleteCommand(8884));LocalGameplayOutcome failed;
            if(commit)
            {
                Check.True(effect.Prepared is not null);
                using(effect.Prepared!)
                {
                    var preview=(LocalGameplayOutcome)effect.Prepared!.Success.Outcome!;Check.Equal(assets.Gold+awarded,preview.Assets!.Gold);
                    var failure=effect.Prepared.Commit();Check.True(failure is not null);failed=(LocalGameplayOutcome)failure!.Outcome!;
                }
            }
            else{Check.True(effect.Prepared is null);failed=(LocalGameplayOutcome)effect.Outcome!;}
            Check.Equal(LocalGameplayStatus.PersistenceFailure,failed.Result);Check.Equal(commit?"Commit":"AssetsPrepare",failed.Reason);
            Check.True(failed.StateChanges.IsEmpty);Check.True(LocalAssetsRules.SameAccountFacts(account,f.Account));
            var durable=await f.Store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            Check.Equal(account.Selected!.Revision,durable.Selected!.Revision);Check.True(LocalItemRules.SameProfile(account.Selected.Gameplay,durable.Selected.Gameplay));
            Check.True(durable.Selected.Gameplay.Quests.Active.ContainsKey(8884));Check.Equal(0U,durable.Selected.Gameplay.Quests.Active[8884].Remaining.Single());
            Check.True(!durable.Selected.Gameplay.Quests.Cleared.ContainsKey(8884));Check.True(LocalItemRules.SameAssets(assets,await f.Assets()));
            Check.Equal(0,(await f.Assets()).Receipts.Count);Check.Equal(assets.Gold,(await f.Assets()).Gold);
            if(commit)Check.Equal(0L,Scalar(f.File,"SELECT COUNT(*) FROM intro_fault_child"));
            Sql(f.File,"DROP TRIGGER intro_fault");var retried=await f.Apply(new LocalQuestCompleteCommand(8884));AssertClaim(retried,8884,assets.Gold+awarded,account.Selected,awarded);
            await f.Replay(8884,retried);
        }
    }
    private static void Sql(string file,string command)
    {using var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=file,Pooling=false,ForeignKeys=true}.ToString());db.Open();using var sql=db.CreateCommand();sql.CommandText=command;sql.ExecuteNonQuery();}
    private static long Scalar(string file,string command)
    {using var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=file,Pooling=false,ForeignKeys=true}.ToString());db.Open();using var sql=db.CreateCommand();sql.CommandText=command;return Convert.ToInt64(sql.ExecuteScalar());}
    private sealed class Fixture(SqliteStateStore store,LocalAccountSnapshot account,string file) : IAsyncDisposable
    {
        public SqliteStateStore Store {get;}=store;
        public LocalAccountSnapshot Account {get;private set;}=account;
        public string File {get;}=file;
        private readonly LocalQuestsExecutor _executor=new(store,new Catalog(),new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        private LocalQuestAcceptReplay _replay=LocalQuestAcceptReplay.Empty;
        public static async Task<Fixture> Create(long gold=0,ILocalAssetCarryPolicy? policy=null)
        {
            string file=Path.Combine(Program.Work,"fate-intro-"+Guid.NewGuid().ToString("N")+".db");var store=new SqliteStateStore(file,policy);await store.InitializeLocalEntryAsync(default);
            LocalAccountSnapshot account;
            using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
            try
            {
                using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
                var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
                var profile=LocalGameplayInitialization.Initialize(0,template.Stats,template.Gameplay,new LocalGameplayRulesTests.SkillsCatalog(),
                    new LocalGameplayRulesTests.ProgressionCatalog(),new DateTimeOffset(2026,10,13,0,0,0,TimeSpan.Zero));
                template=template with {Gameplay=profile with {Progression=profile.Progression with {Experience=1234,Sp=321}}};
                using(var write=await store.PrepareCreateAsync(account,"INTRO",template,1,default)){write.Commit();account=write.Proposed;}
                var selected=account.Characters.Single();
                using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=selected,Characters=[selected]},false,default)){write.Commit();account=write.Proposed;}
                var fixture=new Fixture(store,account,file);await fixture.Character(c=>c with {Level=100,Town=38,Area=1,X=450,Y=234,Direction=5});
                // Isolated fixture setup includes its own initial wallet and legacy excess balances; no player database is used.
                Sql(file,"UPDATE local_entry_characters SET coin=0");
                if(gold!=0)Sql(file,"UPDATE local_entry_characters SET gold="+gold.ToString(System.Globalization.CultureInfo.InvariantCulture));
                var durable=await store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
                Check.Equal((byte)100,durable.Selected!.Level);Check.Equal((byte)1,durable.Selected.Area);return fixture;
            }
            catch{await store.ReleaseOwnerAsync(account.OwnerGuid,default);throw;}
        }
        public Task<LocalAssetsSnapshot> Assets()=>Store.ReadAssetsAsync(Account,default);
        public async Task Spend(long gold)
        {
            var assets=await Assets();var next=LocalAssetMutations.PlanChange(Account,assets,[],[],new(Gold:-gold));
            using var write=await Store.PrepareGameplayChangeAsync(Account,assets,Account.Selected!,next,default);
            write.Commit();Account=write.ProposedAccount;
        }
        public async Task<CommandEffect> Execute(SessionCommand command)
        {
            var assets=await Assets();var context=new CommandContext(Account.OwnerGuid,new(true,0,null,
                ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),assets)
                    .Add(typeof(LocalQuestAcceptReplay),_replay)));
            return await _executor.ExecuteAsync(command,context,default);
        }
        public async Task<LocalGameplayOutcome> Apply(SessionCommand command)
        {
            var effect=await Execute(command);using var prepared=effect.Prepared;var publication=prepared?.Success??effect;
            Check.True(prepared?.Commit() is null);var outcome=(LocalGameplayOutcome)publication.Outcome!;
            Check.True(outcome.Apply,"Quest command "+command+" returned "+outcome.Result+": "+outcome.Reason);Account=outcome.Account;_replay=outcome.QuestReplay??_replay;return outcome;
        }
        public async Task Rejected(SessionCommand command)
        {
            var account=Account;var assets=await Assets();var effect=await Execute(command);Check.True(effect.Prepared is null);
            var outcome=(LocalGameplayOutcome)effect.Outcome!;Check.Equal(LocalGameplayStatus.Rejected,outcome.Result);Check.True(outcome.StateChanges.IsEmpty);
            Check.True(LocalAssetsRules.SameAccountFacts(account,Account));Check.True(LocalItemRules.SameAssets(assets,await Assets()));
        }
        public async Task Replay(ushort id,LocalGameplayOutcome? first=null)
        {
            var before=await Assets();long revision=Account.Selected!.Revision;var effect=await Execute(new LocalQuestCompleteCommand(id));Check.True(effect.Prepared is null);
            var outcome=(LocalGameplayOutcome)effect.Outcome!;Check.Equal(LocalGameplayStatus.Completed,outcome.Result);Check.Equal(0U,outcome.ExperienceAward);
            Check.Equal(revision,outcome.Account.Selected!.Revision);Check.Equal(before.Gold,outcome.Assets!.Gold);Check.True(LocalItemRules.SameAssets(before,outcome.Assets));
            if(first is not null)Check.Equal(JsonSerializer.Serialize(first.Assets!.Receipts["quest:"+id]),
                JsonSerializer.Serialize(outcome.Assets.Receipts["quest:"+id]));
            Check.True(LocalItemRules.SameAssets(before,await Assets()));
        }
        public async Task Character(Func<LocalCharacter,LocalCharacter> change)
        {
            var selected=change(Account.Selected!);
            // Entry saves own positions, while gameplay prepared writes own
            // level/profile. Neither helper silently substitutes an in-memory level.
            if(selected.Level!=Account.Selected!.Level)
            {
                var assets=await Assets();using var gameplay=await Store.PrepareGameplayChangeAsync(Account,assets,
                    Account.Selected with {Level=selected.Level},assets,default);gameplay.Commit();Account=gameplay.ProposedAccount;
                selected=change(Account.Selected!);
            }
            if(selected.Town==Account.Selected!.Town&&selected.Area==Account.Selected.Area&&selected.X==Account.Selected.X
                &&selected.Y==Account.Selected.Y&&selected.Direction==Account.Selected.Direction)return;
            selected=selected with {Revision=checked(Account.Selected.Revision+1)};
            using var write=await Store.PrepareSaveAsync(Account,Account with {Selected=selected,Characters=Account.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()},false,default);
            write.Commit();Account=write.Proposed;
        }
        public async Task Reconnect()
        {
            ushort id=Account.Selected!.Id;await Store.ReleaseOwnerAsync(Account.OwnerGuid,default);
            using(var login=await Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();Account=login.Proposed;}
            var selected=Account.Characters.Single(c=>c.Id==id);
            using var write=await Store.PrepareSaveAsync(Account,Account with {Phase=LocalEntryPhase.TownReady,Selected=selected},false,default);write.Commit();Account=write.Proposed;
            _replay=LocalQuestAcceptReplay.Empty;
        }
        public async ValueTask DisposeAsync()=>await Store.ReleaseOwnerAsync(Account.OwnerGuid,default);
    }
}
