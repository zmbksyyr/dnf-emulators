using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Support welcome claim order, rollback, duplicate and cold login",SupportClaim);
        yield return("Support existing period, stale claim and unrelated progress survive",SupportExisting);
        yield return("Adventure squad two verified floors, stop, stale session, shop and cold readback",SquadSettlement);
        yield return("Adventure challenge projection and featured category require all completed stages without rewarding",ChallengeProjection);
        yield return("Adventure native session bootstrap, padded requests, failure and committed notice order",NativeRoutes);
        yield return("Adventure 1395 visible visitor sees only the other account's public profile",AdventureVisit);
        yield return("Adventure native C433 projects the account's max-level candidate before and after selection",ExpeditionCandidates);
        yield return("Adventure level 100 proficiency, nine kill credits, quest rollback and cold projections",Proficiency);
        yield return("Adventure dungeon progress reads only committed totals and rejects stale owners",ProgressRead);
        yield return("Adventure legacy store only serves the selected actor profile",Legacy);
        yield return("Adventure players daily tokens, ruby purchases, recruitment and cold login",Daily);
        yield return("Adventure imported purchase quota is retained once and never credited as currency",ImportedQuota);
        yield return("Adventure players gold and mercenary document rollback on discard and native trigger failure",Gold);
        yield return("Adventure gold eleven recruit advances Battle Pass mission 3 atomically and after ACK",BattlePassRecruit);
        yield return("Adventure trait apply, initialize, rollback and relogin persist only adventure_arad Traits",Traits);
        yield return("Adventure native 1795 frames, relogin 1878 restore and initialization order",NativeTraits);
        yield return("Adventure native squad save, party, battle stop and collection rows",NativeSquads);
        yield return("Adventure native member progression, wallet, capsule retry and relogin",NativeMemberProgress);
        yield return("Adventure native first hero capsule uses the owned max-level character and its creation",NativeFirstHero);
        yield return("Adventure shop C1406 spends valor and coins, grants items and keeps the expedition document",ShopPurchase);
        yield return("Adventure Gabriel C1803 buys the open offer once, grants its box and C1804 closes",GabrielPurchase);
        yield return("Adventure legacy mercenary document folds into adventure_arad once and squads survive relogin",FoldLegacy);
        yield return("Adventure login observation counts days, valor and the daily rotation without touching other fields",Observe);
        yield return("Raid squad kinds persist per account with the saving character frame",RaidSquads);
    }

    // One possible unit and grade make the number of duplicates independent of RNG.
    internal static readonly LocalMercenaryRules Rules=new([new(6,7,4)],[10000,0,0,0],[1,3,5,7],[400,800,1200,1600],
        [[11],[22],[33],[44]],1,1000,1,2000,1,10,100,10000,100,150)
    {
        Challenges=[new(1,1001,1,3),new(2,1001,1,5),new(5,1002,1,5),new(54,3001,3,2)],
        Shop=[new(0,10303908,1,1,7,new(10303908,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new('A',64))),
            new(3,10316425,1,60,10,new(10316425,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new('B',64)))],
        GabrielItems=ImmutableDictionary<uint,LocalItemTemplate>.Empty.Add(10316619,
            new(10316619,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new('C',64)))
    };
    private static readonly DateTimeOffset Start=new(2030,4,3,5,59,59,TimeSpan.FromHours(8));

    private sealed class Session(LocalGmGameTests.Fixture f)
    {
        public DateTimeOffset Now=Start;
        public LocalGmGameTests.Fixture Fixture=>f;
        public ILocalProgressionCatalog? Progression;
        public ILocalSkillCatalog? Skills;
        public LocalMercenaryRules Catalog=Rules;
        public LocalAdventureExecutor Executor=>new(f.Store,Catalog,new FoundationExecutor(),()=>Now,Progression,Skills);
        private ushort _sequence;
        public ushort Sequence=>_sequence;
        private LocalAdventureReceipt? _receipt;
        public async Task<LocalAdventureOutcome> Send(ushort op,int arg=0,bool accepted=true,ushort? sequence=null,byte[]? payload=null)
        {
            var context=f.Context;
            if(_receipt!=null)context=context with {Snapshot=context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalAdventureReceipt),_receipt)}};
            var command=new LocalAdventureCommand(op,arg,sequence??++_sequence){Payload=payload??[]};
            var effect=await Executor.ExecuteAsync(command,context,default);
            var outcome=(LocalAdventureOutcome)f.Apply(effect).Outcome!;
            Check.True(accepted==outcome.Accepted,$"Adventure {op}/{arg}: {outcome.Reason??outcome.Status}");
            if(!accepted)Check.True(outcome.StateChanges.IsEmpty);
            _receipt=outcome.Receipt??_receipt;
            return outcome;
        }
        public async Task<LocalMercenaryState> Read()
            =>(await Send(1395,f.Account.Selected!.Id)).Profile!.Mercenary;
        public async Task<Session> Reopen()
        {
            await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
            var next=await Connect(f.Path);
            next.Now=Now;next.Catalog=Catalog;
            return next;
        }
    }

    private static async Task SquadSettlement()
    {
        using var scope=LocalAccountContext.Use("adventure07");
        var session=await Create("squad-settlement");
        session.Catalog=Rules with {Squad=new(ImmutableDictionary<int,LocalSquadStage>.Empty.Add(1,new(1,-1,0,1,7,1)).Add(2,new(1,-1,0,2,4,2)),
            [(10316619,70,1)],100,1)};
        Sql(session,"""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'adventure_arad','{"Roles":[{"Id":7,"Template":6,"Job":7,"Branch":4,"Grade":0}],"Normal":{"Tokens":100}}','x'
            FROM s9a1_accounts;
            """);
        byte[] battle=new byte[72];battle[0]=1;battle[4]=2;battle[8]=1;battle[28]=7;
        await session.Send(1793,1,false,payload:battle);
        battle[4]=1;battle[8]=0;
        await session.Send(1793,1,payload:battle);
        await session.Send(1794,1,false);
        session.Now=session.Now.AddSeconds(9);await session.Send(1794,2);
        var stopped=await session.Read();Check.True(stopped.Normal.Floors.IsEmpty&&stopped.Gabriel==null&&stopped.Tokens==100);
        await session.Send(1793,1,payload:battle);session.Now=session.Now.AddSeconds(20);
        var win=(await session.Send(1794,1)).Result!;
        Check.True(win.Settlement is {Coins:1,NewRecord:true,ShopOpened:true});
        Check.Equal(101,win.State.Tokens);Check.Equal(7L,win.State.Roles.Single().Experience);
        await session.Send(1794,1,false);await session.Send(1804);
        battle[4]=2;battle[8]=2;
        await session.Send(1793,1,payload:battle);session.Now=session.Now.AddSeconds(20);
        await session.Send(1794,1);
        session=await session.Reopen();var data=await session.Read();
        Check.Equal(103,data.Tokens);Check.Equal(2,data.Normal.Floors[1]);Check.Equal(11L,data.Roles.Single().Experience);
        Check.True(data.Gabriel is {DailyOpens:1,Open:false});
        battle[4]=1;battle[8]=0;await session.Send(1793,1,payload:battle);
        session=await session.Reopen();session.Now=session.Now.AddSeconds(9);
        await session.Send(1794,1,false);Check.Equal(103,(await session.Read()).Tokens);
    }

    private static async Task ChallengeProjection()
    {
        using var scope=LocalAccountContext.Use("adventure08");
        var session=await Create("challenges");
        Sql(session,"""
            INSERT INTO native_adventure_challenge(account_id,challenge_id,progress,completed,completed_order)
            SELECT native_id,1,3,1,7 FROM s9a1_accounts;
            INSERT INTO native_adventure_challenge(account_id,challenge_id,progress)
            SELECT native_id,2,4 FROM s9a1_accounts;
            """);
        var first=await session.Send(1331);
        var packet=Serve100.Host.LocalAdventureModule.ChallengeBody(first.Account,first.Profile!,first.Challenges);
        Check.Equal((byte)5,packet[0]);Check.Equal((byte)1,packet[1]);
        Check.Equal(3,BitConverter.ToInt32(packet,6));Check.Equal((byte)1,packet[10]);
        Check.Equal(4,BitConverter.ToInt32(packet,13));Check.Equal((byte)0,packet[17]);
        Check.Equal(0,BitConverter.ToInt32(packet,packet.Length-4));
        await session.Send(1723,1001,false);await session.Send(1723,3005,false);
        Sql(session,"UPDATE native_adventure_challenge SET progress=5,completed=1,completed_order=8 WHERE challenge_id=2");
        await session.Send(1723,1001);await session.Send(1723,1001,false);
        var reloaded=await (await session.Reopen()).Send(1331);
        var next=Serve100.Host.LocalAdventureModule.ChallengeBody(reloaded.Account,reloaded.Profile!,reloaded.Challenges);
        Check.Equal(1001,BitConverter.ToInt32(next,next.Length-4));Check.Equal((byte)1,next[17]);
        Check.Equal(0L,(long)Sql(session,"SELECT SUM(reward_delivered) FROM native_adventure_challenge")!);
    }

    private static async Task<Session> Connect(string path,TimeProvider? clock=null)
    {
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!,clock:clock);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default))
        {login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        return new(new LocalGmGameTests.Fixture{Path=path,Store=store,Account=account,
            Assets=await store.ReadAssetsAsync(account,default)});
    }
    private static async Task<Session> Create(string name,long gold=0)
    {
        var source=await LocalGmGameTests.New("adventure-"+name);
        if(gold>0)await source.Save(source.Account.Selected!,source.Assets with {Gold=gold});
        string path=Path.Combine(Program.Work,"adventure-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
        return await Connect(path);
    }
    private static object? Sql(Session session,string command)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder
            {DataSource=session.Fixture.Path,Mode=SqliteOpenMode.ReadWrite,Pooling=false,ForeignKeys=true}.ToString());
        db.Open();
        using var sql=db.CreateCommand();sql.CommandText=command;
        return sql.ExecuteScalar();
    }
    private static string Facts(Session session)=>(string)Sql(session,"""
        SELECT c.gold || ':' || c.revision || ':' || a.asset_revision || ':' || i.gold || ':' || i.revision || ':' ||
          coalesce(d.payload,'')
        FROM s9a1_local_entry_characters c JOIN s9a1_local_entry_accounts a USING(account)
        JOIN s9a1_accounts m ON m.local_key=c.account JOIN s9a1_roster r ON r.local_id=c.id
        JOIN native_inventory i ON i.character_id=r.native_id
        LEFT JOIN native_account_doc d ON d.account_id=m.native_id AND d.domain='adventure_arad'
        """)!;

    private static async Task Legacy()
    {
        var f=await LocalGmGameTests.New("adventure-legacy");
        var s=new Session(f);
        var old=f.Assets;
        Check.True((await s.Send(1395,f.Account.Selected!.Id)).Profile!=null);
        await s.Send(1395,f.Account.Selected!.Id+1,false);
        await s.Send(1805,0,false);
        await s.Send(1406,1,false);
        await s.Send(1801,1,false);
        await f.ColdUnchanged(old);
    }

    private static async Task Daily()
    {
        using var scope=LocalAccountContext.Use("adventure01");
        var s=await Create("daily");
        string initial=Facts(s);
        await s.Send(1395,s.Fixture.Account.Selected!.Id+1,false);
        await s.Send(1468);
        await s.Send(1800);
        Check.Equal(initial,Facts(s));
        Check.Equal(100,(await s.Send(1805)).Result!.AddedTokens);
        var credited=Facts(s);
        Check.Equal(0,(await s.Send(1805)).Result!.AddedTokens);
        await s.Send(1406,2,false);
        await s.Send(1801,0,false);
        await s.Send(1801,2,false);
        Check.Equal(credited,Facts(s));
        await s.Send(1406,1);
        var paid=await s.Read();
        Check.Equal((0,1,1),(paid.Tokens,paid.Rubies,paid.Bought));
        Check.Equal(1,(await s.Send(1801,0)).Result!.Draws.Length);
        Check.Equal(11,(await s.Send(1801,1)).Result!.Draws.Length);
        var before=Facts(s);
        await s.Send(1801,0,false);
        await s.Send(1801,1,false);
        Check.Equal(before,Facts(s));
        var old=s;
        s=await s.Reopen();
        Check.Equal(0,(await s.Send(1805)).Result!.AddedTokens);
        var state=await s.Read();
        Check.Equal((0,0,1,true,1,11),(state.Tokens,state.Rubies,state.Bought,state.FreeRecruit,state.Roles.Length,state.Capsules));
        old.Now=Start.AddSeconds(1);
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>old.Send(1805));
        for(int day=0;day<10;day++)
        {
            s.Now=Start.AddSeconds(1).AddDays(day);
            Check.Equal(100,(await s.Send(1805)).Result!.AddedTokens);
        }
        await s.Send(1406,1);
        ushort purchase=s.Sequence;
        var one=Facts(s);
        Check.Equal("Repeated",(await s.Send(1406,1,false,sequence:purchase)).Reason!);
        Check.Equal(one,Facts(s));
        await s.Send(1406,9);
        Check.Equal("Repeated",(await s.Send(1406,1,false,sequence:purchase)).Reason!);
        Check.Equal(10,(await s.Read()).Rubies);
        Check.Equal(11,(await s.Send(1801,1)).Result!.Draws.Length);
        s=await s.Reopen();
        var last=await s.Read();
        Check.Equal((0,0,11,true,1,22),(last.Tokens,last.Rubies,last.Bought,last.FreeRecruit,last.Roles.Length,last.Capsules));
        Check.Equal(0L,(long)Sql(s,"SELECT count(*) FROM s9a1_pending")!);
        Check.Equal(0L,(long)Sql(s,"""
            SELECT count(*) FROM native_account_doc d JOIN s9a1_accounts a ON a.native_id=d.account_id
            WHERE d.domain IN ('adventure_mercenary','adventure_arad') AND a.local_key<>'adventure01'
            """)!);
    }

    private static async Task ImportedQuota()
    {
        var s=await Create("quota");
        Sql(s,"""
            INSERT OR REPLACE INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'adventure_mercenary','{"Normal":null,"Other":5}','2026-04-01' FROM s9a1_accounts;
            INSERT OR REPLACE INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'adventure_expedition','{"Month":203004,"Purchases":[{"Shop":3,"Template":10316361,"Count":150}]}','2026-04-01'
            FROM s9a1_accounts
            """);
        await s.Send(1805);
        var old=await s.Read();
        Check.Equal((150,0,100),(old.Bought,old.Rubies,old.Tokens));
        await s.Send(1406,1,false);
        s=await s.Reopen();
        s.Now=Start.AddMonths(1);
        await s.Send(1406,1);
        var next=await s.Read();
        Check.Equal((1,1,0),(next.Bought,next.Rubies,next.Tokens));
        Check.Equal(5L,(long)Sql(s,"SELECT json_extract(payload,'$.Other') FROM native_account_doc WHERE domain='adventure_arad'")!);
    }

    private static async Task Gold()
    {
        var s=await Create("gold",5000);
        await s.Send(1805);
        var before=Facts(s);
        var plan=await s.Executor.ExecuteAsync(new LocalAdventureCommand(1801,2,7),s.Fixture.Context,default);
        using(var prepared=plan.Prepared)
            Check.True(prepared?.Success.Outcome is LocalAdventureOutcome {Accepted:true});
        Check.Equal(before,Facts(s));
        Sql(s,"""
            CREATE TRIGGER adventure_debit_failure AFTER UPDATE OF gold ON native_inventory
            WHEN NEW.gold<OLD.gold BEGIN SELECT RAISE(ABORT,'adventure debit rollback'); END;
            """);
        await s.Send(1801,2,false);
        Check.Equal(before,Facts(s));
        Check.Equal(5000L,s.Fixture.Assets.Gold);
        Check.Equal(0,(await s.Read()).GoldRecruits);
        Sql(s,"DROP TRIGGER adventure_debit_failure");
        var gold=await s.Send(1801,2);
        Check.Equal(11,gold.Result!.Draws.Length);
        Check.Equal(3000L,s.Fixture.Assets.Gold);
        Check.Equal(3000L,(long)Sql(s,"SELECT gold FROM native_inventory")!);
        var success=Facts(s);
        await s.Send(1801,2,false);
        Check.Equal(success,Facts(s));
        s=await s.Reopen();
        Check.Equal(3000L,s.Fixture.Assets.Gold);
        var restored=await s.Read();
        Check.Equal((1,1,10,100),(restored.GoldRecruits,restored.Roles.Length,restored.Capsules,restored.Tokens));
        await s.Send(1801,2,false);
    }

    private static async Task Traits()
    {
        var s=await Create("traits");
        Sql(s,"""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'adventure_arad','{"Traits":[0,0,0,0],"Other":{"Nested":[1,2]},"Season":7}','2026-04-01'
            FROM s9a1_accounts;
            """);
        string Payload()=>(string)Sql(s,"SELECT payload FROM native_account_doc WHERE domain='adventure_arad'")!;
        long Trait(int index)=>(long)Sql(s,$"SELECT json_extract(payload,'$.Traits[{index}]') FROM native_account_doc WHERE domain='adventure_arad'")!;
        var initial=await s.Send(1395,s.Fixture.Account.Selected!.Id);
        Check.Equal(0L,initial.Profile!.Arad.Points);
        await s.Send(1795,8);
        Check.Equal(1L,Trait(0));
        Check.Equal(7L,(long)Sql(s,"SELECT json_extract(payload,'$.Season') FROM native_account_doc WHERE domain='adventure_arad'")!);
        Check.Equal(2L,(long)Sql(s,"SELECT json_extract(payload,'$.Other.Nested[1]') FROM native_account_doc WHERE domain='adventure_arad'")!);
        Check.Equal(4L,(long)Sql(s,"SELECT json_array_length(payload,'$.Traits') FROM native_account_doc WHERE domain='adventure_arad'")!);
        Check.True((await s.Send(1395,s.Fixture.Account.Selected!.Id)).Profile!.Arad.Traits.SequenceEqual([1,0,0,0]));
        string applied=Payload();
        await s.Send(1795,8,false);
        foreach(int unsupported in new[]{-1,0,1,5,9,16})await s.Send(1795,unsupported,false);
        Check.Equal(applied,Payload());
        Sql(s,"""
            CREATE TRIGGER fail_trait_write BEFORE UPDATE ON native_account_doc
            WHEN OLD.domain='adventure_arad' BEGIN SELECT RAISE(ABORT,'adventure trait rollback'); END;
            """);
        await s.Send(1795,4,false);
        Check.Equal(applied,Payload());
        Check.Equal(1L,Trait(0));
        Sql(s,"DROP TRIGGER fail_trait_write");
        var old=s;
        s=await s.Reopen();
        Check.True((await s.Send(1395,s.Fixture.Account.Selected!.Id)).Profile!.Arad.Traits.SequenceEqual([1,0,0,0]));
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>old.Send(1795,4));
        await s.Send(1800);
        var login=await s.Send(1805);
        Check.True(login.Profile!.Arad.Traits.SequenceEqual([1,0,0,0]));
        Check.Equal(1L,Trait(0));
        await s.Send(1795,4);
        Check.Equal(0L,Trait(0));
        Check.Equal(7L,(long)Sql(s,"SELECT json_extract(payload,'$.Season') FROM native_account_doc WHERE domain='adventure_arad'")!);
        // Initializing an already empty trait list succeeds without rewriting the document.
        Sql(s,"""
            CREATE TRIGGER forbid_trait_write BEFORE UPDATE ON native_account_doc
            WHEN OLD.domain='adventure_arad' BEGIN SELECT RAISE(ABORT,'unexpected adventure trait write'); END;
            """);
        await s.Send(1795,4);
        Sql(s,"DROP TRIGGER forbid_trait_write");
        // A missing native document defaults to four zero traits and is created on the first apply.
        var absent=await Create("traits-absent");
        await absent.Send(1795,8);
        Check.Equal(1L,(long)Sql(absent,"SELECT json_extract(payload,'$.Traits[0]') FROM native_account_doc WHERE domain='adventure_arad'")!);
        Check.Equal(4L,(long)Sql(absent,"SELECT json_array_length(payload,'$.Traits') FROM native_account_doc WHERE domain='adventure_arad'")!);
    }

    private static async Task ShopPurchase()
    {
        using var scope=LocalAccountContext.Use("adventure02");
        var s=await Create("shop");
        Check.Equal(100,(await s.Send(1805)).Result!.AddedTokens);
        Sql(s,"""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'adventure_expedition','{"Valor":5,"Honor":0,"Month":203004,"ValorRemainder":7,"Purchases":[{"Shop":3,"Template":10316361,"Count":2}]}','x'
            FROM s9a1_accounts
            """);
        static byte[] Body(byte shop,uint template,int count)
        {
            var b=new byte[16];b[0]=shop;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(1),template);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(5),count);
            return b;
        }
        var bought=await s.Send(1406,-1,payload:Body(0,10303908,2));
        Check.Equal(3u,bought.Profile!.Valor);
        Check.Equal(2u,bought.Profile.Purchases[10303908]);
        Check.True(LocalItemRules.All(bought.Assets!).Any(i=>i.Template.TemplateId==10303908&&i.Count==2));
        await s.Send(1406,-1,false,payload:Body(0,10303908,4));
        var coin=await s.Send(1406,-1,payload:Body(3,10316425,1));
        Check.Equal(40,coin.Profile!.Mercenary.Tokens);
        string doc=(string)Sql(s,"SELECT group_concat(payload,' | ') FROM native_account_doc WHERE domain='adventure_expedition'")!;
        Check.True(doc.Contains("\"ValorRemainder\":7"),doc);
        Check.True(doc.Contains("\"Template\":10316361"),doc);
        Check.True(doc.Contains("{\"Shop\":0,\"Template\":10303908,\"Count\":2}"),doc);
        Check.True(doc.Contains("{\"Shop\":3,\"Template\":10316425,\"Count\":1}"),doc);
        var again=await s.Reopen();
        var profile=(await again.Send(1395,again.Fixture.Account.Selected!.Id)).Profile!;
        Check.Equal((3u,40),(profile.Valor,profile.Mercenary.Tokens));
    }

    private static async Task GabrielPurchase()
    {
        using var scope=LocalAccountContext.Use("adventure03");
        var s=await Create("gabriel");
        Sql(s,"""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'adventure_arad',
              '{"Roles":[],"Parties":[],"Capsules":0,"GoldRecruits":0,"FreeRecruit":false,"Normal":{"Tokens":500,"LoginDay":0},"Gabriel":{"Day":20261224,"DailyOpens":1,"Open":true,"Item":10316619,"Price":70,"Purchased":0}}','x'
            FROM s9a1_accounts
            """);
        Check.Equal(1L,(long)Sql(s,"SELECT json_extract(payload,'$.Gabriel.Open') FROM native_account_doc WHERE domain='adventure_arad'")!);
        Check.Equal(500L,(long)Sql(s,"SELECT json_extract(payload,'$.Normal.Tokens') FROM native_account_doc WHERE domain='adventure_arad'")!);
        var again=await s.Reopen();
        Check.Equal(1L,(long)Sql(again,"SELECT json_extract(payload,'$.Gabriel.Open') FROM native_account_doc WHERE domain='adventure_arad'")!);
        var before=await again.Read();
        Check.True(before.Gabriel is {Open:true,Item:10316619u,Price:70,Purchased:0},before.Gabriel?.ToString()??"null");
        Check.Equal(500,before.Tokens);
        var body=BitConverter.GetBytes(10316619u);
        var bought=await again.Send(1803,0,payload:body);
        Check.Equal(430,bought.Result!.State.Normal.Tokens);
        Check.True(bought.Result.State.Gabriel is {Purchased:1,Open:true});
        Check.True(LocalItemRules.All(bought.Assets!).Any(i=>i.Template.TemplateId==10316619&&i.Count==1));
        await again.Send(1803,0,false,payload:body);
        await again.Send(1804,0,payload:[]);
        Check.True((await again.Read()).Gabriel is {Open:false,Item:0u,Price:0,Purchased:0});
        var reopened=await again.Reopen();
        var after=await reopened.Read();
        Check.Equal(430,after.Tokens);
        Check.True(after.Gabriel is {Open:false,Purchased:0});
    }

    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Adventure growth capsule C1491 claims units, adds character exp and spends native capsule",GrowthCapsule);
    }

    private static async Task GrowthCapsule()
    {
        using var scope=LocalAccountContext.Use("adventure04");
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var progression=new LocalProgressionCatalog(pvf);progression.Prepare([0]);
        var skills=new LocalSkillCatalog(pvf);skills.Prepare([0]);
        var s=await Create("capsule");
        const string me="(SELECT native_id FROM s9a1_accounts WHERE local_key='adventure04')";
        Sql(s,"INSERT INTO native_adventure_growth_capsule(account_id,experience) SELECT native_id,23382990 FROM s9a1_accounts WHERE local_key='adventure04'");
        s.Progression=progression;s.Skills=skills;
        foreach(byte level in new byte[]{1,36,49,95,99,100})
        {
            await s.Fixture.Save(s.Fixture.Account.Selected! with {Level=level},s.Fixture.Assets);
            await s.Send(1491,accepted:false);
            Check.Equal(23382990L,(long)Sql(s,$"SELECT experience FROM native_adventure_growth_capsule WHERE account_id={me}")!);
        }
        var grown=s.Fixture.Account.Selected! with {Level=50};
        await s.Fixture.Save(grown,s.Fixture.Assets);
        var opened=await s.Send(1395,s.Fixture.Account.Selected!.Id);
        Check.Equal((ulong)23382990,opened.Profile!.CapsuleExperience);
        long beforeAccountExp=(long)Sql(s,$"SELECT experience FROM native_adventure_account WHERE account_id={me}")!;
        var claimed=await s.Send(1491);
        Check.Equal(0UL,claimed.Profile!.CapsuleExperience);
        Check.True(claimed.Account.Selected!.Gameplay.Progression.Experience-grown.Gameplay.Progression.Experience==2_000_000UL);
        Check.Equal((byte)50,claimed.Account.Selected.Level);
        Check.Equal(0L,(long)Sql(s,$"SELECT experience FROM native_adventure_growth_capsule WHERE account_id={me}")!);
        Check.True((long)Sql(s,$"SELECT experience FROM native_adventure_account WHERE account_id={me}")!>beforeAccountExp);
        await s.Send(1491,accepted:false);
        var again=await s.Reopen();
        again.Progression=progression;again.Skills=skills;
        var after=await again.Send(1395,again.Fixture.Account.Selected!.Id);
        Check.Equal(0UL,after.Profile!.CapsuleExperience);
        // 一次最多领十份。同序号重试时仍有两份可领，不能把它们也用掉。
        await again.Fixture.Save(again.Fixture.Account.Selected! with {Level=94},again.Fixture.Assets);
        Sql(again,$"UPDATE native_adventure_growth_capsule SET experience={12*LocalAdventureGrowthCapsule.Unit} WHERE account_id={me}");
        var first=await again.Send(1491);
        Check.Equal(2*LocalAdventureGrowthCapsule.Unit,first.Profile!.CapsuleExperience);
        Check.Equal("Repeated",(await again.Send(1491,accepted:false,sequence:again.Sequence)).Reason!);
        Check.Equal((long)(2*LocalAdventureGrowthCapsule.Unit),(long)Sql(again,$"SELECT experience FROM native_adventure_growth_capsule WHERE account_id={me}")!);
        Check.Equal(0UL,(await again.Send(1491)).Profile!.CapsuleExperience);
        await NativeGrowthCapsule(again,progression,skills,me);
    }

    private static async Task FoldLegacy()
    {
        var s=await Create("fold");
        string row="74"+new string('0',40)+"EF030000"+new string('0',88);
        Sql(s,$$$"""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'adventure_arad','{"Season":7,"Capsules":1,"Traits":[1,0,0,0],"Normal":{"Tokens":3,"LimitedDay":20300402,"Run":null},"Roles":[{"Id":7,"Character":0,"Template":6,"Job":7,"Branch":4,"Grade":0,"Experience":5},{"Id":2007,"Character":0,"Template":6,"Job":7,"Branch":4,"Grade":2}],"Parties":[{"Slot":2,"Members":[2007,0,0,0],"Name":""}]}','x'
            FROM s9a1_accounts;
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'adventure_mercenary','{"Capsules":17,"FreeRecruit":true,"Normal":{"Tokens":60,"LoginDay":0},"Roles":[{"Id":7,"Character":0,"Template":6,"Job":7,"Branch":4,"Grade":0,"Experience":9},{"Id":1007,"Character":0,"Template":6,"Job":7,"Branch":4,"Grade":1}],"S9A1RubyBalance":4,"S9A1Parties":{"1":"{{{row}}}"},"S9A1SquadRun":{"Region":1}}','x'
            FROM s9a1_accounts
            """);
        string Doc(string domain)=>(string)Sql(s,$"SELECT payload FROM native_account_doc WHERE domain='{domain}'")!;
        string legacy=Doc("adventure_mercenary");
        void Verify(LocalMercenaryState state)
        {
            Check.Equal((17,true,4),(state.Capsules,state.FreeRecruit,state.Rubies));
            Check.True(state.Roles.Select(r=>(r.Id,r.Experience)).SequenceEqual([(7,9L),(1007,0L),(2007,0L)]));
            Check.True(state.Parties.Select(p=>(p.Slot,p.Name,p.Members[0])).SequenceEqual([(2,"",2007L),(1,"t",1007L)]));
            Check.True(state.Normal.Run is null);
        }
        Verify(await s.Read());
        Check.Equal(160,(await s.Send(1805)).Profile!.Mercenary.Tokens);
        var body=new byte[80];
        body[0]=5;body[25]=7;
        await s.Send(1798,5,payload:body);
        var native=System.Text.Json.Nodes.JsonNode.Parse(Doc("adventure_arad"))!.AsObject();
        Check.True(!native.ContainsKey("S9A1Parties")&&!native.ContainsKey("S9A1SquadRun")&&(bool)native["S9A1MercenaryMerged"]!);
        Check.Equal((7,20300402,1),((int)native["Season"]!,(int)native["Normal"]!["LimitedDay"]!,(int)native["Traits"]![0]!));
        Check.Equal("""{"Slot":5,"Members":[7,0,0,0],"Name":""}""",native["Parties"]![2]!.ToJsonString());
        // 旧文档留着但不再生效，之后的内容只看 adventure_arad。
        Check.Equal(legacy,Doc("adventure_mercenary"));
        Sql(s,"UPDATE native_account_doc SET payload='{\"Capsules\":99}' WHERE domain='adventure_mercenary'");
        s=await s.Reopen();
        var restored=await s.Read();
        Verify(restored with {Parties=restored.Parties.RemoveAt(2)});
        Check.Equal(160,restored.Tokens);
        // 开战记录写进 Normal.Run；断线重登后旧记录不挡新的开战。
        var battle=new byte[72];
        battle[0]=1;battle[4]=1;battle[28]=7;
        await s.Send(1793,1,payload:battle);
        string? Lease()=>Sql(s,"SELECT json_extract(payload,'$.Normal.Run.Lease') FROM native_account_doc WHERE domain='adventure_arad'") as string;
        Check.Equal(s.Fixture.Account.OwnerGuid.ToString("N"),Lease()!);
        await s.Send(1793,1,false,payload:battle);
        s=await s.Reopen();
        await s.Send(1793,1,payload:battle);
        Check.Equal(s.Fixture.Account.OwnerGuid.ToString("N"),Lease()!);
        s.Now=s.Now.AddSeconds(9);
        Check.Equal(9,(await s.Send(1794,2)).Result!.AddedTokens);
        Check.True(Lease() is null);
        await s.Send(1794,2,false);
    }

    private static async Task Observe()
    {
        var s=await Create("observe");
        string Doc()=>(string)Sql(s,"SELECT payload FROM native_account_doc WHERE domain='adventure_expedition'")!;
        System.Text.Json.Nodes.JsonNode Field(string name)=>System.Text.Json.Nodes.JsonNode.Parse(Doc())![name]!;
        // Start 是 05:59:59，仍算前一个游戏日。
        Sql(s,"UPDATE native_adventure_account SET experience=45000009");
        var first=(await s.Send(1331)).Profile!;
        Check.Equal((3u,9L,1u),(first.Valor,first.ValorRemainder,first.Days));
        Check.Equal((20300402,new DateOnly(2030,4,2).DayNumber,45000009L,9L,203004),((int)Field("RotationDay"),(int)Field("LastLoginDay"),
            (long)Field("CountedExperience"),(long)Field("ValorRemainder"),(int)Field("Month")));
        Check.Equal("""{"Area":1,"Attributes":"/w=="}""",Field("Rotation")[0]!.ToJsonString());
        Check.Equal(6,Field("Rotation").AsArray().Count);
        string unchanged=Doc();
        await s.Send(1331);
        Check.Equal(unchanged,Doc());
        // 新增经验在读档时就折算，商店消费把折算位置一起写回，不会重复累计。
        Sql(s,"UPDATE native_adventure_account SET experience=60000010");
        Check.Equal(4u,(await s.Send(1395,s.Fixture.Account.Selected!.Id)).Profile!.Valor);
        Check.Equal(unchanged,Doc());
        var body=new byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),10303908);body[5]=1;
        Check.Equal(3u,(await s.Send(1406,-1,payload:body)).Profile!.Valor);
        Check.Equal((60000010L,10L),((long)Field("CountedExperience"),(long)Field("ValorRemainder")));
        Check.Equal(3u,(await s.Send(1331)).Profile!.Valor);
        s.Now=Start.AddSeconds(1);
        Check.Equal(2u,(await s.Send(1331)).Profile!.Days);
        Check.Equal(20300403,(int)Field("RotationDay"));
        Check.Equal(1,Field("Purchases").AsArray().Count);
        s.Now=Start.AddDays(3);
        Check.Equal(1u,(await s.Send(1331)).Profile!.Days);
        // 存档日期比本机时钟新时登录天数不动。
        s.Now=Start.AddDays(1);
        Check.Equal(1u,(await s.Send(1331)).Profile!.Days);
        Check.Equal(new DateOnly(2030,4,5).DayNumber,(int)Field("LastLoginDay"));
    }

    private static async Task RaidSquads()
    {
        var s=await Create("squads");
        var store=s.Fixture.Store;
        long native=(long)Sql(s,"SELECT id FROM character LIMIT 1")!;
        System.Collections.Immutable.ImmutableArray<int> zero=[..new int[30]];
        LocalRaidSquad apc=new(2,[null,new(0,zero,true,1),new(0,zero,true,4),new(0,zero,true,3)]);
        LocalRaidSquad own=new(1,[new(native,zero.SetItem(29,5),false,0),null,null,null]);
        Check.True((await store.ReadRaidSquadsAsync(s.Fixture.Account,default)).IsEmpty);
        Check.Equal(1,(await store.WriteRaidSquadAsync(s.Fixture.Account,apc,350,default))!.Value.Length);
        Check.Equal(2,(await store.WriteRaidSquadAsync(s.Fixture.Account,own,351,default))!.Value.Length);
        Check.True(await store.WriteRaidSquadAsync(s.Fixture.Account,own with {Members=[new(native+999,zero,false,0),null,null,null]},352,default) is null);
        var doc=System.Text.Json.Nodes.JsonNode.Parse((string)Sql(s,"SELECT payload FROM native_account_doc WHERE domain='raid_squad'")!)!["Kinds"]!;
        Check.True(doc["2"]![0] is null);
        Check.Equal("{\"CharacterId\":0,\"Skills\":["+string.Join(',',new int[30])+"],\"IsEventApc\":true,\"EventApcId\":1}",doc["2"]![1]!.ToJsonString());
        Check.Equal("{\"Lease\":\""+s.Fixture.Account.OwnerGuid.ToString("N")+"\",\"Frame\":351}",
            (string)Sql(s,$"SELECT payload FROM native_character_doc WHERE domain='raid_squad_write' AND character_id={native}")!);
        var old=s;
        s=await s.Reopen();
        var restored=await store.ReadRaidSquadsAsync(s.Fixture.Account,default);
        Check.True(restored.Select(x=>x.Kind).Order().SequenceEqual([1,2]));
        Check.Equal((native,5),(restored.Single(x=>x.Kind==1).Members[0]!.CharacterId,restored.Single(x=>x.Kind==1).Members[0]!.Skills[29]));
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>store.WriteRaidSquadAsync(old.Fixture.Account,apc,353,default));
    }
}
