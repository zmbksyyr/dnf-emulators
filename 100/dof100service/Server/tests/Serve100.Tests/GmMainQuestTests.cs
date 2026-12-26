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

internal static class GmMainQuestTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM main quests include current level and preserve branch, collisions and ordinary skip bounds",Rules);
        yield return("GM main quests at 100 finish only eligible area chains without changing prior choices",Areas);
        yield return("GM main quests roster owner and players rollback, replay and native flags",Roster);
        yield return("GM main quests HTTP capability, preview, stale rejection, commit and exact replay",Http);
    }

    private static readonly LocalPastQuestDefinition Root=new(100,2,-1,-1,-1,true,0,[],[],[],[],[],[],new string('A',64));
    private sealed class Catalog : ILocalQuestCatalog,ILocalPastQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All {get;init;}=[];
        public LocalQuestDefinition? Get(ushort id)=>All.FirstOrDefault(q=>q.Id==id);
        public uint ExperienceReward(LocalQuestDefinition q,byte level)=>throw new Exception("GM skip cannot issue rewards");
        public ImmutableArray<LocalPastQuestDefinition> PastQuests {get;init;}=
        [
            Root with {Id=99,Level=17,Required=[[100]],Children=[101]},
            Root,Root with {Id=101,Epic=false,Parent=99},
            Root with {Id=102,Level=18},Root with {Id=103,Job=1},
            Root with {Id=104,Required=[[999]]},Root with {Id=105,Collisions=[100]},
            Root with {Id=106,Children=[998]},Root with {Id=107,Targets=[new(0,1,1)]},
            Root with {Id=108,NonTargets=[new(0,0,0)]}
        ];
    }

    private static Task Areas()
    {
        LocalQuestDefinition Gate(ushort id,ushort previous,string grade="episode")=>new(id,LocalQuestKind.MeetNpc,-1,[28],
            Root.Hash,95,255,-1,-1,-1,grade,0,previous==0?[]:[[previous]],[],[],[],[],[],[],[],null);
        var catalog=new Catalog {PastQuests=[Root with {Id=12122,Level=95}],All=[
            Gate(12196,12122),Gate(12168,12196),Gate(12169,12168),Gate(12170,12169),Gate(12171,12170),Gate(12172,12171),
            Gate(12173,12122),Gate(12174,12173),Gate(12175,12174),Gate(12176,12175),Gate(12177,12176),
            Gate(8717,0,"side"),Gate(8718,8717,"side"),Gate(8719,8718,"side"),Gate(8720,8719,"side"),Gate(8721,8720,"side"),
            Gate(8672,0,"side"),Gate(8681,0,"side"),Gate(8682,8681,"side"),Gate(8925,6211,"mission"),Gate(8935,8925,"side"),
            Gate(6069,0),Gate(6070,6069),Gate(6071,6070),Gate(12185,12143,"side"),Gate(8927,3156,"side"),
            Gate(10100,0,"side"),Gate(6225,0)]};
        var active=new LocalActiveQuest(Root.Hash,[1],ImmutableHashSet<string>.Empty);
        var profile=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with {
            Cleared=LocalQuestState.Empty.Cleared.Add(3156,1).Add(12143,1).Add(555,2).Add(10100,1).Add(6211,1),
            Active=LocalQuestState.Empty.Active.Add(12173,active).Add(12196,active).Add(6225,active)}};
        var plan=LocalGmMainQuests.Plan(catalog,0,100,profile);
        Check.True(plan.Ids.SequenceEqual(new ushort[]{6069,6070,6071,8672,8681,8682,8717,8718,8719,8720,8721,8925,8927,8935,12122,12168,12169,12170,12171,12172,
            12173,12174,12175,12176,12177,12185,12196}));
        Check.True(plan.State.Active.Count==1&&plan.State.Active[6225]==active);
        Check.True(profile.Quests.Cleared.All(row=>plan.State.Cleared[row.Key]==row.Value));
        Check.Equal(0,LocalGmMainQuests.Plan(catalog,0,100,profile with {Quests=plan.State}).Ids.Length);
        Check.True(LocalGmMainQuests.Plan(catalog,0,99,profile).Ids.SequenceEqual(new ushort[]{12122}));
        var gated=LocalGmMainQuests.Plan(catalog,0,100,profile with {Quests=LocalQuestState.Empty});
        Check.True(gated.State.Cleared.ContainsKey(8672)&&!gated.State.Cleared.ContainsKey(8925)&&!gated.State.Cleared.ContainsKey(8935));
        Check.True(gated.Ids.Contains((ushort)10100)&&!gated.State.Cleared.ContainsKey(12185)&&!gated.State.Cleared.ContainsKey(8927));
        return Task.CompletedTask;
    }

    private static async Task<LocalGmGameTests.Fixture> Prepare()
    {
        var f=await LocalGmGameTests.New("main-quests");
        await f.Save(f.Account.Selected! with {Level=17},f.Assets with {Gold=123});
        return f;
    }

    private static async Task Rules()
    {
        var f=await Prepare();
        var c=f.Account.Selected!;
        var catalog=new Catalog();
        var ordinary=LocalPastQuestsRules.Complete(c,catalog.PastQuests,default);
        Check.True(ordinary.Gameplay.Quests.Cleared.Keys.SequenceEqual(new ushort[]{100}));
        var active=new LocalActiveQuest(Root.Hash,[0],ImmutableHashSet<string>.Empty,Answer:1);
        var state=LocalQuestState.Empty with {Active=LocalQuestState.Empty.Active.Add(110,active).Add(111,active)};
        var profile=c.Gameplay with {Quests=state};
        var branching=new Catalog{PastQuests=[Root with {Id=110,QuestionChoices=2},
            Root with {Id=112,Answers=[(110,1)]},Root with {Id=113,Answers=[(110,0)]},
            Root with {Id=114,Collisions=[111]}]};
        var plan=LocalGmMainQuests.Plan(branching,0,2,profile);
        Check.True(plan.Ids.SequenceEqual(new ushort[]{110,112}));
        Check.Equal((byte)2,plan.State.Cleared[110]);
        Check.True(!plan.State.Active.ContainsKey(110)&&plan.State.Active[111]==active);
        Check.True(profile.Quests.Active.Count==2&&profile.Quests.Cleared.IsEmpty);
        Check.True(LocalGmMainQuests.Plan(catalog,0,1,profile).Ids.Length==0);
        Check.True(LocalGmMainQuests.Plan(catalog,0,17,profile with {Initialized=false}).Ids.Length==0);
        Check.True(LocalGmMainQuests.Plan(catalog,0,17,profile).Ids.SequenceEqual(new ushort[]{99,100,101}));
        var story=Root with {Id=6875,Level=50,Required=[[3356]],Targets=[new(15,1,1)],Collisions=[6876],
            Hash="DA171365763CEFA70A3E7318B3E1A32A487525A3501BCDD23CB0FD994D77A78C"};
        var gun=new Catalog{PastQuests=[Root with {Id=3356},story,Root with {Id=3427,Level=50,Required=[[6875]]}]};
        foreach(byte stage in new byte[]{0x21,0x31})
        {
            var awakened=c.Gameplay with {Progression=c.Gameplay.Progression with {GrowType=stage}};
            var completed=LocalGmMainQuests.Plan(gun,15,100,awakened);
            Check.True(completed.Ids.SequenceEqual(new ushort[]{3356,3427,6875}));
            Check.Equal(stage,awakened.Progression.GrowType);
            var normal=LocalPastQuestsRules.Complete(c with {Job=15,Level=100,Gameplay=awakened},gun.PastQuests,default);
            Check.True(normal.Gameplay.Quests.Cleared.Keys.SequenceEqual(new ushort[]{3356}));
            foreach(byte job in new byte[]{0,9,10})
                Check.True(LocalGmMainQuests.Plan(gun,job,100,awakened).Ids.SequenceEqual(new ushort[]{3356}));
            var conflict=awakened with {Quests=state with {Cleared=state.Cleared.Add(6876,1)}};
            Check.True(LocalGmMainQuests.Plan(gun,15,100,conflict).Ids.SequenceEqual(new ushort[]{3356}));
            var altered=new Catalog{PastQuests=gun.PastQuests.SetItem(1,story with {Hash=Root.Hash})};
            Check.True(LocalGmMainQuests.Plan(altered,15,100,awakened).Ids.SequenceEqual(new ushort[]{3356}));
        }
        Check.True(LocalGmMainQuests.Plan(gun,15,100,c.Gameplay with
            {Progression=c.Gameplay.Progression with {GrowType=1}}).Ids.SequenceEqual(new ushort[]{3356}));
    }

    private static async Task Roster()
    {
        var f=await Prepare();
        string path=Path.Combine(Program.Work,"main-quests-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,f.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default))
        {login.Commit();f.Account=login.Proposed;}
        using(var save=await store.PrepareSaveAsync(f.Account,f.Account with
            {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
        {save.Commit();f.Account=save.Proposed;}
        f.Path=path;f.Store=store;f.Assets=await store.ReadAssetsAsync(f.Account,default);
        var executor=f.Executor(new Catalog());
        var character=f.Account.Selected!;
        var command=new LocalGmMainQuestCommand(f.Account.Account,character.Id,character.Revision,Guid.NewGuid());
        async Task<LocalGmOutcome> Run()
        {
            var context=new CommandContext(f.Account.OwnerGuid,new(true,0,null,
                ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account)));
            var effect=await executor.ExecuteAsync(new LocalGmWebValueCommand(command),context,default);
            return ((LocalGmWebValueOutcome)f.Apply(effect).Outcome!).Target;
        }
        Check.Equal(LocalGmStatus.LeaseLost,(await Run()).Result); // 当前角色走在线会话，不走名单通道
        using(var roster=await store.PrepareSaveAsync(f.Account,f.Account with
            {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {roster.Commit();f.Account=roster.Proposed;}
        object? Sql(string text)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder
                {DataSource=path,Pooling=false,Mode=SqliteOpenMode.ReadWrite}.ToString());
            db.Open();using var sql=db.CreateCommand();sql.CommandText=text;return sql.ExecuteScalar();
        }
        const string query="SELECT state_json FROM native_quests";
        var before=Sql(query);
        Sql("CREATE TRIGGER fail_main_quests BEFORE UPDATE ON native_quests BEGIN SELECT RAISE(ABORT,'rollback'); END");
        Check.Equal(LocalGmStatus.PersistenceFailure,(await Run()).Result);
        Check.Equal(before,Sql(query));Check.True(f.Account.Characters.Single().Gameplay.Quests.Cleared.IsEmpty);
        Sql("DROP TRIGGER fail_main_quests");
        var saved=await Run();
        Check.True(saved.Result==LocalGmStatus.Granted,saved.Reason??saved.Status);
        Check.Equal(3u,saved.Count);Check.Equal(123L,saved.Assets!.Gold);
        Check.True(f.Account.Selected==null&&f.Account.Phase==LocalEntryPhase.CharacterList);
        var changed=f.Account.Characters.Single();
        Check.Equal(character.Revision+1,changed.Revision);
        Check.Equal(character.Gameplay.Progression,changed.Gameplay.Progression);
        Check.True(changed.Gameplay.Quests.Cleared.Keys.Order().SequenceEqual(new ushort[]{99,100,101}));
        var json=JsonSerializer.Deserialize<JsonElement>((string)Sql(query)!);
        Check.True(json.GetProperty("Completed").EnumerateArray().Select(x=>x.GetUInt16()).SequenceEqual(new ushort[]{99,100,101}));
        Check.Equal(LocalGmStatus.Replay,(await Run()).Result);
        Check.Equal(changed.Revision,f.Account.Characters.Single().Revision);
    }

    private static async Task Http()
    {
        var f=await Prepare();
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var gate=LocalQuestCatalog.Parse(8935,LocalGameplayRulesTests.MeetNpc+
            "[name]\n`[伊希斯攻坚战]前往夜之摩天楼`\n[pre required quest]\n8925\n[/pre required quest]\n");
        var catalog=new Catalog{All=[gate,gate with {Id=100,Name="主线",Required=[]},gate with {Id=888,UnsupportedReason="unsupported"}]};
        using var operators=new LocalGmOperatorService(Program.Work,new(["local"]),NullLogger<LocalGmOperatorService>.Instance,
            webExecutor:()=>f.Executor(catalog));
        string root=Path.Combine(Program.Work,"main-quests-web-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"GmWeb"));
        Directory.CreateDirectory(Path.Combine(root,"runtime"));
        string pvf=GmItemCatalogTests.Write("main-quests-items");
        using var resources=new PvfResourceProvider(pvf);
        var web=new GmWebService(root,pvf,null,f.Path,operators,new LocalPvfItemTemplates(resources),catalog,
            new CashAccountCargoTests.Catalog(),NullLogger<GmWebService>.Instance);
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
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=uri};
            var caps=await http.GetFromJsonAsync<JsonElement>("api/capabilities",timeout.Token);
            Check.True(caps.GetProperty("items").EnumerateArray().Single(x=>x.GetProperty("key").GetString()=="quest.complete")
                .GetProperty("implemented").GetBoolean());
            Task<JsonElement> Preview()=>http.GetFromJsonAsync<JsonElement>("api/characters/1/progress",timeout.Token);
            async Task<JsonElement> Post(object body,HttpStatusCode expected=HttpStatusCode.OK)
            {
                using var response=await http.PostAsJsonAsync("api/characters/1/complete-quests",body,timeout.Token);
                string text=await response.Content.ReadAsStringAsync(timeout.Token);
                Check.True(response.StatusCode==expected,text);
                return JsonSerializer.Deserialize<JsonElement>(text);
            }
            var preview=await Preview();
            Task<JsonElement> QuestList()=>http.GetFromJsonAsync<JsonElement>("api/characters/1/quests",timeout.Token);
            var listed=(await QuestList()).GetProperty("quests").EnumerateArray().ToArray();
            var available=listed.Single(row=>row.GetProperty("questId").GetInt32()==8935);
            Check.Equal("available",available.GetProperty("status").GetString());
            Check.Equal("[伊希斯攻坚战]前往夜之摩天楼",available.GetProperty("name").GetString());
            Check.Equal("[8925]",available.GetProperty("prerequisites").GetRawText());
            Check.True(!listed.Any(row=>row.GetProperty("questId").GetInt32()==888));
            Check.Equal(3,preview.GetProperty("questCount").GetInt32());
            Check.Equal("[99,100,101]",preview.GetProperty("questIds").GetRawText());
            var op=new {revision=preview.GetProperty("revision").GetString(),requestId=Guid.NewGuid()};
            http.DefaultRequestHeaders.Add("Origin",uri.GetLeftPart(UriPartial.Authority));
            http.DefaultRequestHeaders.Add("X-GM-Request","1");
            await Post(new {op.revision,op.requestId,questIds=new[]{999}},HttpStatusCode.BadRequest);
            await Post(op with {revision="999999"},HttpStatusCode.Conflict);
            Check.Equal(3,(await Post(op)).GetProperty("questCount").GetInt32());
            Check.True((await Post(op)).GetProperty("replay").GetBoolean());
            var after=await Preview();
            var completed=(await QuestList()).GetProperty("quests").EnumerateArray().Single(row=>row.GetProperty("questId").GetInt32()==100);
            Check.Equal("completed",completed.GetProperty("status").GetString());
            Check.Equal("主线",completed.GetProperty("name").GetString());
            Check.Equal(0,after.GetProperty("questCount").GetInt32());
            Check.Equal(preview.GetProperty("gold").GetInt64(),after.GetProperty("gold").GetInt64());
            await Post(op with {requestId=Guid.NewGuid()},HttpStatusCode.Conflict);
            await Post(op with {revision=after.GetProperty("revision").GetString()},HttpStatusCode.Conflict);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL",url);
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC",exposed);
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await web.StopAsync(stop.Token);
        }
    }
}
