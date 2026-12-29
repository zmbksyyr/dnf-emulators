using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LocalAncientHeroLuckyBoxStorageTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Lucky-box SQLite abort cancellation reward failure and generic gauge write preserve assets",Rollback);
        yield return("Lucky-box SQLite ordinary limited rewards and account gauge survive cold login and character switch",Restore);
        yield return("Lucky-box executor replay and replaced owner cannot debit or award twice",ReplayAndOwner);
        yield return("Lucky-box executor opens repeatedly with a full bag and mails every reward",FullBagExecutor);
    }
    private static Func<long,long> Rolls(params long[] values)
    {var pending=new Queue<long>(values);return maximum=>pending.Count>0?pending.Dequeue():maximum-1;}
    private static uint Count(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Where(x=>x.Template.TemplateId==id).Aggregate(0u,(sum,x)=>checked(sum+x.Count));
    private static LocalAncientHeroLuckyBoxPlan Plan(QuestCinematicTests.Fixture f,bool limited=false)
        =>LocalAncientHeroLuckyBoxRules.Plan(f.Account,f.Assets,LocalAncientHeroLuckyBoxTests.Request(f.Assets),
            new LocalAncientHeroLuckyBoxTests.Catalog(),new LocalAncientHeroLuckyBoxTests.Towns(),DateTimeOffset.UtcNow,Rolls(0,0,0,limited?0:99999));
    private static async Task Commit(QuestCinematicTests.Fixture f,LocalAncientHeroLuckyBoxPlan plan)
    {
        using var write=await f.Store.PrepareAncientHeroLuckyBoxAsync(f.Account,f.Assets,plan,new LocalAncientHeroLuckyBoxTests.Towns(),default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private static async Task Unchanged(QuestCinematicTests.Fixture f,LocalAssetsSnapshot before)
    {
        var saved=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.SameAssets(before,saved));Check.Equal(before.TreasureGauge,saved.TreasureGauge);
        Check.Equal(before.Revision,saved.Revision);Check.Equal(before.AccountRevision,saved.AccountRevision);
    }
    private static async Task Rollback()
    {
        var f=await LocalAncientHeroLuckyBoxTests.Create();await Commit(f,Plan(f));
        var before=f.Assets;Check.Equal(10u,before.TreasureGauge);var plan=Plan(f,true);var towns=new LocalAncientHeroLuckyBoxTests.Towns();
        using(var aborted=await f.Store.PrepareAncientHeroLuckyBoxAsync(f.Account,before,plan,towns,default)){}
        await Unchanged(f,before);
        using(var cancelled=new CancellationTokenSource())
        {
            cancelled.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(async()=>
            {using var write=await f.Store.PrepareAncientHeroLuckyBoxAsync(f.Account,before,plan,towns,cancelled.Token);write.Commit();});
        }
        await Unchanged(f,before);
        // A genuine SQLite failure while inserting the additional reward must roll back the source debit and ordinary award too.
        f.Sql("CREATE TRIGGER reject_lucky_box_limited BEFORE INSERT ON local_item_assets WHEN json_extract(NEW.template_json,'$.TemplateId')=30 BEGIN SELECT RAISE(ABORT,'limited reward rollback'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
        {using var write=await f.Store.PrepareAncientHeroLuckyBoxAsync(f.Account,before,plan,towns,default);write.Commit();});
        await Unchanged(f,before);f.Sql("DROP TRIGGER reject_lucky_box_limited");
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,before with {TreasureGauge=0},default);write.Commit();});
        await Unchanged(f,before);
        // The identical frozen plan is still usable after the failed transaction; no partial commit or hidden reservation remains.
        await Commit(f,plan);Check.Equal(18u,Count(f.Assets,490708135));Check.Equal(4u,Count(f.Assets,21));
        Check.Equal(5u,Count(f.Assets,30));Check.Equal(0u,f.Assets.TreasureGauge);
    }
    private static async Task Restore()
    {
        var f=await LocalAncientHeroLuckyBoxTests.Create();await Commit(f,Plan(f));
        ushort first=f.Account.Selected!.Id;var stale=f.Account;var reward=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==21);
        await ColdLogin();Check.Equal(10u,f.Assets.TreasureGauge);Check.Equal(19u,Count(f.Assets,490708135));
        Check.True(LocalItemRules.Same(reward,LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==reward.InstanceId)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await f.Store.ReadAssetsAsync(stale,default);});
        using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();f.Account=list.Proposed;}
        using(var create=await f.Store.PrepareCreateAsync(f.Account,"LuckyAlt",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default))
        {create.Commit();f.Account=create.Proposed;}
        ushort second=f.Account.Characters.Single(x=>x.Id!=first).Id;
        await Select(second);Check.Equal(10u,f.Assets.TreasureGauge);Check.Equal(0u,Count(f.Assets,490708135));Check.Equal(0u,Count(f.Assets,21));
        await Select(first);await Commit(f,Plan(f,true));
        var limited=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==30);
        await Select(second);Check.Equal(0u,f.Assets.TreasureGauge);Check.Equal(0u,Count(f.Assets,30));
        await ColdLogin();Check.Equal(0u,f.Assets.TreasureGauge);Check.Equal(18u,Count(f.Assets,490708135));
        Check.Equal(4u,Count(f.Assets,21));Check.Equal(5u,Count(f.Assets,30));
        Check.True(LocalItemRules.Same(limited,LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==limited.InstanceId)));

        async Task Select(ushort id)
        {
            if(f.Account.Selected is not null)
            {
                using var roster=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default);
                roster.Commit();f.Account=roster.Proposed;
            }
            using var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(x=>x.Id==id)},false,default);
            select.Commit();f.Account=select.Proposed;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        }
        async Task ColdLogin()
        {
            await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
            var cold=new SqliteStateStore(f.File);await cold.InitializeLocalEntryAsync(default);
            using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
            using(var select=await cold.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(x=>x.Id==first)},false,default))
            {select.Commit();f.Account=select.Proposed;}
            f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        }
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"Boot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(LocalChannelKind.Town,true)];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"LuckyBoxStorageBoot"}
                ?ValueTask.FromResult(new CommandEffect("LuckyBoxStorageBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task FullBagExecutor()
    {
        var f=await LocalAncientHeroLuckyBoxTests.CreateFull();
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAncientHeroLuckyBoxExecutor(f.Store,
            new LocalAncientHeroLuckyBoxTests.CommonCatalog(),new LocalAncientHeroLuckyBoxTests.Towns(),new FoundationExecutor(),random:maximum=>maximum==100000?0:maximum-1)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("LuckyBoxStorageBoot"));
        var request=LocalAncientHeroLuckyBoxTests.Request(f.Assets,1,9) with {Sequence=18};
        var outcome=(LocalAncientHeroLuckyBoxOutcome)(await owner.SubmitAsync(request)).Outcome!;
        Check.True(outcome.Result==LocalAncientHeroLuckyBoxStatus.Opened,outcome.Reason??"");Check.True(outcome.Mailed);
        var entry=LocalBoxEvent.From(request,outcome);
        Check.True(entry is {Kind:"LuckyBox",Template:490708135,Count:10});
        using var json=System.Text.Json.JsonDocument.Parse(entry!.RewardsJson);
        var rows=json.RootElement.EnumerateArray().ToArray();
        Check.True(rows.All(r=>r.GetProperty("Mailed").GetBoolean()));
        Check.Equal(10,rows.Count(r=>!r.TryGetProperty("Limited",out _)));
        Check.Equal(outcome.Results.Count(r=>r.LimitedCount>0),rows.Count(r=>r.TryGetProperty("Limited",out _)));
        var single=(LocalAncientHeroLuckyBoxOutcome)(await owner.SubmitAsync(request with {Sequence=19,Mode=0,SelectedBoxIndex=0})).Outcome!;
        Check.True(single.Result==LocalAncientHeroLuckyBoxStatus.Opened,single.Reason??"");
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(9u,Count(await f.Store.ReadAssetsAsync(f.Account,default),490708135));
        Check.True(f.Account.Selected!.Gameplay.Mailbox.Mails.SelectMany(x=>x.Attachments).All(x=>x.Asset.InstanceId!=Guid.Empty));
    }
    private static async Task ReplayAndOwner()
    {
        var f=await LocalAncientHeroLuckyBoxTests.Create();
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAncientHeroLuckyBoxExecutor(f.Store,
            new LocalAncientHeroLuckyBoxTests.Catalog(),new LocalAncientHeroLuckyBoxTests.Towns(),new FoundationExecutor(),random:Rolls(0,0,0,99999))));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("LuckyBoxStorageBoot"));
        var request=LocalAncientHeroLuckyBoxTests.Request(f.Assets);
        Check.Equal(LocalAncientHeroLuckyBoxStatus.Opened,((LocalAncientHeroLuckyBoxOutcome)(await owner.SubmitAsync(request)).Outcome!).Result);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(19u,Count(f.Assets,490708135));Check.Equal(2u,Count(f.Assets,21));Check.Equal(10u,f.Assets.TreasureGauge);
        var replay=(LocalAncientHeroLuckyBoxOutcome)(await owner.SubmitAsync(request)).Outcome!;
        Check.Equal(LocalAncientHeroLuckyBoxStatus.Replay,replay.Result);
        Check.True(LocalBoxEvent.From(request,replay) is null);
        await Unchanged(f,f.Assets);
        var stale=f.Account;await f.Reconnect(Guid.NewGuid());var restored=f.Assets;
        Check.Equal(LocalAncientHeroLuckyBoxStatus.LeaseLost,((LocalAncientHeroLuckyBoxOutcome)(await owner.SubmitAsync(request with {Sequence=18})).Outcome!).Result);
        await Unchanged(f,restored);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await f.Store.ReadAssetsAsync(stale,default);});
    }
}
