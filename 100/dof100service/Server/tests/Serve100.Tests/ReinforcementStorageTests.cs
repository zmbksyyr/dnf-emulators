using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class ReinforcementStorageTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weapon reinforcement correction storage survives relogin and matching native edits",RoundTrip);
    }

    private static async Task RoundTrip()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        const uint weapon=101040585;
        var items=new LocalPvfItemTemplates(pvf);items.Prepare([weapon,3037]);
        var catalog=new LocalEquipmentCraftCatalog(pvf,items:items);catalog.Prepare([weapon]);
        var seed=await LocalGmGameTests.New("reinforce-storage");
        await seed.Save(seed.Account.Selected! with {Level=100},seed.Assets);
        string path=Path.Combine(Program.Work,"reinforce-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,seed.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Program.Root);
        LocalAccountSnapshot account=seed.Account;
        LocalAssetsSnapshot assets=seed.Assets;
        LocalItemAsset Sword()=>LocalItemRules.All(assets).Single(i=>i.Template.TemplateId==weapon);
        async Task Login()
        {
            await store.InitializeLocalEntryAsync(default);
            using(var w=await store.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();account=w.Proposed;}
            using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
            {w.Commit();account=w.Proposed;}
            assets=await store.ReadAssetsAsync(account,default);
        }
        object? Sql(string sql)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
            db.Open();using var command=db.CreateCommand();command.CommandText=sql;return command.ExecuteScalar();
        }
        async Task Reopen(string? nativeEdit=null)
        {
            await store.ReleaseOwnerAsync(account.OwnerGuid,default);
            if(nativeEdit!=null)Sql(nativeEdit);
            store=SqliteStateStore.OpenPlayers(path,Program.Root);
            await Login();
        }
        async Task Reinforce(int draw)
        {
            var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Reinforce,0,Sword().Slot,weapon,367);
            var plan=LocalEquipmentCraftRules.Plan(account,assets,command,catalog,items,draw);
            using var write=await store.PrepareEquipmentCraftAsync(account,assets,plan.Assets,catalog,items,default);
            write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;
        }
        void Counts(byte to11,byte to12)
        {
            var a=Sword().Attributes;
            Check.Equal((to11,to12),(a.Reinforce11,a.Reinforce12));
            var json=(string)Sql("SELECT attributes_json FROM s9a1_local_weapon_assets")!;
            Check.Equal(to11!=0,json.Contains("\"Reinforce11\""));
            Check.Equal(to12!=0,json.Contains("\"Reinforce12\""));
        }
        await Login();
        var template=items.Get(weapon)!;var raw=new byte[119];raw[10]=11;
        var next=LocalAssetMutations.PlanChange(account,assets,[],[
            new(template,1,new(123456,template.MaximumDurability,11),[..raw]),
            new(items.Get(3037)!,3000,new(0,0))],new(Gold:20000000));
        using(var w=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,next,default))
        {w.Commit();account=w.ProposedAccount;assets=w.ProposedAssets;}
        Counts(0,0);
        var uid=Sword().InstanceId;
        await Reinforce(0);Counts(0,1);
        await Reinforce(99999);await Reinforce(99999);await Reinforce(0);Counts(1,1);
        await Reopen();Counts(1,1);Check.Equal(uid,Sword().InstanceId);

        // 外部原生表编辑触发同槽重建。未知列不能当作两档计数来源，也不能在后续写回时被覆盖。
        await Reopen("UPDATE native_item_growth SET reinforcement_failures=12345");
        Counts(1,1);Check.Equal(uid,Sword().InstanceId);
        for(int i=0;i<4;i++)await Reinforce(99999);
        Counts(0,1);
        Check.Equal(12345L,(long)Sql("SELECT reinforcement_failures FROM native_item_growth")!);
        await Reopen("UPDATE native_item SET data=data+1");
        Counts(0,0);Check.Equal(123457u,Sword().Attributes.QualitySeed);
    }
}
