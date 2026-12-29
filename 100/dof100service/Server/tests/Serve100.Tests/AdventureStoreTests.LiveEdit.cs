using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    public static IEnumerable<(string,Func<Task>)> LiveEditCases()
    {
        yield return("GM live edits change an online account in place, reject bad values and apply offline too",LiveValues);
        yield return("Adventure group name is checked, confirmed once and prompts only unnamed accounts",AdventureNaming);
    }

    private sealed record SeedLive(LocalGmGameTests.Fixture Fixture):SessionCommand;
    private sealed class LiveBootstrap:ICommandExecutor
    {
        private ICommandExecutor? inner;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not SeedLive seed)return inner!.ExecuteAsync(command,context,token);
            inner=seed.Fixture.Executor();
            return ValueTask.FromResult(new CommandEffect("Seed",new LocalGmOutcome(LocalGmStatus.Granted,seed.Fixture.Account,seed.Fixture.Assets,Apply:true)));
        }
    }
    private sealed class LiveFate:ILocalFateCatalog{public LocalFateDefinition? Definition {get;}=FateRulesTests.Definition();}

    private static async Task LiveValues()
    {
        var s=await Create("live");
        var f=s.Fixture;
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        f.Store=SqliteStateStore.OpenPlayers(f.Path,Program.Root); // 原生表改动要用真实资源重建读模型
        await f.Store.InitializeLocalEntryAsync(default);
        await using var owner=new GameSession(8,new LiveBootstrap());
        using(var login=await f.Store.PrepareLoginAsync(owner.Id,default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with
            {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default)){select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        await owner.SubmitAsync(new SeedLive(f));
        using var operators=new LocalGmOperatorService(Program.Work,new(["local"]),NullLogger<LocalGmOperatorService>.Instance,
            webExecutor:()=>f.Executor());
        operators.Register(owner);
        string root=Path.Combine(Program.Work,"live-web-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"GmWeb"));
        Directory.CreateDirectory(Path.Combine(root,"runtime"));
        string pvf=GmItemCatalogTests.Write("live-items");
        using var resources=new PvfResourceProvider(pvf);
        var fate=new LiveFate();
        var web=new GmWebService(root,pvf,null,f.Path,operators,new LocalPvfItemTemplates(resources),new LocalGameplayRulesTests.QuestCatalog(),
            new CashAccountCargoTests.Catalog(),NullLogger<GmWebService>.Instance,f.Store,fates:fate){AdventureRules=Rules with {Shop=[new(0,10303908,1,10,2,null!)]}};
        string? url=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_URL"),exposed=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC");
        try
        {
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL","http://127.0.0.1:0");
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC","0");
            await web.StartAsync(default);
            var uri=new Uri(JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root,"runtime","gm-web.json"))).GetProperty("url").GetString()!);
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=uri};
            http.DefaultRequestHeaders.Add("Origin",uri.GetLeftPart(UriPartial.Authority));
            http.DefaultRequestHeaders.Add("X-GM-Request","1");
            async Task<JsonElement> Read()=>await http.GetFromJsonAsync<JsonElement>("api/characters/1/save-values");
            async Task<object?> Value(string key)
            {
                foreach(var g in (await Read()).GetProperty("groups").EnumerateArray())
                    foreach(var row in g.GetProperty("fields").EnumerateArray())
                        if(row.GetProperty("key").GetString()==key)return row.GetProperty("value").ToString();
                return null;
            }
            async Task<JsonElement> Post(string path,object body,HttpStatusCode expected=HttpStatusCode.OK)
            {
                using var response=await http.PostAsJsonAsync("api/characters/1/"+path,body);
                string text=await response.Content.ReadAsStringAsync();
                Check.True(response.StatusCode==expected,path+": "+text);
                return JsonSerializer.Deserialize<JsonElement>(text);
            }
            Task<JsonElement> Save(HttpStatusCode expected,params (string Key,object Value)[] rows)
                =>Post("save-values",new{changes=rows.Select(r=>new{key=r.Key,value=r.Value})},expected);

            int cost=fate.Definition!.Blessings[0].Cost;
            var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var saved=await Save(HttpStatusCode.OK,("wallet:mileage",54321),("wallet:cera",777),("character:gold",4242),
                ("fate:ArchangelPoints",cost*2),("fate:Blessings/0",2),("fate:Sins/0",1),
                ("adventure:name","测试团"),("adventure:level",3),("doc:adventure_expedition:/Honor",12),
                ("doc:s9a1_aiolite_mining:/TotalOre",9000),("doc:s9a1_aiolite_mining:/UnitLevels/0/0",3),
                ("doc:wise_dnf_life:/Missions/2/Progress",1));
            Check.True(saved.GetProperty("live").GetBoolean());
            var live=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal((before.OwnerGuid,before.Epoch,before.Phase),(live.OwnerGuid,live.Epoch,live.Phase));
            Check.True(assets.Current(live));
            Check.Equal(54321L,assets.Mileage);Check.Equal(777L,live.Cera);Check.Equal(4242L,assets.Gold);
            Check.Equal(2,live.Selected!.Gameplay.Fate.Blessings[0]);Check.Equal(1,live.Selected.Gameplay.Fate.FullClears);
            var (profile,_)=await f.Store.ReadAdventureAsync(live,false,default);
            Check.Equal(("测试团",3,12u),(profile.Name,profile.Level,profile.Honor));
            var mining=await ((ILocalMiningStore)f.Store).ReadMiningAsync(live,default);
            Check.Equal((9000,(byte)3),(mining.TotalOre,mining.UnitLevels[0][0]));
            Check.Equal("1",await Value("doc:wise_dnf_life:/Missions/2/Progress"));
            // 在线会话仍可继续正常写入，说明内存与数据库版本一致。
            Check.Equal(LocalGmStatus.Granted,((LocalGmOutcome)(await owner.SubmitAsync(new LocalGmCommand("//item 110 2",Guid.NewGuid().ToString("N")))).Outcome!).Result);

            // 在线重置入场次数：会话里的凭证立即恢复，不用下线，之后还能正常写入。
            live=owner.Snapshot.Get<LocalAccountSnapshot>()!;assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            var today=LocalOculusEntryRules.Periods(DateTimeOffset.UtcNow);
            string admitted=$"evildom-entry:{today.Week}:{today.Day}:{Guid.NewGuid():N}";
            var entered=assets with {Receipts=assets.Receipts.Add(admitted,new(admitted,"mode=6","admitted"))};
            using(var entry=await f.Store.PrepareGameplayChangeAsync(live,assets,live.Selected!,entered,default))
            {
                entry.Commit();f.Account=entry.ProposedAccount;f.Assets=entry.ProposedAssets;
            }
            await owner.SubmitAsync(new SeedLive(f));
            Check.Equal((byte)0,LocalEvildomWarAdmission.Read(owner.Snapshot.Get<LocalAssetsSnapshot>()!,DateTimeOffset.UtcNow).Weekly);
            var quotas=await http.GetFromJsonAsync<JsonElement>("api/characters/1/dungeon-quotas");
            Check.True(quotas.GetProperty("quotas").EnumerateArray().Single(row=>row.GetProperty("key").GetString()=="weekly:evildomwar").GetProperty("weeklyUsed").GetInt32()==1);
            await Post("dungeon-quotas/reset",new{requestId=Guid.NewGuid(),revision=quotas.GetProperty("revision").GetString(),scope="keys",keys=new[]{"weekly:evildomwar"}});
            live=owner.Snapshot.Get<LocalAccountSnapshot>()!;assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.True(assets.Current(live)&&assets.Receipts.ContainsKey(admitted));
            Check.True(LocalEvildomWarAdmission.Read(assets,DateTimeOffset.UtcNow) is {Daily:1,Weekly:1});
            Check.Equal(LocalGmStatus.Granted,((LocalGmOutcome)(await owner.SubmitAsync(new LocalGmCommand("//item 110 2",Guid.NewGuid().ToString("N")))).Outcome!).Result);

            // 冒险团：能力、红宝石、佣兵、商店限购都能改，超过上限或拆开佣兵编号会被拒绝。
            await Save(HttpStatusCode.OK,("doc:adventure_arad:/Traits/2",3),("doc:adventure_arad:/S9A1RubyBalance",500),
                ("mercenary:6/0",true),("shop:0/10303908",2));
            live=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            (profile,_)=await f.Store.ReadAdventureAsync(live,false,default);
            Check.Equal((3,500,7,2u),(profile.Arad.Traits[2],profile.Mercenary.Rubies,profile.Mercenary.Summoned.Single().Id,profile.Purchases[10303908]));
            Check.Equal("True",await Value("mercenary:6/0"));
            await Save(HttpStatusCode.Conflict,("doc:adventure_arad:/Roles/0/Grade",2));
            await Save(HttpStatusCode.Conflict,("doc:adventure_arad:/Traits/0",41));
            await Save(HttpStatusCode.Conflict,("shop:0/10303908",3));
            await Save(HttpStatusCode.OK,("mercenary:6/0",false),("shop:0/10303908",0));
            Check.Equal("False",await Value("mercenary:6/0"));Check.Equal("0",await Value("shop:0/10303908"));
            var materials=LocalAdventureModule.Materials(assets,500);
            Check.True(Convert.ToHexString(materials).Contains("496A9D00F4010000"));

            // 任一项不合法时整批撤回。
            await Save(HttpStatusCode.Conflict,("wallet:mileage",1),("fate:Blessings/0",fate.Definition.Blessings[0].Maximum),("fate:ArchangelPoints",0));
            await Save(HttpStatusCode.Conflict,("doc:s9a1_aiolite_mining:/TotalOre",-1));
            await Save(HttpStatusCode.Conflict,("adventure:name","一二三四五六七八九"));
            await Save(HttpStatusCode.BadRequest,("wallet:owner",1));
            Check.Equal("54321",await Value("wallet:mileage"));Check.Equal("测试团",await Value("adventure:name"));

            // 原始表：改原生背包金币要同步到在线角色。
            var table=await http.GetFromJsonAsync<JsonElement>("api/characters/1/save-table?name=native_inventory");
            string row=table.GetProperty("rows")[0].GetProperty("id").GetString()!;
            var watch=System.Diagnostics.Stopwatch.StartNew();
            await Post("save-table",new{table="native_inventory",action="update",row,values=new{gold="5151"}});
            Console.WriteLine($"save-table refresh {watch.ElapsedMilliseconds} ms");
            Check.Equal(5151L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
            await Post("save-table",new{table="sqlite_schema",action="delete",row="1"},HttpStatusCode.Conflict);

            // 仓库和主线也走在线会话。
            var held=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            var (opened,_)=await operators.RunWebValueAsync(new LocalGmCargoCommand("local",1,Guid.NewGuid(),LocalGmCargoAction.Capacity,held.AccountRevision)
                {Capacity=8,Definition=new CashAccountCargoTests.Catalog().AccountCargo},default);
            Check.True(opened.Result==LocalGmStatus.Granted,opened.Reason??opened.Status);
            Check.Equal((ushort)8,owner.Snapshot.Get<LocalAssetsSnapshot>()!.AccountCargoCapacity);

            // 离线账号走同一接口。
            live=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            await owner.DisposeAsync();
            await f.Store.ReleaseOwnerAsync(live.OwnerGuid,default);
            Check.True(!(await Save(HttpStatusCode.OK,("wallet:mileage",60000),("adventure:experience",0))).GetProperty("live").GetBoolean());
            Check.Equal("60000",await Value("wallet:mileage"));Check.Equal("1",await Value("adventure:level"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL",url);
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC",exposed);
            await web.StopAsync(default);
        }
    }

    private static async Task AdventureNaming()
    {
        byte[] Body(string name)
        {
            var bytes=System.Text.Encoding.GetEncoding("GB18030").GetBytes(name);
            return [..BitConverter.GetBytes(bytes.Length),..bytes,..new byte[7]];
        }
        Check.Equal("测试团",LocalAdventurePackets.ReadName(Body("测试团")));
        Check.Bytes([0,0,0,0,1],LocalAdventurePackets.Name(""));
        Check.Bytes([1,..Body("测试团")[..10]],LocalAdventurePackets.NameReply(Body("测试团")));
        Check.True(!LocalAdventureName.Named("本地冒险团")&&!LocalAdventureName.Valid("一二三四五六七八九"));

        var s=await Create("naming");
        var f=s.Fixture;
        using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {list.Commit();f.Account=list.Proposed;}
        LocalAdventureNamePending? pending=null;
        async Task<LocalAdventureNameOutcome> Run(string? name,bool confirm=false)
        {
            var snapshot=new SessionSnapshot(true,0,null,System.Collections.Immutable.ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account));
            if(pending!=null)snapshot=snapshot with {Modules=snapshot.Modules!.Add(typeof(LocalAdventureNamePending),pending)};
            var outcome=(LocalAdventureNameOutcome)(await s.Executor.ExecuteAsync(new LocalAdventureNameCommand(name,confirm),new(f.Account.OwnerGuid,snapshot),default)).Outcome!;
            pending=outcome.Pending??pending;
            return outcome;
        }
        Check.True(!LocalAdventureName.Named((await Run(null)).Profile!.Name));
        Check.True(!(await Run("测试团",true)).Accepted);
        Check.True((await Run("测试团")).Accepted);
        Check.True(!(await Run("别的名",true)).Accepted);
        Check.Equal("本地冒险团",(string)Sql(s,"SELECT name FROM native_adventure_account")!);
        Check.True((await Run("测试团")).Accepted);
        var confirmed=await Run("测试团",true);
        Check.Equal("测试团",confirmed.Profile!.Name);
        // 选角界面没有选中角色：命名后的资料包角色编号为 0，不能被校验拒绝而断线。
        var roster=LocalAdventureModule.View(confirmed.Account with{Selected=null},confirmed.Profile,null);
        Check.Equal((ushort)0,roster.Actor);Check.True(LocalAdventurePackets.Profile(roster).Length>0);
        Check.Equal(LocalAdventureName.Today(Start),(long)Sql(s,"SELECT created FROM native_adventure_account")!);
        Check.True(!(await Run("新名字")).Accepted);
    }
}
