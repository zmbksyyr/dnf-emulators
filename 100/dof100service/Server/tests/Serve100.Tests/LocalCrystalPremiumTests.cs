using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalCrystalPremiumTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Crystal97 purchase exact quote atomic rollback renewal expiry and cold restore",Purchase);
        yield return("Crystal97 schema28 preserves old deadlines rowids auxiliary objects and rolls back upgrade failures",Migration);
        yield return("Crystal schema28 accepts main26 main27 and exact legacy Crystal26 Crystal27 with full asset preservation and read-only foreign module validation",MigrationCompatibility);
        yield return("Crystal legacy26 legacy27 strict catalog mismatch and missing main migrations failure cancellation roll back every fact",MigrationCompatibilityFailure);
    }
    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 Crystal103061 seven-day gold quote and premium source",Actual);}
    private static readonly DateTimeOffset Now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private sealed class Shop:ILocalCommerceCatalog
    {
        internal static LocalCashOffer Offer=>new(103061,10000389,1,0)
            {Gold=1_500_000,Premium=new(97,604800,LocalPremiumRules.CrystalSourceHash)};
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>id==103061?Offer:throw new InvalidDataException();
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint id)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private static async Task Purchase()
    {
        var f=await QuestCinematicTests.Fixture.Create("crystal97");var shop=new Shop();
        using(var fund=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:10_000_000-f.Assets.Gold)),default))
        {fund.Commit();f.Account=fund.ProposedAccount;f.Assets=fund.ProposedAssets;}
        LocalPremiumRules.RequireOffer(Shop.Offer);
        Check.Throws<InvalidDataException>(()=>LocalPremiumRules.RequireOffer(Shop.Offer with {Gold=1}));
        Check.Throws<InvalidDataException>(()=>LocalPremiumRules.RequireOffer(Shop.Offer with {Premium=new(97,259200,LocalPremiumRules.CrystalSourceHash)}));
        Check.Throws<InvalidDataException>(()=>LocalPremiumRules.RequireOffer(Shop.Offer with {TemplateId=10000387}));
        Check.Throws<InvalidDataException>(()=>LocalPremiumRules.Validate(new(){CrystalExpiresAt=-1}));
        var request=new LocalPremiumPurchase([new(103061,0,255,255)],Now);
        var next=LocalPremiumRules.Plan(f.Account,f.Assets,request,shop);string initial=f.Facts();
        using(var rollback=await f.Store.PreparePremiumAsync(f.Account,f.Assets,next,request,shop,default)){}
        Check.Equal(initial,f.Facts());Check.Equal(0L,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.CrystalExpiresAt);
        f.Sql("CREATE TRIGGER reject_crystal BEFORE INSERT ON local_account_premium WHEN NEW.premium_type=97 BEGIN SELECT RAISE(ABORT,'crystal rollback'); END");
        bool rejected=false;
        try {using var fail=await f.Store.PreparePremiumAsync(f.Account,f.Assets,next,request,shop,default);}
        catch(LocalEntryPersistenceException error)
        {Check.True(error.InnerException is SqliteException sql&&sql.SqliteErrorCode==19&&sql.Message.Contains("crystal rollback",StringComparison.Ordinal));rejected=true;}
        Check.True(rejected);
        f.Sql("DROP TRIGGER reject_crystal");Check.Equal(initial,f.Facts());
        using(var paid=await f.Store.PreparePremiumAsync(f.Account,f.Assets,next,request,shop,default))
        {paid.Commit();f.Account=paid.ProposedAccount;f.Assets=paid.ProposedAssets;}
        Check.Equal(8_500_000L,f.Assets.Gold);Check.Equal(Now.ToUnixTimeSeconds()+604800,f.Account.Premium.CrystalExpiresAt);
        Check.Equal(0L,f.Account.Premium.ConquerorExpiresAt);Check.Equal(0L,f.Account.Premium.SkillMasterExpiresAt);
        Check.Equal(604800UL,LocalPremiumRules.Remaining(f.Account.Premium,97,Now));
        Check.Equal(0UL,LocalPremiumRules.Remaining(f.Account.Premium,97,Now.AddDays(7)));
        Check.Equal(0UL,LocalPremiumRules.Remaining(f.Account.Premium,97,Now.AddDays(8)));
        // A fresh store instance and new owner restore the saved account fact, not an in-memory entitlement.
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var restarted=new SqliteStateStore(f.File);await restarted.InitializeLocalEntryAsync(default);
        var restoredOwner=Guid.NewGuid();
        using(var login=await restarted.PrepareLoginAsync(restoredOwner,default))
        {login.Commit();Check.Equal(f.Account.Premium,login.Proposed.Premium);}
        await restarted.ReleaseOwnerAsync(restoredOwner,default);
        await f.Reconnect(Guid.NewGuid());
        next=LocalPremiumRules.Plan(f.Account,f.Assets,request,shop);
        Check.Equal(Now.ToUnixTimeSeconds()+1209600,next.Premium.CrystalExpiresAt);
        using(var renewal=await f.Store.PreparePremiumAsync(f.Account,f.Assets,next,request,shop,default))
        {renewal.Commit();f.Account=renewal.ProposedAccount;f.Assets=renewal.ProposedAssets;}
        Check.Equal(7_000_000L,f.Assets.Gold);await f.Reconnect(Guid.NewGuid());
        Check.Equal(Now.ToUnixTimeSeconds()+1209600,f.Account.Premium.CrystalExpiresAt);
        var reopened=LocalPremiumRules.Extend(f.Account.Premium,Shop.Offer.Premium!,Now.AddDays(20));
        Check.Equal(Now.AddDays(27).ToUnixTimeSeconds(),reopened.CrystalExpiresAt);
        Check.Bytes(Convert.FromHexString("020061803A090000000000"),LocalPremiumPackets.Status(97,604800));
        Check.Bytes(Convert.FromHexString("0200610000000000000000"),LocalPremiumPackets.Status(97,0));
        var view=new LocalCharacterView(1,"crystal",0,22,0,1,new byte[92],true);
        var selection=LocalEntryPackets.Select(view,crystalRemaining:604800);
        Check.Equal((byte)1,selection[17]);Check.Bytes(Convert.FromHexString("61803A090000000000"),selection.AsSpan(18,9).ToArray());
        selection=LocalEntryPackets.Select(view,conquerorRemaining:1,skillMasterRemaining:2,crystalRemaining:3);
        Check.Equal((byte)3,selection[17]);
        Check.Bytes(Convert.FromHexString("1601000000000000001B0200000000000000610300000000000000"),selection.AsSpan(18,27).ToArray());
    }
    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var command=db.CreateCommand();command.Transaction=tx;command.CommandText=sql;command.ExecuteNonQuery();}
    private static string Rows(SqliteConnection db,string sql)
    {
        using var command=db.CreateCommand();command.CommandText=sql;using var rows=command.ExecuteReader();var lines=new List<string>();
        while(rows.Read())lines.Add(JsonSerializer.Serialize(Enumerable.Range(0,rows.FieldCount).Select(i=>rows.IsDBNull(i)?null:rows.GetValue(i)).ToArray()));
        return string.Join('\n',lines);
    }
    private static string Image(SqliteConnection db)=>ItemQuickSlotMigrationTests.Image(db);
    private static async Task<SqliteConnection> V25()
    {
        string path=await ItemQuickSlotMigrationTests.V24();
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,ForeignKeys=true,Pooling=false}.ToString());db.Open();
        using(var tx=db.BeginTransaction())
        {
            await SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[24].Apply(db,tx,default);
            Sql(db,"UPDATE next_schema_modules SET version=25 WHERE module='local-entry'",tx);tx.Commit();
        }
        Sql(db,"""
            INSERT INTO local_account_premium(rowid,account,premium_type,expires_at) VALUES(73,'local',22,1800000001),(91,'local',27,1800000002);
            CREATE TABLE crystal_audit(value INTEGER NOT NULL);
            CREATE INDEX crystal_deadline_index ON local_account_premium(expires_at);
            CREATE TRIGGER crystal_premium_trigger AFTER INSERT ON local_account_premium BEGIN INSERT INTO crystal_audit VALUES(NEW.premium_type); END;
            CREATE VIEW crystal_premium_view AS SELECT rowid,* FROM local_account_premium;
            CREATE VIEW crystal_indirect_view AS SELECT premium_type,expires_at FROM crystal_premium_view;
            """);
        return db;
    }
    private static async Task Migration()
    {
        using(var db=await V25())
        {
            string prior=Rows(db,"SELECT rowid,* FROM local_account_premium ORDER BY rowid"),account=AccountFacts(db),
                extras=Rows(db,"SELECT type,name,sql FROM sqlite_schema WHERE name GLOB 'crystal_*' ORDER BY type,name");
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
            Check.Equal(prior,Rows(db,"SELECT rowid,* FROM local_account_premium ORDER BY rowid"));Check.Equal(account,AccountFacts(db));
            Check.Equal(extras,Rows(db,"SELECT type,name,sql FROM sqlite_schema WHERE name GLOB 'crystal_*' ORDER BY type,name"));
            Check.Equal("["+SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Count+"]",Rows(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));Check.Equal("",Rows(db,"SELECT * FROM crystal_audit"));
            Sql(db,"INSERT INTO local_account_premium VALUES('local',97,1800000003)");
            Check.Equal("[97]",Rows(db,"SELECT * FROM crystal_audit"));Check.Equal("[97,1800000003]",Rows(db,"SELECT * FROM crystal_indirect_view WHERE premium_type=97"));
            // 契约修复：premium_type 84（成长之契约）已是合法类型，非法值集合相应收缩。
            foreach(int invalid in new[]{0,96,98})Check.Throws<SqliteException>(()=>Sql(db,$"INSERT INTO local_account_premium VALUES('local',{invalid},1)"));
            Sql(db,"INSERT INTO local_account_premium VALUES('local',84,1800000004)");
            Check.Equal("[84,1800000004]",Rows(db,"SELECT * FROM crystal_indirect_view WHERE premium_type=84"));
            Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
            string stable=Image(db);await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);Check.Equal(stable,Image(db));
        }
        foreach(bool cancel in new[]{false,true})
        {
            using var db=await V25();string prior=Image(db);using var cts=new CancellationTokenSource();
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();int crystal=Array.FindIndex(steps,step=>step.Version==28);var published=steps[crystal];
            steps[crystal]=published with {Apply=async(connection,tx,token)=>
            {
                await published.Apply(connection,tx,token);
                if(cancel){cts.Cancel();token.ThrowIfCancellationRequested();}
                throw new InvalidOperationException("crystal migration failure after rebuild");
            }};
            if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
            else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(prior,Image(db));Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
        }
        // v34（成长契约 premium 84 重建表）同样必须在失败/取消时原子回滚到迁移前镜像，
        // 且不能把版本标记推进到新版本（评审要求：迁移回滚在最新主线上验证）。
        foreach(bool cancel in new[]{false,true})
        {
            using var db=await V25();string prior=Image(db);using var cts=new CancellationTokenSource();
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();
            int growth=Array.FindIndex(steps,step=>step.Version==34);var published=steps[growth];
            steps[growth]=published with {Apply=async(connection,tx,token)=>
            {
                await published.Apply(connection,tx,token);
                if(cancel){cts.Cancel();token.ThrowIfCancellationRequested();}
                throw new InvalidOperationException("growth premium migration failure after rebuild");
            }};
            if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
            else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(prior,Image(db));Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
            Check.Equal("[25]",Rows(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        }
        using(var db=await V25())
        {
            Sql(db,"CREATE TABLE crystal_external(account TEXT,type INTEGER,FOREIGN KEY(account,type) REFERENCES local_account_premium(account,premium_type));INSERT INTO crystal_external VALUES('local',22)");
            string prior=Image(db);await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));
            Check.Equal(prior,Image(db));Check.Equal("[\"local\",22]",Rows(db,"SELECT * FROM crystal_external"));
        }
        using(var db=await V25())
        {
            Sql(db,"ALTER TABLE local_account_premium ADD COLUMN future_fact TEXT;UPDATE local_account_premium SET future_fact='preserve-future-owner'");
            string prior=Image(db);await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));
            Check.Equal(prior,Image(db));Check.Equal("[25]",Rows(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
            Check.Equal("[2]",Rows(db,"SELECT count(*) FROM local_account_premium WHERE future_fact='preserve-future-owner'"));
        }
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(resources);catalog.Prepare();
        var character=new LocalCharacter(1,0,"crystal",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var offer=catalog.ResolveCash(character,103061);LocalPremiumRules.RequireOffer(offer);
        Check.Equal(10000389u,offer.TemplateId);Check.Equal(1u,offer.Count);Check.Equal(1_500_000u,offer.Gold);
        Check.Equal(0u,offer.Cera);Check.Equal(Shop.Offer.Premium,offer.Premium);Check.True(!catalog.TemplateIds.Contains(10000389));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveCash(character,102232));
        return Task.CompletedTask;
    }
}
