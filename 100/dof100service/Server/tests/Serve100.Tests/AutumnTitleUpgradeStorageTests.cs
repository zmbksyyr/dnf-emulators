using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class AutumnTitleUpgradeStorageTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Autumn title upgrade SQLite real PVF rollback replay and cold recovery",Upgrade);
    }

    private static async Task Upgrade()
    {
        const uint cubeId=490709593,source=400330397,result=400330401;
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(provider);
        foreach(uint id in new[]{cubeId,source,result})templates.PrepareGm(id);
        var f=await LocalGmGameTests.New("autumn-title");
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        string path=Path.Combine(Program.Work,"autumn-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,f.Path,null,default);
        async Task Login()
        {
            f.Store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
            await f.Store.InitializeLocalEntryAsync(default);
            using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))
            {login.Commit();f.Account=login.Proposed;}
            using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with
                {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
            {select.Commit();f.Account=select.Proposed;}
            f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        }
        object? Sql(string text)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
            db.Open();using var command=db.CreateCommand();command.CommandText=text;return command.ExecuteScalar();
        }
        await Login();
        var now=DateTimeOffset.UtcNow;
        await f.Save(f.Account.Selected!,LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            LocalGiftBoxRules.Grant(templates.Get(cubeId)!,2,now),LocalGiftBoxRules.Grant(templates.Get(source)!,1,now,12345)));
        var before=f.Assets;
        var cube=before.Items.Single(i=>i.Template.TemplateId==cubeId);
        var title=before.Items.Single(i=>i.Template.TemplateId==source);
        var request=new LocalAutumnTitleUpgradeCommand(17,cube.Slot,title.Slot,source);
        async Task<LocalAutumnTitleUpgradeOutcome> Use(LocalAutumnTitleUpgradeCommand action,LocalAutumnTitleUpgradeReplay? replay=null)
        {
            var context=f.Context;
            if(replay!=null)context=new(f.Account.OwnerGuid,context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalAutumnTitleUpgradeReplay),replay)});
            var executor=new LocalAutumnTitleUpgradeExecutor(f.Store,templates,new FoundationExecutor());
            return (LocalAutumnTitleUpgradeOutcome)f.Apply(await executor.ExecuteAsync(action,context,default)).Outcome!;
        }
        Check.True((await Use(request with {TitleTemplate=source+1})).Result is null);
        var plan=LocalAutumnTitleUpgrade.Plan(f.Account,before,cube.Slot,title.Slot,templates);
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {
            var forged=plan with {Assets=plan.Assets with {Gold=before.Gold+1}};
            using var write=await f.Store.PrepareAutumnTitleUpgradeAsync(f.Account,before,forged,templates,default);
        });
        // Abort after receipt staging. No stale receipt may prevent a valid retry.
        Sql("CREATE TRIGGER reject_title BEFORE UPDATE OF revision ON s9a1_local_entry_characters BEGIN SELECT RAISE(ABORT,'title rollback'); END");
        try{Check.True((await Use(request)).Result is null);}
        finally{Sql("DROP TRIGGER reject_title");}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        var success=await Use(request);
        Check.True(success.Result is {Remaining:1} && !success.Replayed && success.Replay!=null,success.Reason??success.Status);
        var saved=f.Assets;
        Check.Equal(before.Revision+1,saved.Revision);
        Check.True(LocalItemRules.Same(title with {Template=templates.Get(result)!},saved.Items.Single(i=>i.InstanceId==title.InstanceId)));
        Check.True(LocalItemRules.Same(cube with {Count=1},saved.Items.Single(i=>i.InstanceId==cube.InstanceId)));
        Check.Equal(before.Receipts.Count+1,saved.Receipts.Count);
        Check.Equal(1L,(long)Sql($"SELECT count(*) FROM native_item WHERE list=0 AND slot={title.Slot} AND template={result}")!);
        Check.Equal(1L,(long)Sql($"SELECT data FROM native_item WHERE list=0 AND slot={cube.Slot} AND template={cubeId}")!);
        Check.True((await Use(request,success.Replay)) is {Replayed:true,Result:{Remaining:1}});
        Check.True((await Use(request with {Sequence=18,TitleTemplate=0})).Result is null);
        Check.Equal(saved.Revision,f.Assets.Revision);
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        await Login();
        Check.True(LocalItemRules.SameAssets(saved,f.Assets));
        Check.True((await Use(request,success.Replay)).Result is null);
        Check.True(LocalItemRules.SameAssets(saved,await f.Store.ReadAssetsAsync(f.Account,default)));
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
    }
}
