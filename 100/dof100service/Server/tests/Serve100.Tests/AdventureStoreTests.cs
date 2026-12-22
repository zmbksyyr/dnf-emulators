using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Support welcome claim order, rollback, duplicate and cold login",SupportClaim);
        yield return("Support existing period, stale claim and unrelated progress survive",SupportExisting);
        yield return("Adventure native session bootstrap, padded requests, failure and committed notice order",NativeRoutes);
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
        yield return("Adventure shop C1406 spends valor and coins, grants items and keeps the expedition document",ShopPurchase);
    }

    // One possible unit and grade make the number of duplicates independent of RNG.
    private static readonly LocalMercenaryRules Rules=new([new(6,7,4)],[10000,0,0,0],[1,3,5,7],[400,800,1200,1600],
        [[11],[22],[33],[44]],1,1000,1,2000,1,10,100,10000,100,150)
    {
        Shop=[new(0,10303908,1,1,7,new(10303908,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new('A',64))),
            new(3,10316425,1,60,10,new(10316425,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new('B',64)))]
    };
    private static readonly DateTimeOffset Start=new(2030,4,3,5,59,59,TimeSpan.FromHours(8));

    private sealed class Session(LocalGmGameTests.Fixture f)
    {
        public DateTimeOffset Now=Start;
        public LocalGmGameTests.Fixture Fixture=>f;
        public LocalAdventureExecutor Executor=>new(f.Store,Rules,new FoundationExecutor(),()=>Now);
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
            next.Now=Now;
            return next;
        }
    }

    private static async Task<Session> Connect(string path)
    {
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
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
        LEFT JOIN native_account_doc d ON d.account_id=m.native_id AND d.domain='adventure_mercenary'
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
            WHERE d.domain='adventure_mercenary' AND a.local_key<>'adventure01'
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
        Check.Equal(5L,(long)Sql(s,"SELECT json_extract(payload,'$.Other') FROM native_account_doc WHERE domain='adventure_mercenary'")!);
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
        await s.Send(1795,1);
        Check.Equal(1L,Trait(0));
        Check.Equal(7L,(long)Sql(s,"SELECT json_extract(payload,'$.Season') FROM native_account_doc WHERE domain='adventure_arad'")!);
        Check.Equal(2L,(long)Sql(s,"SELECT json_extract(payload,'$.Other.Nested[1]') FROM native_account_doc WHERE domain='adventure_arad'")!);
        Check.Equal(4L,(long)Sql(s,"SELECT json_array_length(payload,'$.Traits') FROM native_account_doc WHERE domain='adventure_arad'")!);
        Check.True((await s.Send(1395,s.Fixture.Account.Selected!.Id)).Profile!.Arad.Traits.SequenceEqual([1,0,0,0]));
        string applied=Payload();
        await s.Send(1795,1,false);
        foreach(int unsupported in new[]{-1,0,2,3,5})await s.Send(1795,unsupported,false);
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
        await absent.Send(1795,1);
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
}
