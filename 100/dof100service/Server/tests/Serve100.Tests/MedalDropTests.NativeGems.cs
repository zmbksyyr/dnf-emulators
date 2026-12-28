using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MedalDropTests
{
    private static async Task GemNativeStorage()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(pvf);
        var craft=new LocalEquipmentCraftCatalog(pvf,items:items);
        const uint medal=100380036;
        items.Prepare([medal,90033,90043,90032]);
        var seed=await LocalGmGameTests.New("medal-native");
        await seed.Save(seed.Account.Selected! with {Level=100},seed.Assets);
        string path=Path.Combine(Program.Work,"medal-native-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,seed.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Program.Root);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var w=await store.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();account=w.Proposed;}
        using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {w.Commit();account=w.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        LocalAssetGrant Grant(uint id)=>LocalGiftBoxRules.Grant(items.Get(id)!,1,DateTimeOffset.UtcNow,123456);
        var next=LocalAssetMutations.PlanGrant(account,assets,Grant(medal),Grant(90033),Grant(90043),Grant(90032));
        using(var w=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,next,default))
        {w.Commit();account=w.ProposedAccount;assets=w.ProposedAssets;}
        async Task Move(bool wear)
        {
            var move=new LocalAssetMove(1,38,0,wear?medal:0,1,3,32,wear?0:medal,0,uint.MaxValue,0,0);
            using var w=await store.PrepareAssetsAsync(account,assets,LocalAssetsRules.Plan(account,assets,move).Next,default);
            w.Commit();account=w.ProposedAccount;assets=w.ProposedAssets;
        }
        async Task Embed(uint gem,ushort socket)
        {
            var source=assets.Items.Single(x=>x.Template.TemplateId==gem);
            var cmd=new LocalEquipmentCraftCommand(7,LocalEquipmentCraftMethod.MedalGem,38,socket,medal,(short)source.Slot){GemTemplate=gem};
            var plan=LocalEquipmentCraftRules.Plan(account,assets,cmd,craft,items,0);
            using var w=await store.PrepareEquipmentCraftAsync(account,assets,plan.Assets,craft,items,default);
            w.Commit();account=w.ProposedAccount;assets=w.ProposedAssets;
        }
        void CheckGems(int list,int slot,string hex)
        {
            using var db=new SqliteConnection("Data Source="+path+";Pooling=False");
            db.Open();using var query=db.CreateCommand();
            query.CommandText=$"SELECT hex(guild_medal_gems) FROM native_item_growth WHERE list={list} AND slot={slot} AND template={medal}";
            Check.Equal(hex,(string)query.ExecuteScalar()!);
            var target=LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==medal);
            Check.Bytes(Convert.FromHexString(hex),target.Raw119.AsSpan(101,8).ToArray());
        }
        await Move(true);
        await Embed(90033,3);CheckGems(3,32,"0000000000002200");
        await Embed(90043,1);CheckGems(3,32,"00002C0000002200");
        await Embed(90032,3);CheckGems(3,32,"00002C0000002100");
        await Move(false);CheckGems(38,0,"00002C0000002100");
        await Move(true);CheckGems(3,32,"00002C0000002100");
    }
}
