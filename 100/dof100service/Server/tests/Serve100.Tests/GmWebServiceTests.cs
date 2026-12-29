using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class GmWebServiceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in GmWebMailDeleteTests.Cases())yield return test;
        foreach(var test in GmWebItemTests.Cases())yield return test;
        foreach(var test in GmMarketTests.Cases())yield return test;
        yield return("GM web equipment types use canonical frontend codes",EquipmentTypes);
        yield return("GM web icon refresh replaces missing, memory and disk entries after a pack update",IconRefresh);
        yield return("GM web inventory categories follow native templates and dedicated containers",InventoryCategories);
        yield return("GM web privilege uses the account document for renewal, permanent and cancellation",Privilege);
        yield return("GM web advancement changes female slayer to awakened blade in players database",Advancement);
        yield return("GM web contracts merge legacy deadlines and persist gameplay services after login",Contracts);
        yield return("GM native live editor applies contracts in a dungeon, projects changes and persists offline",GmNativeLiveTests.Run);
        yield return("GM web catalog ranks exact and continuous matches before ordered Chinese names",CatalogSearch);
        yield return("GM web catalog keeps duplicate equipment names and distinguishes their jobs and origins",CatalogEquipment);
        yield return("GM web quest chain closures follow prerequisites dependencies and children",QuestClosures);
        yield return("GM web package job masks keep the all-jobs sentinel and single-job bits",PackageJobs);
        yield return("GM web item job labels convert to the frontend class mask",JobMasks);
        yield return("GM web CERA increment requires one bounded amount and replays unchanged across balance changes",CeraIncrement);
        yield return("GM web wallet and level results require confirmed readback and report online constraints",AdjustmentResults);
        yield return("GM web readiness follows database availability",WebReadiness);
        yield return("GM web skill reset in duel checks ownership and skill revision before refunding once",ResetSkills);
        yield return("GM web keeps exact native UID and CID separate from local operations and ignores stale mappings",NativeIdentity);
        yield return("GM web mail broadcast selects online all or first slot per account",MailBroadcastTargets);
        yield return("GM web mail broadcast derives stable per-character operations and parses grant bodies",MailBroadcastRequests);
    }

    private static Task MailBroadcastTargets()
    {
        GmWebService.BroadcastTarget[] targets=
        [
            new(9,"acct-a","甲二",2,false),
            new(3,"acct-b","乙一",1,true),
            new(4,"acct-b","乙零",0,false),
            new(1,"acct-a","甲零",0,true),
            new(7,"acct-c","丙零",0,false),
        ];
        Check.Equal("1,3",string.Join(",",GmWebService.SelectBroadcastTargets(targets,"online").Select(t=>t.Id)));
        Check.Equal("1,4,7,3,9",string.Join(",",GmWebService.SelectBroadcastTargets(targets,"all").Select(t=>t.Id)));
        // 按账号发送取每个账号角色位最小的角色，而不是角色号最小的。
        Check.Equal("1,4,7",string.Join(",",GmWebService.SelectBroadcastTargets(targets,"accounts").Select(t=>t.Id)));
        Check.Equal(0,GmWebService.SelectBroadcastTargets(targets,"current").Length);
        Check.Equal(0,GmWebService.SelectBroadcastTargets(targets,"unknown").Length);
        return Task.CompletedTask;
    }

    private static Task MailBroadcastRequests()
    {
        var request=Guid.NewGuid();
        var first=GmWebService.BroadcastOperation(request,17);
        Check.True(first!=Guid.Empty);
        Check.Equal(first,GmWebService.BroadcastOperation(request,17));
        Check.True(first!=GmWebService.BroadcastOperation(request,18));
        Check.True(first!=GmWebService.BroadcastOperation(Guid.NewGuid(),17));
        var stack=JsonSerializer.SerializeToElement(new {itemId=110,count=3});
        Check.True(GmWebService.ParseMailGrant(stack,out var parsed) is null);
        Check.Equal(110L,parsed.ItemId);Check.Equal(3L,parsed.Count);
        Check.True(parsed is {Reinforcement:0,Forging:0,Amplification:0});
        Check.Equal(1L,ParseMailGrantResult(JsonSerializer.SerializeToElement(new {itemId=110})).Count);
        var gear=JsonSerializer.SerializeToElement(new {itemId=120,count=1,equipment=new {upgradeLevel=5,forgingLevel=2,amplifyType=3}});
        Check.True(GmWebService.ParseMailGrant(gear,out var upgraded) is null);
        Check.True(upgraded is {ItemId:120,Count:1,Reinforcement:5,Forging:2,Amplification:3});
        foreach(var invalid in new object[]
        {
            new {itemId=0,count=1},new {itemId=110,count=0},new {itemId=110,count=1_000_001},
            new {itemId=4294967296L,count=1},new {itemId=110,count=1,equipment=new {upgradeLevel=32}},
            new {itemId=110,count=1,equipment=new {forgingLevel=9}},new {itemId=110,count=1,equipment=new {amplifyType=5}}
        })
        {
            var body=JsonSerializer.SerializeToElement(invalid);
            Check.True(GmWebService.ParseMailGrant(body,out _) is not null,invalid.ToString()??"");
        }
        return Task.CompletedTask;
    }

    private static GmWebService.MailGrantRequest ParseMailGrantResult(JsonElement body)
    {
        Check.True(GmWebService.ParseMailGrant(body,out var parsed) is null);
        return parsed;
    }

    private static Task InventoryCategories()
    {
        const int stack=(int)LocalItemKind.Stackable;
        foreach(int list in new[]{0,2,12})
        {
            Check.Equal("装备",GmWebService.Category(list,(int)LocalItemKind.Weapon));
            Check.Equal("消耗品",GmWebService.Category(list,stack,65));
            Check.Equal("材料",GmWebService.Category(list,stack,121));
            Check.Equal("任务",GmWebService.Category(list,stack,177));
            Check.Equal("副职业材料",GmWebService.Category(list,stack,233));
            Check.Equal("徽章",GmWebService.Category(list,stack,289));
        }
        Check.Equal("活动收藏",GmWebService.Category(44,stack,121));
        Check.Equal("账号共用",GmWebService.Category(45,stack,121));
        return Task.CompletedTask;
    }

    private static Task NativeIdentity()
    {
        using var db=new SqliteConnection("Data Source=:memory:");
        db.Open();
        using var command=db.CreateCommand();
        command.CommandText="""
            CREATE TABLE local_entry_accounts(account TEXT,cera INTEGER,asset_revision INTEGER);
            CREATE TABLE local_entry_characters(id INTEGER,account TEXT,name TEXT,job INTEGER,level INTEGER,gold INTEGER,
                coin INTEGER,revision INTEGER,gameplay_json TEXT);
            INSERT INTO local_entry_accounts VALUES('second',1,2),('first',2,3);
            INSERT INTO local_entry_characters VALUES
                (7,'second','A',0,1,0,0,0,'{}'),(8,'first','B',0,1,0,0,0,'{}'),(9,'first','C',0,1,0,0,0,'{}');
            """;
        command.ExecuteNonQuery();
        JsonElement Characters()=>JsonSerializer.SerializeToElement(GmWebService.ReadCharacters(db,(account,id)=>account=="second"&&id==7));
        JsonElement Accounts()=>JsonSerializer.SerializeToElement(GmWebService.ReadAccounts(db));
        Check.Equal(2,Accounts()[1].GetProperty("accountId").GetInt32());
        var legacy=Characters()[0];
        Check.Equal(2,legacy.GetProperty("accountId").GetInt32());
        Check.Equal(JsonValueKind.Null,legacy.GetProperty("cid").ValueKind);
        command.CommandText="""
            ALTER TABLE local_entry_accounts RENAME TO s9a1_local_entry_accounts;
            ALTER TABLE local_entry_characters RENAME TO s9a1_local_entry_characters;
            CREATE TABLE s9a1_accounts(local_key TEXT PRIMARY KEY,native_id INTEGER UNIQUE);
            CREATE TABLE s9a1_roster(local_id INTEGER PRIMARY KEY,native_id INTEGER UNIQUE,creation_id TEXT);
            CREATE TABLE character(id INTEGER PRIMARY KEY,account_id INTEGER,creation_id TEXT);
            INSERT INTO s9a1_accounts VALUES('first',31),('second',9007199254740993);
            INSERT INTO s9a1_roster VALUES(7,9223372036854775807,'a'),(8,15,'b'),(9,16,'c');
            INSERT INTO character VALUES(9223372036854775807,9007199254740993,'a'),(15,9007199254740993,'b'),(16,31,'new');
            PRAGMA query_only=ON;
            """;
        command.ExecuteNonQuery();
        const string uid="9007199254740993";
        Check.Equal(uid,Accounts()[1].GetProperty("accountId").GetString());
        var native=Characters();
        Check.Equal(uid,native[0].GetProperty("accountId").GetString());
        Check.Equal(uid,native[0].GetProperty("uid").GetString());
        Check.Equal("9223372036854775807",native[0].GetProperty("cid").GetString());
        Check.Equal(7,native[0].GetProperty("id").GetInt32());
        Check.True(native[0].GetProperty("online").GetBoolean());
        Check.Equal(JsonValueKind.Null,native[1].GetProperty("cid").ValueKind);
        Check.Equal(JsonValueKind.Null,native[2].GetProperty("cid").ValueKind);
        return Task.CompletedTask;
    }

    private static async Task CeraIncrement()
    {
        var requestId=Guid.NewGuid();
        static LocalGmWalletGrantCommand? Parse(object body)=>GmWebService.CeraIncrement(JsonSerializer.SerializeToElement(body),"local",1);
        foreach(var invalid in new object[]
        {
            new {amount=1},new {amount=1,requestId=Guid.Empty},new {amount=1,requestId="invalid"},
            new {amount=1,value=0,requestId},new {amount=0,requestId},new {amount=-1,requestId},
            new {amount=0.5,requestId},new {amount="1",requestId},new {amount=2147483648L,requestId}
        })Check.True(Parse(invalid) is null);
        var fixture=await LocalGmGameTests.New("web-cera");
        var executor=fixture.Executor();
        async Task<LocalGmStatus> Run(object body)
            =>((LocalGmOutcome)fixture.Apply(await executor.ExecuteAsync(Parse(body)!,fixture.Context,default)).Outcome!).Result;

        var increment=new {amount=50,requestId};
        var before=fixture.Assets;
        Check.Equal(LocalGmStatus.Granted,await Run(increment));
        Check.Equal(LocalGmStatus.Granted,await Run(new {amount=20,requestId=Guid.NewGuid()}));
        var committed=fixture.Assets;
        Check.Equal(before.Cera+70,committed.Cera);
        Check.Equal(before.Gold,committed.Gold);
        Check.Equal(before.Receipts.Count+2,committed.Receipts.Count);
        Check.Equal(LocalGmStatus.Replay,await Run(increment));
        Check.Equal(LocalGmStatus.Rejected,await Run(new {amount=51,requestId}));
        Check.Equal(LocalGmStatus.Rejected,await Run(new {amount=int.MaxValue,requestId=Guid.NewGuid()}));
        await fixture.ColdUnchanged(committed);
    }

    private static JsonElement Response(IResult result,int expected)
    {
        Check.Equal<int?>(expected,((IStatusCodeHttpResult)result).StatusCode);
        return JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
    }

    private static Task AdjustmentResults()
    {
        var id=Guid.NewGuid();
        foreach(string status in new[]{"Granted","Replay"})
        {
            Response(GmWebService.WalletResult("cera",new(status,id)),503).GetProperty("error");
            Response(GmWebService.LevelResult(new(status,id)),503).GetProperty("error");
            Response(GmWebService.WalletResult("cera",new(status,id,CurrentCera:200,ReadBack:true)),200).GetProperty("message");
            Response(GmWebService.LevelResult(new(status,id,Level:50,ReadBack:true)),200).GetProperty("message");
        }
        Response(GmWebService.LevelResult(new("Unchanged",id,Level:50)),200);
        Response(GmWebService.LevelResult(new("Forbidden",id)),403);
        var switched=GmWebService.WalletResult("cera",new("Rejected",id,"Operator target is not the currently selected local account and character"));
        Check.True(Response(switched,409).GetProperty("error").GetString()!.Contains("角色已切换"));
        var loading=GmWebService.LevelResult(new("Rejected",id,"角色尚未完成初始化，请稍后刷新。"));
        Check.True(Response(loading,409).GetProperty("error").GetString()!.Contains("初始化"));
        return Task.CompletedTask;
    }

    private static async Task ResetSkills()
    {
        var f=await LocalGmGameTests.New("web-reset-skills");
        var skills=new LocalSkillsExecutor(f.Store,new LocalGameplayRulesTests.SkillsCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
        LocalGmExecutor Executor(LocalGmPolicy policy)=>new(f.Store,new LocalGameplayRulesTests.QuestCatalog(),_=>null,policy,skills);
        var gm=Executor(new(["local"]));
        var before=f.Account.Selected!.Gameplay;
        var buy=new LocalSkillTrainCommand(new(0,0,[new(10,1,false)]));
        Check.Equal(LocalGameplayStatus.Learned,((LocalGameplayOutcome)f.Apply(await skills.ExecuteAsync(buy,f.Context,default)).Outcome!).Result);
        var target=f.Account.Selected!;
        Check.True(target.Gameplay.Progression.Sp<before.Progression.Sp);
        var command=new LocalGmResetSkillsCommand(f.Account.Account,target.Id,target.Revision);
        async Task Denied(LocalGmExecutor executor,LocalGmResetSkillsCommand request,CommandContext context,LocalGmStatus expected)
        {
            var effect=await executor.ExecuteAsync(request,context,default);
            Check.True(effect.Prepared is null);
            Check.Equal(expected,((LocalGmOutcome)effect.Outcome!).Result);
        }
        await Denied(Executor(new([])),command,f.Context,LocalGmStatus.Forbidden);
        await Denied(gm,command with {Character=0},f.Context,LocalGmStatus.Rejected);
        await Denied(gm,command with {Account="other"},f.Context,LocalGmStatus.LeaseLost);
        var duel=f.Context.Snapshot with {Modules=f.Context.Snapshot.Modules!.Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.FreeDuel))};
        var result=(LocalGameplayOutcome)f.Apply(await gm.ExecuteAsync(command,f.Context with {Snapshot=duel},default)).Outcome!;
        Check.Equal(LocalGameplayStatus.SkillsReset,result.Result);
        Check.Equal(before.Progression.Sp,f.Account.Selected!.Gameplay.Progression.Sp);
        Check.True(before.Skills.SequenceEqual(f.Account.Selected!.Gameplay.Skills));
        await Denied(gm,command,f.Context,LocalGmStatus.Rejected);
        await f.ColdUnchanged(f.Assets);
    }

    private static Task WebReadiness()
    {
        foreach(bool available in new[]{false,true})
        {
            var status=Response(GmWebService.WebStatus(available,nativeEditing:true),200);
            Check.Equal(available,status.GetProperty("onlineAdminReady").GetBoolean());
            Check.Equal(available,status.GetProperty("onlineMailReady").GetBoolean());
            Check.Equal(available,status.GetProperty("offlineProgression").GetBoolean());
            Check.Equal(available?"":"玩家数据库尚未就绪。",status.GetProperty("message").GetString()!);
        }
        return Task.CompletedTask;
    }

    private static async Task Advancement()
    {
        string data=Path.Combine(Program.Root,"Data","Pvf");
        using var resources=new PvfResourceProvider(Path.Combine(data,"Script.pvf"),Path.Combine(data,"Client100Profile.json"));
        var skills=new LocalSkillCatalog(resources);skills.Prepare([11]);
        var growth=new LocalProgressionCatalog(resources);growth.Prepare([11]);
        var template=new LocalGameplayCharacterTemplates(new LocalCharacterTemplates(resources),skills,growth).Get(11,1)!;
        var profile=template.Gameplay with {Progression=template.Gameplay.Progression with {Experience=(ulong)growth.ThresholdForNext(99)}};
        var seed=await LocalGmGameTests.New("blade");
        await seed.Store.ReleaseOwnerAsync(seed.Account.OwnerGuid,default);
        using(var db=new SqliteConnection($"Data Source={seed.Path};Pooling=False"))
        {
            db.Open();using var cmd=db.CreateCommand();
            cmd.CommandText="UPDATE local_entry_characters SET job=11,level=100,gameplay_json=@g,stats_json=@s,resource_hash=@h";
            cmd.Parameters.AddWithValue("@g",JsonSerializer.Serialize(profile));
            cmd.Parameters.AddWithValue("@s",JsonSerializer.Serialize(growth.Growth(11,100,1,template.Stats)));
            cmd.Parameters.AddWithValue("@h",template.SourceHash);
            Check.Equal(1,cmd.ExecuteNonQuery());
        }
        string path=Path.Combine(Program.Work,"blade-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,seed.Path,null,default);
        // The web write already has the prepared PVF. A second import through a
        // different server data root must not be required for this character.
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        await Check.ThrowsAsync<InvalidDataException>(()=>store.EditOfflinePlayersAsync((db,tx)=>
        {
            NativeSaveExport.ChangeAdvancement(db,tx,1,1,6,3,skills,growth,0,0);
            return true;
        },default,"local"));
        await store.EditOfflinePlayersAsync((db,tx)=>
        {
            NativeSaveExport.ChangeAdvancement(db,tx,1,1,5,3,skills,growth,0,0);
            using var cmd=db.CreateCommand();cmd.Transaction=tx;
            cmd.CommandText="SELECT branch+16*awakening FROM native_advancement WHERE character_id=1";
            Check.Equal(53L,(long)cmd.ExecuteScalar()!);
            cmd.CommandText="SELECT count(*) FROM s9a1_pending";
            Check.Equal(0L,(long)cmd.ExecuteScalar()!);
            return true;
        },default,"local");
        using var login=await store.PrepareLoginAsync(Guid.NewGuid(),default);
        var after=login.Proposed.Characters.Single();
        Check.Equal((byte)0x35,after.Gameplay.Progression.GrowType);
        Check.Equal(profile.Progression.Experience,after.Gameplay.Progression.Experience);
        Check.Equal((byte)100,after.Level);
    }

    private static async Task Contracts()
    {
        var seed=await LocalGmGameTests.New("contracts");
        await seed.Store.ReleaseOwnerAsync(seed.Account.OwnerGuid,default);
        string path=Path.Combine(Program.Work,"contracts-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,seed.Path,null,default);
        long saved=DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds();
        using(var db=new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();using var cmd=db.CreateCommand();
            cmd.CommandText="INSERT INTO native_premium(account_id,type,until_utc) VALUES(1,22,@end),(1,56,@end),(1,254,@end)";
            cmd.Parameters.AddWithValue("@end",saved);Check.Equal(3,cmd.ExecuteNonQuery());
        }
        var store=SqliteStateStore.OpenPlayers(path,Program.Root);
        await store.InitializeLocalEntryAsync(default);
        int[] supported=[22,27,56,84,97,131,249,250,251,252,253,254,255];
        await store.EditOfflinePlayersAsync((db,tx)=>
        {
            foreach(int type in supported)
                GmNativeCharacter.Handle(db,tx,1,1,"premium",JsonSerializer.SerializeToElement(new {type,days=1}));
            var rows=JsonSerializer.SerializeToElement(GmNativeCharacter.Handle(db,tx,1,1,"premiums",null)).GetProperty("types");
            Check.Equal(32,rows.EnumerateArray().Single(row=>row.GetProperty("Type").GetInt32()==56).GetProperty("Effects").GetProperty("[fatigue]")[0].GetInt32());
            Check.Equal(13,rows.EnumerateArray().Count(row=>row.GetProperty("active").GetBoolean()));
            Check.Throws<InvalidDataException>(()=>GmNativeCharacter.Handle(db,tx,1,1,"premium",JsonSerializer.SerializeToElement(new {type=121,days=1})));
            foreach(object bad in new object[]{new {type=121,until=0},new {type=22,until=saved},new {type=22,until=0,days=1},new {type=22,until=0,expectedUntil=saved}})
                Check.Throws<InvalidDataException>(()=>GmNativeCharacter.Handle(db,tx,1,1,"premium",JsonSerializer.SerializeToElement(bad)));
            using var pending=db.CreateCommand();pending.Transaction=tx;
            pending.CommandText="SELECT count(*) FROM s9a1_pending";
            Check.Equal(0L,(long)pending.ExecuteScalar()!);
            return true;
        },default,"local");
        store=SqliteStateStore.OpenPlayers(path,Program.Root);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot snapshot;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default))snapshot=login.Proposed;
        var premium=snapshot.Premium;
        Check.Equal(saved+86400,premium.ConquerorExpiresAt);
        Check.Equal(saved+86400,premium.BlackDiamondExpiresAt);
        Check.Equal(saved+86400,premium.Services.Get(6));
        var now=DateTimeOffset.UtcNow;
        Check.True(premium.Privilege.Active(now));
        foreach(byte type in new byte[]{22,27,56,84,97})
            Check.True(LocalPremiumRules.Remaining(premium,type,now)>0);
        for(byte slot=1;slot<=7;slot++)Check.True(premium.Services.Get(slot)>now.ToUnixTimeSeconds());
        Check.Equal(125u,LocalPremiumRules.DungeonExperience(premium,100,now));
        Check.Equal(105u,LocalPremiumRules.DungeonExperience(premium,100,now.AddDays(2)));
        var profile=snapshot.Characters.Single().Gameplay;
        var active=LocalPremiumRules.DiamondFatigue(LocalProgressionRules.RefreshFatigue(profile.Progression,now),premium,now);
        Check.Equal((ushort)188,active.FatigueLimit);
        Check.True(!LocalGameplayInitialization.DayDue(profile with {Progression=active},now,premium));
        Check.True(LocalGameplayInitialization.DayDue(profile with {Progression=active},now,LocalAccountPremium.Empty));
        var expired=LocalPremiumRules.DiamondFatigue(active with {Fatigue=145},LocalAccountPremium.Empty,now);
        Check.Equal((ushort)156,expired.FatigueLimit);
        Check.Equal((ushort)113,expired.Fatigue);
        await store.EditOfflinePlayersAsync((db,tx)=>
        {
            foreach(int type in supported)
            {
                JsonElement Apply(object change)=>JsonSerializer.SerializeToElement(
                    GmNativeCharacter.Handle(db,tx,1,1,"premium",JsonSerializer.SerializeToElement(change)))
                    .GetProperty("detail").GetProperty("after");
                long old=type>=249?premium.Services.Get((byte)(type-248)):LocalPremiumRules.Deadline(premium,(byte)type);
                var renewed=Apply(new {type,days=2,expectedUntil=old});
                Check.Equal(old+172800,renewed.GetProperty("until").GetInt64());
                var closed=Apply(new {type,until=0,expectedUntil=old+172800});
                Check.Equal(0L,closed.GetProperty("until").GetInt64());
                Check.True(!closed.GetProperty("active").GetBoolean());
            }
            var list=JsonSerializer.SerializeToElement(GmNativeCharacter.Handle(db,tx,1,1,"premiums",null)).GetProperty("types");
            Check.True(list.EnumerateArray().All(r=>r.GetProperty("until").GetInt64()==0));
            return true;
        },default,"local");
        store=SqliteStateStore.OpenPlayers(path,Program.Root);
        await store.InitializeLocalEntryAsync(default);
        using var restarted=await store.PrepareLoginAsync(Guid.NewGuid(),default);
        Check.Equal(snapshot.AssetRevision+2*supported.Length,restarted.Proposed.AssetRevision);
        var cleared=restarted.Proposed.Premium;
        foreach(byte type in new byte[]{22,27,56,84,97,131})Check.Equal(0L,LocalPremiumRules.Deadline(cleared,type));
        Check.Equal(LocalServiceDeadlines.Empty,cleared.Services);
        Check.Equal(profile.CharacterServices,restarted.Proposed.Characters.Single().Gameplay.CharacterServices);
        Check.Equal(100u,LocalPremiumRules.DungeonExperience(cleared,100,now));
    }

    private static Task Privilege()
    {
        using var db=new SqliteConnection("Data Source=:memory:");db.Open();
        using var tx=db.BeginTransaction();using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="""
            CREATE TABLE character(id INTEGER PRIMARY KEY,account_id INTEGER);
            INSERT INTO character VALUES(2,5);
            CREATE TABLE native_inventory(character_id INTEGER PRIMARY KEY,revision INTEGER,updated_utc TEXT);
            INSERT INTO native_inventory VALUES(2,1,'');
            CREATE TABLE native_account_doc(account_id INTEGER,domain TEXT,payload TEXT,updated_utc TEXT,PRIMARY KEY(account_id,domain));
            CREATE TABLE native_premium(account_id INTEGER,type INTEGER,until_utc INTEGER);
            INSERT INTO native_premium VALUES(5,131,123);
            CREATE TABLE native_black_diamond(account_id INTEGER,until_utc INTEGER);
            CREATE TABLE s9a1_accounts(native_id INTEGER,local_key TEXT);
            INSERT INTO s9a1_accounts VALUES(5,'a');
            CREATE TABLE s9a1_local_entry_accounts(account TEXT,asset_revision INTEGER);
            INSERT INTO s9a1_local_entry_accounts VALUES('a',0);
            CREATE TABLE s9a1_local_account_premium(account TEXT,premium_type INTEGER,expires_at INTEGER);
            CREATE TABLE s9a1_local_account_character_services(account TEXT,slot INTEGER,expires_at INTEGER);
            """;
        cmd.ExecuteNonQuery();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int day=LocalPrivilegeRules.Day(DateTimeOffset.UtcNow);
        var prior=new LocalPrivilegeState(now-100,now+86400,day,15,day,3);
        cmd.CommandText="INSERT INTO native_account_doc VALUES(5,'s9a1_privilege_service',$doc,'')";
        cmd.Parameters.AddWithValue("$doc",JsonSerializer.Serialize(prior));cmd.ExecuteNonQuery();
        cmd.CommandText="SELECT payload FROM native_account_doc WHERE account_id=5 AND domain='s9a1_privilege_service'";
        LocalPrivilegeState Apply(object data)
        {
            GmNativeCharacter.Handle(db,tx,2,5,"premium",JsonSerializer.SerializeToElement(data));
            return JsonSerializer.Deserialize<LocalPrivilegeState>((string)cmd.ExecuteScalar()!)!;
        }
        Check.Equal(prior with {ExpiresAt=now+259200},Apply(new {type=131,days=2}));
        Check.Equal(prior with {ExpiresAt=now+500},Apply(new {type=131,until=now+500}));
        Check.Equal(prior with {ExpiresAt=uint.MaxValue},Apply(new {type=131,until=uint.MaxValue}));
        var rows=JsonSerializer.SerializeToElement(GmNativeCharacter.Handle(db,tx,2,5,"premiums",null)).GetProperty("types");
        Check.Equal(uint.MaxValue,rows.EnumerateArray().Single(r=>r.GetProperty("Type").GetInt32()==131).GetProperty("until").GetUInt32());
        foreach(object data in new object[]{new {type=131,days=1},new {type=131,until=now-1},new {type=131,until=0,days=1}})
        {
            try{Apply(data);throw new Exception("Invalid privilege update accepted");}
            catch(InvalidDataException){}
        }
        Check.Equal(prior with {StartedAt=0,ExpiresAt=0},Apply(new {type=131,until=0}));
        Check.Equal(prior.Claimed,Apply(new {type=131,days=1}).Claimed);
        return Task.CompletedTask;
    }

    private static Task CatalogSearch()
    {
        const string query="神兽装扮礼盒";
        GmCatalogItem[] rows=
        [
            new(490709636,"stackable","booster selection","stackable/cash/chn_490709636.stk","神兽神器装扮1部位自选礼盒"),
            new(10203,"stackable","etc","stackable/cash/test.stk","限时神兽装扮礼盒"),
            new(123,"stackable","etc","stackable/cash/test2.stk",query),
            new(11234,"stackable","etc","stackable/神奇兽装扮礼盒.stk","装扮神兽礼盒"),
            new(45,"stackable","etc","stackable/cash/test3.stk","神兽装扮礼盒（永久）")
        ];
        uint[] Find(string? term)=>GmWebService.SearchCatalog(rows,term).Select(item=>item.Id).ToArray();
        Check.True(Find(" "+query+" ").SequenceEqual(new uint[]{123,10203,45,490709636}));
        Check.True(Find("123").SequenceEqual(new uint[]{123,11234}));
        Check.True(Find("ssZBlh").SequenceEqual(new uint[]{10203,123,45}));
        Check.True(Find("zbbw").Length==0);
        Check.True(Find("sszb1").Length==0);
        Check.True(Find("CASH/TEST2.STK").SequenceEqual(new uint[]{123}));
        Check.True(Find("神兽神").SequenceEqual(new uint[]{490709636}));
        Check.True(Find("神神兽").Length==0&&Find("兽神礼装").Length==0);
        Check.True(Find("神兽1礼盒").Length==0&&Find("csh/tes").Length==0&&Find("*").Length==0);
        Check.True(Find(null).SequenceEqual(rows.Select(item=>item.Id))&&Find("  ").SequenceEqual(Find(null)));
        return Task.CompletedTask;
    }

    private static Task CatalogEquipment()
    {
        var first=new GmCatalogItem(101570499,"equipment","装备","equipment/character/swordman/avatar/face/101570499.equ",
            "梦幻克隆装扮脸部",Jobs:"swordman,demonic swordman");
        var second=first with {Id=101570532,Path="equipment/character/swordman/avatar/face/101570532.equ"};
        var result=GmWebService.SearchCatalog([first,second],"梦幻脸部").ToArray();
        Check.True(result.SequenceEqual(new[]{first,second}));
        Check.Equal(second.Path,result.Skip(1).Take(1).Single().Path);
        Check.Equal("鬼剑士（男）、黑暗武士",GmWebService.CatalogJobLabel(first.Jobs));
        Check.Equal("鬼剑士（女）",GmWebService.CatalogJobLabel("[at swordman]"));
        Check.Equal("全职业",GmWebService.CatalogJobLabel("all"));
        Check.Equal("职业未识别",GmWebService.CatalogJobLabel("unknown"));
        return Task.CompletedTask;
    }

    private static async Task IconRefresh()
    {
        string root=Path.Combine(Program.Work,"gm-icons-"+Guid.NewGuid().ToString("N"));
        string packs=Directory.CreateDirectory(Path.Combine(root,"ImagePacks2")).FullName;
        string cache=Path.Combine(root,"cache");
        void WritePixel(uint bgra)
        {
            // 仅含一张 1×1 自制 a.img (v2) 的测试包。
            using var file=new BinaryWriter(File.Create(Path.Combine(packs,"sample.npk")));
            file.Write("NeoplePack_Bill\0"u8);file.Write(1);file.Write(284);file.Write(72);
            file.Write(new byte[]{0x11,0x5b,0x0a,0x05,0x0e,0x6b});file.Write(new byte[250]);
            file.Write("Neople Img File\0"u8);
            foreach(var field in new[]{36,0,2,1,16,5,1,1,4,0,0,1,1})file.Write(field);
            file.Write(bgra);
        }
        var icons=new ItemIconService(root,cache);
        Check.True(!icons.TryGetPng("a.img",0,out _));
        Check.Equal("failed",(await icons.RefreshAsync()).State);
        WritePixel(0xffff0000);
        Check.Equal("complete",(await icons.RefreshAsync()).State);
        Check.True(icons.TryGetPng("a.img",0,out var red));
        WritePixel(0xff00ff00);
        Check.Equal("complete",(await icons.RefreshAsync()).State);
        Check.Equal(1,icons.Status.Completed);
        Check.True(icons.TryGetPng("a.img",0,out var green)&&!red.SequenceEqual(green));
        Check.True(new ItemIconService(root,cache).TryGetPng("a.img",0,out var saved)&&saved.SequenceEqual(green));
    }

    private static Task EquipmentTypes()
    {
        Check.Equal("weapon",GmWebService.EquipmentType("equipment/weapon/sword/sword.equ"));
        Check.Equal("coat",GmWebService.EquipmentType("equipment/character/common/jacket/cloth/sht_ragcloth.equ"));
        Check.Equal("pants",GmWebService.EquipmentType("equipment/character/common/pants/foo.equ"));
        Check.Equal("shoes",GmWebService.EquipmentType("equipment/character/common/shoes/foo.equ"));
        Check.Equal("shoulder",GmWebService.EquipmentType("equipment/character/common/shoulder/foo.equ"));
        Check.Equal("waist",GmWebService.EquipmentType("equipment/character/common/belt/foo.equ"));
        Check.Equal("magic stone",GmWebService.EquipmentType("equipment/character/common/magicstone/foo.equ"));
        Check.Equal("hat avatar",GmWebService.EquipmentType("equipment/character/common/avatar/cap/foo.equ"));
        Check.Equal("aurora avatar",GmWebService.EquipmentType("equipment/character/common/avatar/aura/foo.equ"));
        Check.Equal("title name",GmWebService.EquipmentType("equipment/character/common/title/foo.equ"));
        Check.Equal("creature",GmWebService.EquipmentType("equipment/creature/faras.equ"));
        Check.Equal("artifact red",GmWebService.EquipmentType("equipment/creature/artifact_red/tooth.equ"));
        return Task.CompletedTask;
    }

    private static Task QuestClosures()
    {
        var root=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc) with
            {Required=[],Children=ImmutableArray.Create<ushort>(104)};
        var child=LocalQuestCatalog.Parse(101,LocalGameplayRulesTests.MeetNpc) with {Required=[[100]]};
        var grandchild=LocalQuestCatalog.Parse(102,LocalGameplayRulesTests.MeetNpc) with {Required=[[101]]};
        var sibling=LocalQuestCatalog.Parse(103,LocalGameplayRulesTests.MeetNpc) with {Required=[[100]]};
        var parentChild=LocalQuestCatalog.Parse(104,LocalGameplayRulesTests.MeetNpc) with {Parent=100};
        var catalog=new LocalGameplayRulesTests.QuestCatalog(root,child,grandchild,sibling,parentChild);
        Check.True(GmWebService.PrerequisiteClosure(catalog,[102]).ToHashSet().SetEquals(new ushort[]{100,101,102}));
        Check.True(GmWebService.DependentClosure(catalog,[100]).ToHashSet().SetEquals(new ushort[]{100,101,102,103,104}));
        Check.True(GmWebService.PrerequisiteClosure(catalog,[104]).ToHashSet().SetEquals(new ushort[]{100,104}));
        return Task.CompletedTask;
    }

    private static Task PackageJobs()
    {
        Check.True(GmWebService.PackageJobs(ushort.MaxValue).SequenceEqual(["[all]"]));
        Check.True(GmWebService.PackageJobs(0).SequenceEqual(["[all]"]));
        Check.True(GmWebService.PackageJobs(1).SequenceEqual(["鬼剑士（男）"]));
        Check.True(GmWebService.PackageJobs(0b101).SequenceEqual(["鬼剑士（男）","神枪手（男）"]));
        return Task.CompletedTask;
    }

    private static Task JobMasks()
    {
        Check.Equal(ushort.MaxValue,GmWebService.JobMask("all"));
        Check.Equal((ushort)1,GmWebService.JobMask("swordman"));
        Check.Equal((ushort)5,GmWebService.JobMask("swordman,gunner"));
        Check.Equal((ushort)0,GmWebService.JobMask("unknown"));
        return Task.CompletedTask;
    }
}
