using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// Synthetic catalog; real file SQLite verifies ownership, CAS, receipts and rollback.
internal static class FateExchangeStorageTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate exchange schema13 appends empty ledger preserving complete v12 data and objects",Upgrade);
        yield return("Fate exchange schema13 DDL fault cancellation and protected definition rejection preserve database",MigrationFailures);
        yield return("Fate exchange SQLite account quota permanent receipts dual revisions merge and pure reload",Purchases);
        yield return("Fate exchange original prepared transaction rejects write faults hidden history and deferred COMMIT",WriteFailures);
        yield return("Fate exchange prepared disposal cancellation stale shared facts and reconnect preserve atomic purchase",PreparedRollback);
    }
    private static readonly string Hash=new('A',64);
    private static readonly string ProductHash=new('B',64),MaterialHash=new('C',64);
    private static LocalItemTemplate Material=>new(490023498,LocalItemKind.Stackable,121,176,ushort.MaxValue,int.MaxValue,0,1,ushort.MaxValue,MaterialHash)
        {AccountCommonInventory=true};
    private static LocalItemTemplate Product(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,ushort.MaxValue,ProductHash);
    internal static LocalFateExchangeDefinition Definition()=>new([new(400001285,400000197,38,1),new(400001286,400000199,135,0)],
        LocalFateExchangeRules.Products.ToImmutableDictionary(p=>p.Key,p=>new LocalFateExchangeOffer(Product(p.Key),Material,p.Value.Cost,p.Value.Period,"2030-11-11 06:00:00")),Hash,true);
    private static LocalNpcBuyCommand Buy(uint product,uint npc=400001285,uint shop=400000197)=>new(1,product,1,npc,shop);
    private static string NewPath()=>Path.Combine(Program.Work,"fate-exchange-"+Guid.NewGuid().ToString("N")+".db");
    private static SqliteConnection Open(string path)
    {
        _=new SqliteStateStore(path);var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());
        db.Open();return db;
    }
    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? transaction=null)
    {using var command=db.CreateCommand();command.Transaction=transaction;command.CommandText=sql;command.ExecuteNonQuery();}
    private static void Sql(string path,string sql){using var db=Open(path);Sql(db,sql);}
    private static long Number(string path,string sql)
    {using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;return Convert.ToInt64(command.ExecuteScalar());}
    private static string Rows(SqliteConnection db,string sql)
    {
        using var command=db.CreateCommand();command.CommandText=sql;using var reader=command.ExecuteReader();var rows=new List<string>();
        while(reader.Read())rows.Add(JsonSerializer.Serialize(Enumerable.Range(0,reader.FieldCount).Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray()));
        return string.Join('\n',rows);
    }
    private static string Durable(string path,bool schema=false)
    {
        using var db=Open(path);var rows=new List<string>();
        if(schema)rows.Add(Rows(db,"SELECT name,type,tbl_name,sql FROM sqlite_schema ORDER BY name"));
        foreach(string table in new[]{"local_entry_accounts","local_entry_characters","local_weapon_assets","local_item_assets","local_asset_sequences","next_schema_modules"})
            rows.Add(Rows(db,"SELECT rowid,* FROM "+table+" ORDER BY rowid"));
        if(Number(path,"SELECT COUNT(*) FROM sqlite_schema WHERE name='local_fate_exchange_purchases'")!=0)
            rows.Add(Rows(db,"SELECT rowid,* FROM local_fate_exchange_purchases ORDER BY rowid"));
        return string.Join('\n',rows);
    }
    private static async Task<string> V12()
    {
        string path=NewPath();using var db=Open(path);
        Sql(db,"CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));INSERT INTO next_schema_metadata VALUES('serve100-next',1);PRAGMA user_version=1;");
        using(var transaction=db.BeginTransaction())
        {
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(12))await step.Apply(db,transaction,default);
            Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',12)",transaction);transaction.Commit();
        }
        Sql(db,"""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                resource_hash,town,area,x,y,direction,state,wire_tail,receipts_json)
            VALUES(1,'local',0,'Preserve','preserve',0,100,1,9,'{"Values":{}}',
                'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',38,1,454,207,5,0,100,
                '{"fate-exchange:4171:490023504:0:":{"Key":"fate-exchange:4171:490023504:0:","Input":"old-role-only","Result":"not-account-evidence","Revision":9,"Grants":[]}}');
            INSERT INTO local_weapon_assets(character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                minimum_level,usable_jobs,resource_hash,location,slot,raw119,attributes_json,detail,weapon_qualification_json)
            VALUES(1,'112233445566778899aabbccddeeff00',123,17,50,50,1,65535,
                'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',0,9,randomblob(119),'null',X'0102ff',
                '{"Verified":true,"Jobs":[{"Job":0,"Skill":1}]}');
            CREATE TABLE exchange_retained_owner(uid TEXT REFERENCES local_weapon_assets(instance_id));
            INSERT INTO exchange_retained_owner VALUES('112233445566778899aabbccddeeff00');
            CREATE VIEW exchange_retained_view AS SELECT instance_id,raw119,weapon_qualification_json FROM local_weapon_assets;
            CREATE INDEX exchange_retained_index ON local_weapon_assets(template_id);
            CREATE TABLE exchange_audit(uid TEXT NOT NULL);
            CREATE TRIGGER exchange_retained_trigger AFTER UPDATE ON local_item_assets BEGIN INSERT INTO exchange_audit VALUES(NEW.instance_id); END;
            UPDATE local_asset_sequences SET next=17;
            UPDATE local_entry_accounts SET asset_revision=7,cera=31;
            """);
        using var insert=db.CreateCommand();insert.CommandText="""
            INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
            VALUES(NULL,'22222222222222222222222222222222',$template,1000,45,49,$attributes,randomblob(119),X'1122');
            """;
        insert.Parameters.AddWithValue("$template",JsonSerializer.Serialize(Material));insert.Parameters.AddWithValue("$attributes",JsonSerializer.Serialize(new LocalItemAttributes(0,0)));insert.ExecuteNonQuery();return path;
    }
    private static async Task Upgrade()
    {
        const string accountSql="SELECT account,owner,epoch,phase,selected_id,cera,asset_revision,cargo_capacity,game_options FROM local_entry_accounts";
        string path=await V12();string before;using(var db=Open(path))before=Rows(db,"SELECT rowid,* FROM local_weapon_assets")+Rows(db,"SELECT rowid,* FROM local_item_assets")
            +Rows(db,accountSql)+Rows(db,"SELECT * FROM local_entry_characters")+Rows(db,"SELECT * FROM local_asset_sequences");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);await store.InitializeLocalEntryAsync(default);
        using(var db=Open(path))
        {
            Check.Equal(before,Rows(db,"SELECT rowid,* FROM local_weapon_assets")+Rows(db,"SELECT rowid,* FROM local_item_assets")
                +Rows(db,accountSql)+Rows(db,"SELECT * FROM local_entry_characters")+Rows(db,"SELECT * FROM local_asset_sequences"));
            Check.Equal(1,Rows(db,"PRAGMA foreign_key_list('local_fate_exchange_purchases')").Split('\n').Length);
            Check.True(Rows(db,"PRAGMA foreign_key_list('local_fate_exchange_purchases')").Contains("local_entry_accounts"));
        }
        Check.Equal((long)SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Count,Number(path,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        Check.Equal(1L,Number(path,"SELECT COUNT(*) FROM local_entry_accounts WHERE oculus_guide_bindings_json='[]'"));
        Check.Equal(0L,Number(path,"SELECT COUNT(*) FROM local_fate_exchange_purchases"));
        Check.Equal(3L,Number(path,"SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('exchange_retained_view','exchange_retained_index','exchange_retained_trigger')"));
        using var login=await store.PrepareLoginAsync(Guid.NewGuid(),default);login.Commit();
        Check.True(login.Proposed.Selected is null);Check.Equal(0L,login.Proposed.Exchange.Total);
        Check.Equal(0,login.Proposed.Exchange.Latest.Length);Check.Equal(7L,login.Proposed.AssetRevision);
    }
    private static async Task MigrationFailures()
    {
        foreach(bool cancel in new[]{false,true})
        {
            string path=await V12();string before=Durable(path,true);using var cts=new CancellationTokenSource();
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var published=steps[12];
            steps[12]=published with {Apply=async(db,transaction,token)=>{await published.Apply(db,transaction,token);
                Sql(db,"UPDATE local_asset_sequences SET next=23",transaction);if(cancel)cts.Cancel();else throw new InvalidOperationException("injected after schema13 DDL");}};
            using(var db=Open(path))
                if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
                else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(before,Durable(path,true));await new SqliteStateStore(path).InitializeLocalEntryAsync(default);
        }
        foreach(string trigger in new[]{"next_fate_exchange_no_update","next_fate_exchange_no_delete"})
        {
            string path=NewPath();var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
            string operation=trigger.EndsWith("update",StringComparison.Ordinal)?"UPDATE":"DELETE";
            Sql(path,"DROP TRIGGER "+trigger+";CREATE TRIGGER "+trigger+" BEFORE "+operation+" ON local_fate_exchange_purchases BEGIN SELECT 1; END;");
            string before=Durable(path,true);await Check.ThrowsAsync<InvalidDataException>(()=>store.InitializeLocalEntryAsync(default));Check.Equal(before,Durable(path,true));
        }
        string future=NewPath();var futureStore=new SqliteStateStore(future);await futureStore.InitializeLocalEntryAsync(default);
        int futureVersion=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Count+1;
        Sql(future,"UPDATE next_schema_modules SET version="+futureVersion+" WHERE module='local-entry'");string unchanged=Durable(future,true);
        await Check.ThrowsAsync<InvalidDataException>(()=>futureStore.InitializeLocalEntryAsync(default));Check.Equal(unchanged,Durable(future,true));
    }
    internal sealed class Fixture
    {
        public required string Path;public required SqliteStateStore Store;public required LocalAccountSnapshot Account;public required LocalAssetsSnapshot Assets;
        public static async Task<Fixture> Create()
        {
            string path=NewPath();var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
            using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
            foreach(string name in new[]{"ExchangeOne","ExchangeTwo"})using(var create=await store.PrepareCreateAsync(account,name,new(0,new(ImmutableDictionary<string,long>.Empty),Hash),1,default))
                {create.Commit();account=create.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[0],Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();account=select.Proposed;}
            var fixture=new Fixture{Path=path,Store=store,Account=account,Assets=await store.ReadAssetsAsync(account,default)};
            await fixture.Save(fixture.Assets,fixture.Account.Selected! with {Level=100,State=0});
            await fixture.Save(LocalAssetsRules.PlanGrant(fixture.Account,fixture.Assets,new LocalAssetGrant(Material,1000,new(0,0))));return fixture;
        }
        public async Task Save(LocalAssetsSnapshot planned,LocalCharacter? character=null)
        {
            using var write=await Store.PrepareGameplayChangeAsync(Account,Assets,character??Account.Selected!,planned,default);
            write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;
        }
        public async Task Select(int index)
        {
            using(var list=await Store.PrepareSaveAsync(Account,Account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();Account=list.Proposed;}
            using(var select=await Store.PrepareSaveAsync(Account,Account with {Selected=Account.Characters[index],Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();Account=select.Proposed;}
            Assets=await Store.ReadAssetsAsync(Account,default);if(Account.Selected!.Level<100)await Save(Assets,Account.Selected with {Level=100,State=0});
        }
        public async Task MoveShop(bool camp)
        {
            var character=Account.Selected! with {Town=camp?(ushort)135:(ushort)38,Area=camp?(ushort)0:(ushort)1,Revision=checked(Account.Selected!.Revision+1)};
            using var move=await Store.PrepareSaveAsync(Account,Account with {Selected=character,Characters=Account.Characters.Select(c=>c.Id==character.Id?character:c).ToImmutableArray()},false,default);
            move.Commit();Account=move.Proposed;Assets=await Store.ReadAssetsAsync(Account,default);
        }
        public LocalAssetsSnapshot Plan(uint product,DateTimeOffset now)=>LocalFateExchangeRules.Plan(Account,Assets,Definition(),
            Account.Selected!.Town==135?Buy(product,400001286,400000199):Buy(product),now);
    }
    private static async Task Purchases()
    {
        var f=await Fixture.Create();uint product=490023506;var now=new DateTimeOffset(2026,10,14,7,0,0,TimeSpan.FromHours(8));
        await f.Save(LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Product(product),2,new(0,0))));
        var before=f.Assets;var source=before.Items.Single(i=>i.Location==45);var target=before.Items.Single(i=>i.Location==0);var planned=f.Plan(product,now);
        Check.Equal(Hash,planned.PendingExchange!.ResourceHash);Check.Equal(ProductHash,planned.PendingExchange.Offer.Product.ResourceHash);
        Check.Equal(MaterialHash,planned.PendingExchange.Offer.Material.ResourceHash);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,planned,default))
        {
            Check.True(LocalAssetsRules.MatchesMaterialization(before,planned,write.ProposedAssets));
            Check.Equal(before.Revision+1,write.ProposedAssets.Revision);Check.Equal(before.AccountRevision+1,write.ProposedAssets.AccountRevision);
            Check.True(write.ProposedAssets.PendingExchange is null);Check.Equal(1L,write.ProposedAccount.Exchange.Total);
            var receipt=write.ProposedAssets.Exchange.Latest.Single().Receipt;Check.Equal(target.InstanceId,receipt.Grants.Single().InstanceId);
            Check.Equal(write.ProposedAssets.Revision,receipt.Revision);Check.Equal(0,write.ProposedAssets.Receipts.Count);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        Check.Equal(target.InstanceId,f.Assets.Items.Single(i=>i.Location==0).InstanceId);Check.Equal((uint)3,f.Assets.Items.Single(i=>i.Location==0).Count);
        Check.Equal(source.InstanceId,f.Assets.Items.Single(i=>i.Location==45).InstanceId);Check.Equal((uint)985,f.Assets.Items.Single(i=>i.Location==45).Count);
        string durable=Durable(f.Path);
        Check.Throws<SqliteException>(()=>Sql(f.Path,"""
            INSERT INTO local_fate_exchange_purchases
            SELECT account,event_id,product_id,period,'20261015',purchased,buyer_character_id,account_revision+1,character_revision,
                'fate-exchange:4171:'||product_id||':'||period||':20261015',
                json_set(receipt_input_json,'$.PeriodKey','20261015','$.PlannedAt',json_extract(receipt_input_json,'$.PlannedAt')+86400),
                json_set(receipt_result_json,'$.Template.ResourceHash','DDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDD'),receipt_grants_json
            FROM local_fate_exchange_purchases;
            """));
        Check.Equal(durable,Durable(f.Path));
        for(int i=0;i<3;i++)
        {
            var account=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);var assets=await f.Store.ReadAssetsAsync(account,default);
            Check.Equal(1,LocalFateExchangeRules.Purchased(account.Exchange,product,now));Check.True(LocalFateExchangeRules.Same(account.Exchange,assets.Exchange));
        }
        Check.Equal(durable,Durable(f.Path));Check.Throws<InvalidDataException>(()=>f.Plan(product,now));
        await f.Select(1);await f.MoveShop(true);Check.Equal(1L,f.Assets.Exchange.Total);Check.Throws<InvalidDataException>(()=>f.Plan(product,now));
        var second=f.Plan(product,now.AddDays(1));await f.Save(second);Check.Equal(2L,f.Account.Exchange.Total);Check.Equal("20261015",f.Account.Exchange.Latest.Single().PeriodKey);
        Check.Equal(2L,Number(f.Path,"SELECT COUNT(*) FROM local_fate_exchange_purchases"));
        Check.Equal(1L,Number(f.Path,"SELECT COUNT(*) FROM local_fate_exchange_purchases WHERE period_key='20261014'"));
        Check.Throws<SqliteException>(()=>Sql(f.Path,"UPDATE local_fate_exchange_purchases SET purchased=1"));
        Check.Throws<SqliteException>(()=>Sql(f.Path,"DELETE FROM local_fate_exchange_purchases"));
        await f.Select(0);var weekly=f.Plan(490023507,now);await f.Save(weekly);await f.Save(f.Plan(490023507,now.AddDays(1)));
        Check.Equal(4L,f.Account.Exchange.Total);Check.Equal(2,f.Account.Exchange.Latest.Length);
        using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();f.Account=list.Proposed;Check.Equal(4L,list.Proposed.Exchange.Total);}
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))
        {login.Commit();Check.True(login.Proposed.Selected is null);Check.True(LocalFateExchangeRules.Same(f.Account.Exchange,login.Proposed.Exchange));}
        using var handle=new FileStream(f.Path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(handle.Length>0);
    }
    private static async Task WriteFailures()
    {
        string[] faults=[
            "CREATE TRIGGER exchange_fault AFTER UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'after character CAS'); END",
            "CREATE TRIGGER exchange_fault AFTER UPDATE OF asset_revision ON local_entry_accounts BEGIN SELECT RAISE(ABORT,'after account CAS'); END",
            "CREATE TRIGGER exchange_fault AFTER UPDATE ON local_item_assets WHEN NEW.location=45 BEGIN SELECT RAISE(ABORT,'after debit'); END",
            "CREATE TRIGGER exchange_fault AFTER INSERT ON local_item_assets WHEN NEW.location=0 BEGIN SELECT RAISE(ABORT,'after reward'); END",
            "CREATE TRIGGER exchange_fault AFTER INSERT ON local_fate_exchange_purchases BEGIN SELECT RAISE(ABORT,'after receipt'); END"];
        foreach(string fault in faults)
        {
            var f=await Fixture.Create();string before=Durable(f.Path);Sql(f.Path,fault);var plan=f.Plan(490023506,DateTimeOffset.Parse("2026-10-15T07:00:00+08:00"));
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,plan,default);});
            Check.Equal(before,Durable(f.Path));Sql(f.Path,"DROP TRIGGER exchange_fault");await f.Save(plan);Check.Equal(1L,f.Account.Exchange.Total);
        }
        {
            var f=await Fixture.Create();string before=Durable(f.Path);Sql(f.Path,"""
                CREATE TRIGGER exchange_hidden AFTER INSERT ON local_fate_exchange_purchases BEGIN
                    INSERT INTO local_fate_exchange_purchases SELECT account,event_id,product_id,period,'20260101',purchased,buyer_character_id,
                        account_revision-1,character_revision, 'fate-exchange:4171:'||product_id||':'||period||':20260101',
                        json_set(receipt_input_json,'$.PeriodKey','20260101','$.PlannedAt',CAST(strftime('%s','2026-01-01T07:00:00+08:00') AS INTEGER)),
                        receipt_result_json,receipt_grants_json FROM local_fate_exchange_purchases WHERE rowid=NEW.rowid;
                END;
                """);
            var plan=f.Plan(490023506,DateTimeOffset.Parse("2026-10-15T07:00:00+08:00"));
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,plan,default);});
            Check.Equal(before,Durable(f.Path));Check.Equal(0L,Number(f.Path,"SELECT COUNT(*) FROM local_fate_exchange_purchases"));
        }
        {
            var f=await Fixture.Create();string before=Durable(f.Path);Sql(f.Path,"""
                CREATE TABLE exchange_fault_parent(id INTEGER PRIMARY KEY);
                CREATE TABLE exchange_fault_child(id INTEGER REFERENCES exchange_fault_parent(id) DEFERRABLE INITIALLY DEFERRED);
                CREATE TRIGGER exchange_fault AFTER INSERT ON local_fate_exchange_purchases BEGIN INSERT INTO exchange_fault_child VALUES(999); END;
                """);
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,f.Plan(490023504,DateTimeOffset.UtcNow),default))
                Check.Throws<LocalEntryPersistenceException>(()=>write.Commit());
            Check.Equal(before,Durable(f.Path));Check.Equal(0L,Number(f.Path,"SELECT COUNT(*) FROM exchange_fault_child"));
        }
    }
    private static async Task PreparedRollback()
    {
        var f=await Fixture.Create();string before=Durable(f.Path);var now=DateTimeOffset.Parse("2026-10-15T07:00:00+08:00");var plan=f.Plan(490023506,now);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,plan,default))
            Check.Equal(1L,write.ProposedAssets.Exchange.Total);
        Check.Equal(before,Durable(f.Path));
        using(var cancellation=new CancellationTokenSource())
        {
            cancellation.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>
            {using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,plan,cancellation.Token);});
        }
        Check.Equal(before,Durable(f.Path));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,plan,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Exchange=plan.Exchange},false,default);});
        var oldAccount=f.Account;var oldAssets=f.Assets;await f.Save(plan);Check.Equal(1L,f.Account.Exchange.Total);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(oldAccount,oldAssets,oldAccount.Selected!,plan,default);});
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        Check.Equal(1L,f.Account.Exchange.Total);await f.Select(1);Check.Throws<InvalidDataException>(()=>f.Plan(490023506,now));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await f.Store.ReadAssetsAsync(oldAccount,default));
        using var handle=new FileStream(f.Path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(handle.Length>0);
    }
}
