using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class GmWebCargoTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM cargo browser contracts reject invalid revisions, amounts and move slots",Requests);
        yield return("GM cargo loopback HTTP on a synthetic vault checks origin, validates revisions, moves items and conserves balances",Http);
        yield return("GM cargo offline expansion and gold conserve both wallets, reject stale input and replay after reconnect",Gold);
        yield return("GM cargo item UID, split, vault and personal compaction, and no-op replay",Inventory);
        yield return("GM cargo keeps the selected character on its own session, preserves the roster owner and rolls back on shared write failure",Roster);
    }

    private static Task Requests()
    {
        var requestId=Guid.NewGuid();
        LocalGmCargoCommand? Parse(object value,LocalGmCargoAction action=LocalGmCargoAction.Gold)
            =>GmWebService.ParseCargo("local",1,action,JsonSerializer.SerializeToElement(value));
        var good=Parse(new {requestId,revision="2",characterRevision="4",deposit=true,amount=23});
        Check.True(good is {Amount:23,Deposit:true,Revision:2,CharacterRevision:4});
        foreach(var invalid in new object[]
        {
            new {revision="2",characterRevision="4",deposit=true,amount=23},
            new {requestId,revision="-2",characterRevision="4",deposit=true,amount=23},
            new {requestId,revision=2,deposit=true,amount=23},
            new {requestId,revision=2,characterRevision=4,deposit="false",amount=23},
            new {requestId,revision=2,characterRevision=4,deposit=false,amount=0},
            new {requestId,revision=2,characterRevision=4,deposit=true,amount=1.5},
            new {requestId,revision=2,characterRevision=4,deposit=true,amount=2147483648L}
        })Check.True(Parse(invalid) is null);
        LocalGmCargoCommand? Move(int otherSlot)=>Parse(new {requestId,revision="1",characterRevision="3",
            move=new {bag=0,slot=65,item=110,count=0,otherBag=12,otherSlot,otherItem=0}},LocalGmCargoAction.Move);
        Check.True(Move(-1)?.Move is {DestinationSlot:ushort.MaxValue});
        Check.True(Move(-2) is null&&Move(65535) is null);
        Check.True(Parse(new {requestId,revision="0",space=3},LocalGmCargoAction.Sort) is null);
        return Task.CompletedTask;
    }

    private static LocalGmOperatorService Service(LocalGmGameTests.Fixture f)
        =>new(Program.Work,new(["local"]),NullLogger<LocalGmOperatorService>.Instance,webExecutor:()=>f.Executor());

    private static async Task Http()
    {
        var f=await LocalGmGameTests.New("cargo-http");
        await f.Save(f.Account.Selected!,f.Assets with {Gold=500});
        Check.Equal(LocalGmStatus.Granted,(await f.Gm(new("//item 110 4",Guid.NewGuid().ToString("N")))).Result);
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        string root=Path.Combine(Program.Work,"cargo-http-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"GmWeb"));
        Directory.CreateDirectory(Path.Combine(root,"runtime"));
        string pvf=GmItemCatalogTests.Write("cargo-http-items");
        using var resources=new PvfResourceProvider(pvf);
        var policy=new LocalGmPolicy([]);
        using var operators=new LocalGmOperatorService(Program.Work,policy,NullLogger<LocalGmOperatorService>.Instance,
            webExecutor:()=>f.Executor(policy:policy));
        var web=new GmWebService(root,pvf,null,f.Path,operators,new LocalPvfItemTemplates(resources),
            new LocalGameplayRulesTests.QuestCatalog(),new CashAccountCargoTests.Catalog(),NullLogger<GmWebService>.Instance);
        string? url=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_URL");
        string? exposed=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL","http://127.0.0.1:0");
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC","0");
            await web.StartAsync(timeout.Token);
            var ready=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root,"runtime","gm-web.json")));
            var uri=new Uri(ready.GetProperty("url").GetString()!);
            Check.True(uri.IsLoopback);
            using var http=new HttpClient(new HttpClientHandler {UseProxy=false,AllowAutoRedirect=false})
                {BaseAddress=uri,Timeout=TimeSpan.FromSeconds(5)};
            const string path="/api/characters/1/cargo";
            Task<JsonElement> Read()=>http.GetFromJsonAsync<JsonElement>(path,timeout.Token);
            async Task<JsonElement> Post(string action,object body,HttpStatusCode status=HttpStatusCode.OK)
            {
                using var response=await http.PostAsJsonAsync(path+"/"+action,body,timeout.Token);
                string text=await response.Content.ReadAsStringAsync(timeout.Token);
                Check.True(response.StatusCode==status,$"Expected {status}, received {response.StatusCode} {text}");
                return JsonSerializer.Deserialize<JsonElement>(text);
            }
            var before=await Read();
            Check.True(before.GetProperty("editable").GetBoolean());
            Check.Equal(240,before.GetProperty("maximumCapacity").GetInt32());
            var open=new {space=12,capacity=8,revision=before.GetProperty("revision"),requestId=Guid.NewGuid()};
            using(var denied=await http.PostAsJsonAsync(path+"/capacity",open,timeout.Token))
                Check.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
            http.DefaultRequestHeaders.Add("Origin",uri.GetLeftPart(UriPartial.Authority));
            http.DefaultRequestHeaders.Add("X-GM-Request","1");
            Check.True((await Post("capacity",open)).GetProperty("detail").GetProperty("created").GetBoolean());
            var bank=await Read();
            var payment=new {requestId=Guid.NewGuid(),deposit=true,amount=75,
                revision=bank.GetProperty("revision"),characterRevision=bank.GetProperty("characterRevision")};
            Check.Equal(425L,(await Post("gold",payment)).GetProperty("detail").GetProperty("characterGold").GetProperty("after").GetInt64());
            Check.True((await Post("gold",payment)).GetProperty("replay").GetBoolean());
            var stale=await Post("gold",payment with {requestId=Guid.NewGuid()},HttpStatusCode.Conflict);
            Check.Equal("gm_revision_changed",stale.GetProperty("reason").GetString());
            var paid=await Read();
            Check.Equal(75L,paid.GetProperty("accountGold").GetInt64());
            await Post("gold",payment with {deposit=false,requestId=Guid.NewGuid(),revision=paid.GetProperty("revision"),
                characterRevision=paid.GetProperty("characterRevision")});
            var current=await Read();
            Check.Equal(500L,current.GetProperty("characterGold").GetInt64());
            Check.Equal(0L,current.GetProperty("accountGold").GetInt64());
            await Post("move",new {requestId=Guid.NewGuid(),revision=current.GetProperty("revision"),
                characterRevision=current.GetProperty("characterRevision"),
                move=new {bag=0,slot=f.Assets.Items.Single().Slot,item=110,count=0,otherBag=12,otherSlot=-1,otherItem=0}});
            var stored=await Read();
            Check.Equal("Healing potion",stored.GetProperty("items")[0].GetProperty("name").GetString());
            await Post("sort",new {space=12,requestId=Guid.NewGuid(),revision=stored.GetProperty("revision")});
            Check.Equal(stored.GetProperty("revision").GetString(),(await Read()).GetProperty("revision").GetString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL",url);
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC",exposed);
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await web.StopAsync(stop.Token);
        }
    }

    private static LocalGmCargoCommand Intent(LocalAssetsSnapshot assets,LocalGmCargoAction action,byte space=12)
        =>new("local",assets.CharacterId,Guid.NewGuid(),action,space==2?assets.Revision:assets.AccountRevision,space,
            action is LocalGmCargoAction.Gold or LocalGmCargoAction.Move?assets.Revision:null)
            {Definition=new CashAccountCargoTests.Catalog().AccountCargo};

    private static async Task<LocalAssetsSnapshot> Confirm(LocalGmOperatorService web,LocalGmCargoCommand command,
        LocalGmStatus expected=LocalGmStatus.Granted)
    {
        var (first,read)=await web.RunWebCargoAsync(command,default);
        Check.True(first.Result==expected,$"Expected {expected}, received {first.Status} {first.Reason}");
        Check.True(read is {Result:LocalGmStatus.Replay,Assets:not null});
        return read!.Assets!;
    }

    private static async Task<LocalAssetsSnapshot> Reopen(LocalGmGameTests.Fixture f)
    {
        var store=new SqliteStateStore(f.Path);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(f.Account,f.Account with
            {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
        {select.Commit();f.Account=select.Proposed;}
        return await store.ReadAssetsAsync(f.Account,default);
    }

    private static async Task Gold()
    {
        var f=await LocalGmGameTests.New("cargo-gold");
        await f.Save(f.Account.Selected!,f.Assets with {Gold=500});
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using var web=Service(f);
        async Task Reject(LocalGmCargoCommand command)
        {
            var result=await web.RunWebCargoAsync(command,default);
            Check.Equal(LocalGmStatus.Rejected,result.First.Result);
            Check.True(result.Read is null);
        }
        var capacity=Intent(f.Assets,LocalGmCargoAction.Capacity);
        await Reject(capacity with {Capacity=7});
        var open=await Confirm(web,capacity with {Capacity=8});
        Check.Equal((ushort)8,open.AccountCargoCapacity);
        Check.Equal(500L,open.Gold);Check.Equal(f.Assets.Cera,open.Cera);
        await Reject(Intent(open,LocalGmCargoAction.Capacity) with {Capacity=1});
        var personal=await Confirm(web,Intent(open,LocalGmCargoAction.Capacity,2) with {Capacity=264});
        Check.Equal((ushort)264,personal.PersonalCargoCapacity);
        Check.Equal(open.AccountRevision,personal.AccountRevision);
        var deposit=Intent(personal,LocalGmCargoAction.Gold) with {Amount=123,Deposit=true};
        await Reject(deposit with {Amount=501});
        await Reject(deposit with {CharacterRevision=open.Revision});
        var paid=await Confirm(web,deposit);
        Check.Equal(377L,paid.Gold);Check.Equal(123L,paid.AccountCargoGold);
        Check.Equal(personal.AccountRevision+1,paid.AccountRevision);
        await Reject(deposit with {Amount=122});
        await Reject(deposit with {OperationId=Guid.NewGuid()});
        await Reject(Intent(paid,LocalGmCargoAction.Gold) with {Amount=124});
        var final=await Confirm(web,Intent(paid,LocalGmCargoAction.Gold) with {Amount=23});
        Check.Equal(400L,final.Gold);Check.Equal(100L,final.AccountCargoGold);
        var cold=await Reopen(f);
        Check.True(LocalItemRules.SameAssets(final,cold));
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var replay=await Confirm(web,deposit,LocalGmStatus.Replay);
        Check.Equal(final.Revision,replay.Revision);Check.True(LocalItemRules.SameAssets(final,replay));
        Check.Equal(123L,LocalGmCargoRules.ReadResult(deposit,replay).VaultAfter);
    }

    private static async Task Inventory()
    {
        var f=await LocalGmGameTests.New("cargo-move");
        Check.Equal(LocalGmStatus.Granted,(await f.Gm(new("//item 110 4",Guid.NewGuid().ToString("N")))).Result);
        var original=f.Assets.Items.Single();
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using var web=Service(f);
        var assets=await Confirm(web,Intent(f.Assets,LocalGmCargoAction.Capacity) with {Capacity=8});
        LocalGmCargoCommand Move(LocalItemAsset row,byte to,ushort slot=ushort.MaxValue,uint count=0)
            =>Intent(assets,LocalGmCargoAction.Move) with {Move=new(0,row.Location,row.Slot,row.Template.TemplateId,
                count,to,slot,0,0,uint.MaxValue,0,0)};
        Check.Equal(LocalGmStatus.Rejected,(await web.RunWebCargoAsync(Move(original,2),default)).First.Result);
        assets=await Confirm(web,Move(original,12));
        var stored=assets.Items.Single();
        Check.Equal(original.InstanceId,stored.InstanceId);Check.Equal((byte)12,stored.Location);
        assets=await Confirm(web,Move(stored,12,5,2));
        Check.Equal(2,assets.Items.Length);
        Check.Equal(2,assets.Items.Select(x=>x.InstanceId).Distinct().Count());
        Check.True(assets.Items.All(x=>x.Count==2&&x.InstanceId!=Guid.Empty));
        var sorted=Intent(assets,LocalGmCargoAction.Sort);
        assets=await Confirm(web,sorted);
        Check.True(assets.Items.Select(x=>x.Slot).Order().SequenceEqual(new ushort[]{0,1}));
        var noop=await web.RunWebCargoAsync(Intent(assets,LocalGmCargoAction.Sort),default);
        Check.Equal(LocalGmStatus.Unchanged,noop.First.Result);Check.True(noop.Read is null);
        assets=await Confirm(web,Move(assets.Items.Single(x=>x.Slot==1),2));
        assets=await Confirm(web,Move(assets.Items.Single(x=>x.Location==2),12));
        Check.Equal(original.InstanceId,assets.Items.Single().InstanceId);
        assets=await Confirm(web,Move(assets.Items.Single(),0));
        var cold=await Reopen(f);
        Check.True(LocalItemRules.SameAssets(assets,cold));Check.True(LocalItemRules.SameQuantities(f.Assets,cold));
        Check.Equal(original.InstanceId,cold.Items.Single().InstanceId);
        var storedWithGap=LocalAssetsRules.PlanContainerMove(f.Account,cold,
            new(1,0,cold.Items.Single().Slot,110,0,2,3,0,0,uint.MaxValue,0,0)).Next;
        using(var write=await f.Store.PrepareAssetsAsync(f.Account,cold,storedWithGap,default))
        {write.Commit();f.Account=write.ProposedAccount;assets=write.ProposedAssets;}
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var compacted=await Confirm(web,Intent(assets,LocalGmCargoAction.Sort,2));
        Check.Equal(assets.AccountRevision,compacted.AccountRevision);
        Check.True(compacted.Items.Single() is {Location:2,Slot:0,Count:4});
        Check.Equal(original.InstanceId,compacted.Items.Single().InstanceId);
    }

    private static async Task Roster()
    {
        var f=await LocalGmGameTests.New("cargo-roster");
        await f.Save(f.Account.Selected!,f.Assets with {Gold=90});
        var capacity=Intent(f.Assets,LocalGmCargoAction.Capacity) with {Capacity=1};
        var executor=f.Executor();
        async Task<LocalGmOutcome> Apply(LocalGmCargoCommand command,CommandContext context)
            =>((LocalGmWebValueOutcome)f.Apply(await executor.ExecuteAsync(new LocalGmWebValueCommand(command),context,default)).Outcome!).Target;
        Check.Equal(LocalGmStatus.LeaseLost,(await Apply(capacity,f.Context)).Result); // 当前角色走在线会话，不走名单通道
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with
            {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {write.Commit();f.Account=write.Proposed;}
        CommandContext Roster()=>new(f.Account.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account)));
        var opened=await Apply(capacity,Roster());
        Check.Equal(LocalGmStatus.Granted,opened.Result);
        Check.True(f.Account.Selected==null&&f.Account.Phase==LocalEntryPhase.CharacterList);
        var deposit=Intent(opened.Assets!,LocalGmCargoAction.Gold) with {Amount=25,Deposit=true};
        void Sql(string sql)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString());
            db.Open();using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();
        }
        Sql("CREATE TRIGGER fail_cargo BEFORE UPDATE OF cargo_gold ON local_entry_accounts BEGIN SELECT RAISE(ABORT,'rollback'); END;");
        Check.Equal(LocalGmStatus.PersistenceFailure,(await Apply(deposit,Roster())).Result);
        Check.Equal(0L,f.Account.AccountCargoGold);
        Sql("DROP TRIGGER fail_cargo");
        var saved=await Apply(deposit,Roster());
        Check.Equal(LocalGmStatus.Granted,saved.Result);
        Check.Equal(25L,f.Account.AccountCargoGold);Check.Equal(65L,saved.Assets!.Gold);
        Check.True(f.Account.Selected==null&&f.Account.Phase==LocalEntryPhase.CharacterList);
        Check.Equal(LocalGmStatus.Replay,(await Apply(deposit,Roster())).Result);
    }
}
