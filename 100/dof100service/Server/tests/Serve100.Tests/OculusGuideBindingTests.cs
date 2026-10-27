using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class OculusGuideBindingTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Oculus four guide characters bind account-wide across relog deletion and weekly reset while normal single stays unbound",AccountLimit);
        yield return("Oculus first guide binding and entry roll back together on account SQL failure then retry exactly once",Rollback);
        yield return("Oculus legacy branch schema14 and schema23 merge into current schema atomically and retain deleted-character bindings",LegacyBranchMigration);
        yield return("Oculus mainline v22 and v23 migration preserves treasure gauge and revisions while backfilling guide admissions without rewarding",Migration);
    }
    private static async Task<LocalAssetsSnapshot> Cold(OculusPartyTests.Fixture f)
    {
        var store=new SqliteStateStore(f.Database);var account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        return await store.ReadAssetsAsync(account,f.Token);
    }
    private static async Task Release(OculusPartyTests.Fixture f)
    {var old=f.Owner;await old.DisposeAsync();await f.Store.ReleaseOwnerAsync(old.Id,f.Token);}
    private static void Sql(string path,string sql)
    {using var db=OculusPartyTests.Database(path);using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();}
    private static async Task Arm(OculusPartyTests.Fixture f,ushort mode=2,bool rejected=false)
    {
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusCreateCommand(mode,8,[65],7,true),f.Token)).Outcome!).Result);
        await f.Owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token);
        var result=(LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!;
        Check.Equal(rejected?LocalOculusStatus.Rejected:LocalOculusStatus.StartArmed,result.Result);
        if(rejected){Check.Equal("The account already bound four Oculus guide characters this week",result.Reason);return;}
        await f.Owner.SubmitAsync(new LocalDungeonSelectCommand(mode==2?400000389U:100002669U),f.Token);
    }
    private static async Task<LocalDungeonOutcome> Enter(OculusPartyTests.Fixture f,ushort mode=2)
        =>(LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonEnterCommand(mode==2?400000389U:100002669U,true,0){Difficulty=4},f.Token)).Outcome!;
    private static async Task Seed(OculusPartyTests.Fixture f)
    {
        using var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),f.Token);login.Commit();var account=login.Proposed;
        using(var list=await f.Store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,f.Token))
        {list.Commit();account=list.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=account.Characters[0].Gameplay};
        for(int i=1;i<5;i++)
        {using var create=await f.Store.PrepareCreateAsync(account,"OculusExtra"+i,template,1,f.Token);create.Commit();account=create.Proposed;}
        await f.Store.ReleaseOwnerAsync(account.OwnerGuid,f.Token);
        Sql(f.Database,"UPDATE local_entry_characters SET level=100,revision=12");
    }
    private static async Task AccountLimit()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true);await Seed(f);
        for(byte slot=0;slot<4;slot++)
        {
            await f.EnterOwner(slot:slot);await Arm(f);Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f)).Result);
            var saved=await Cold(f);Check.Equal(slot+1,saved.OculusGuideBindings.Length);Check.Equal((long)slot+1,saved.AccountRevision);
            await Release(f);
        }
        // Deletion is independently seeded offline: the persistent account
        // binding must not depend on whether that character still exists.
        Sql(f.Database,"UPDATE local_entry_accounts SET selected_id=NULL,phase=2; DELETE FROM local_entry_characters WHERE id=1");
        await f.EnterOwner(slot:3);var before=await Cold(f);await Arm(f,rejected:true);
        Check.Equal(4,(await Cold(f)).OculusGuideBindings.Length);Check.Equal(before.AccountRevision,(await Cold(f)).AccountRevision);
        await Release(f);await f.EnterOwner(slot:3);await Arm(f,6);Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f,6)).Result);
        Check.Equal(4,(await Cold(f)).OculusGuideBindings.Length);await Release(f);
        f.Clock=new(2026,10,22,0,0,0,TimeSpan.Zero);await f.EnterOwner(slot:3);await Arm(f);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f)).Result);var next=await Cold(f);
        Check.Equal(5,next.OculusGuideBindings.Length);Check.Equal(1,next.OculusGuideBindings.Count(row=>row.Week==20261022));
        Check.Equal(5L,next.AccountRevision);
    }
    private static async Task Rollback()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true);await f.EnterOwner();await Arm(f);
        var before=await Cold(f);var account=f.Account;
        Sql(f.Database,"CREATE TRIGGER abort_guide_binding BEFORE UPDATE OF oculus_guide_bindings_json ON local_entry_accounts BEGIN SELECT RAISE(ABORT,'guide binding rollback'); END");
        Check.Equal(LocalDungeonStatus.Rejected,(await Enter(f)).Result);Check.Equal(account,f.Account);
        Check.True(LocalItemRules.SameAssets(before,await Cold(f)));Check.True((await Cold(f)).OculusGuideBindings.IsEmpty);
        Sql(f.Database,"DROP TRIGGER abort_guide_binding");Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f)).Result);
        var saved=await Cold(f);Check.Equal(1,saved.OculusGuideBindings.Length);Check.Equal(before.AccountRevision+1,saved.AccountRevision);
        Check.Equal(LocalDungeonStatus.EntryReplay,(await Enter(f)).Result);Check.Equal(saved.AccountRevision,(await Cold(f)).AccountRevision);
        Check.Throws<InvalidDataException>(()=>LocalOculusGuideBindingRules.ValidateTransition(saved,saved with {OculusGuideBindings=[]}));
    }
    private static async Task LegacyBranchMigration()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true);await f.EnterOwner();await Arm(f);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f)).Result);
        string bindings=System.Text.Json.JsonSerializer.Serialize((await Cold(f)).OculusGuideBindings);
        var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry);
        foreach(int legacyVersion in new[]{14,23})
        foreach(bool fail in new[]{true,false})
        {
            string file=Path.Combine(Program.Work,"oculus-legacy"+legacyVersion+"-"+Guid.NewGuid().ToString("N")+".db");
            using(var db=new SqliteConnection("Data Source="+file+";Foreign Keys=True;Pooling=False"))
            {
                await db.OpenAsync();using var tx=db.BeginTransaction();
                foreach(var step in steps.Take(legacyVersion-1))await step.Apply(db,tx,default);
                await steps.Single(step=>step.Version==24).Apply(db,tx,default);
                using var command=db.CreateCommand();command.Transaction=tx;command.CommandText="""
                    CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));
                    CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));
                    INSERT INTO next_schema_metadata VALUES('serve100-next',1);
                    INSERT INTO next_schema_modules VALUES('local-entry',$legacyVersion);
                    PRAGMA user_version=1;
                    UPDATE local_entry_accounts SET oculus_guide_bindings_json=$bindings;
                    """;command.Parameters.AddWithValue("$bindings",bindings);command.Parameters.AddWithValue("$legacyVersion",legacyVersion);
                await command.ExecuteNonQueryAsync();tx.Commit();
            }
            // Initializing another enabled module must recognize this branch
            // without dropping its binding column or silently upgrading LocalEntry.
            using(var db=new SqliteConnection("Data Source="+file+";Foreign Keys=True;Pooling=False"))
            {
                await db.OpenAsync();await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.Counter,default);
                using var read=db.CreateCommand();read.CommandText="SELECT version FROM next_schema_modules WHERE module='local-entry'";
                Check.Equal((long)legacyVersion,(long)read.ExecuteScalar()!);read.CommandText="SELECT oculus_guide_bindings_json FROM local_entry_accounts";
                Check.Equal(bindings,(string)read.ExecuteScalar()!);
            }
            string before=LegacyImage(file);
            if(fail)
            {
                var injected=steps.ToArray();int oculus=Array.FindIndex(injected,step=>step.Version==24);
                var published=injected[oculus];injected[oculus]=published with {Apply=async(db,tx,token)=>
                    {await published.Apply(db,tx,token);throw new InvalidOperationException("legacy Oculus migration injected failure");}};
                using var db=new SqliteConnection("Data Source="+file+";Foreign Keys=True;Pooling=False");await db.OpenAsync();
                await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,injected,default));
                Check.Equal(before,LegacyImage(file));
            }
            var store=new SqliteStateStore(file);await store.InitializeLocalEntryAsync(default);
            using(var db=new SqliteConnection("Data Source="+file+";Foreign Keys=True;Pooling=False"))
            {
                await db.OpenAsync();using var read=db.CreateCommand();read.CommandText="SELECT version FROM next_schema_modules WHERE module='local-entry'";
                Check.Equal((long)SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Count,(long)read.ExecuteScalar()!);read.CommandText="SELECT oculus_guide_bindings_json FROM local_entry_accounts";
                Check.Equal(bindings,(string)read.ExecuteScalar()!);
            }
            string migrated=LegacyImage(file);await new SqliteStateStore(file).InitializeLocalEntryAsync(default);Check.Equal(migrated,LegacyImage(file));
        }
    }
    private static string LegacyImage(string file)
    {
        using var db=new SqliteConnection("Data Source="+file+";Foreign Keys=True;Pooling=False");db.Open();
        var tables=new List<string>();using(var command=db.CreateCommand())
        {command.CommandText="SELECT name FROM sqlite_schema WHERE type='table' ORDER BY name";using var rows=command.ExecuteReader();while(rows.Read())tables.Add(rows.GetString(0));}
        var result=new List<string>();
        foreach(string name in tables.Prepend("sqlite_schema"))
        {
            using var command=db.CreateCommand();command.CommandText="SELECT * FROM \""+name.Replace("\"","\"\"")+"\"";
            using var rows=command.ExecuteReader();var data=new List<string>();while(rows.Read())
                data.Add(string.Join("|",Enumerable.Range(0,rows.FieldCount).Select(i=>rows.IsDBNull(i)?"<null>":rows.GetValue(i) is byte[] raw?Convert.ToHexString(raw):Convert.ToString(rows.GetValue(i),System.Globalization.CultureInfo.InvariantCulture))));
            result.Add(name+":"+string.Join(";",data.Order(StringComparer.Ordinal)));
        }
        return string.Join("\n",result);
    }
    private static async Task<string> HistoricalSource(string source,int version,uint gauge)
    {
        string file=Path.Combine(Program.Work,"oculus-mainline-v"+version+"-"+Guid.NewGuid().ToString("N")+".db");
        using var db=new SqliteConnection("Data Source="+file+";Foreign Keys=True;Pooling=False");await db.OpenAsync();
        using(var attach=db.CreateCommand())
        {attach.CommandText="ATTACH DATABASE $source AS source";attach.Parameters.AddWithValue("$source",source);await attach.ExecuteNonQueryAsync();}
        using var tx=db.BeginTransaction();
        foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Where(step=>step.Version<=version))
            await step.Apply(db,tx,default);
        // Only tables/columns present in the real historical schema are copied. The
        // source is a released isolated gameplay fixture; no current DDL is reused.
        var tables=new List<string>();
        using(var read=db.CreateCommand())
        {read.Transaction=tx;read.CommandText="SELECT name FROM main.sqlite_schema WHERE type='table' AND name NOT GLOB 'sqlite_*' ORDER BY rowid";
            using var rows=await read.ExecuteReaderAsync();while(await rows.ReadAsync())tables.Add(rows.GetString(0));}
        static string Q(string name)=>"\""+name.Replace("\"","\"\"")+"\"";
        foreach(string table in tables)
        {
            var columns=new List<string>();
            using(var read=db.CreateCommand())
            {read.Transaction=tx;read.CommandText="PRAGMA main.table_info("+Q(table)+")";
                using var rows=await read.ExecuteReaderAsync();while(await rows.ReadAsync())columns.Add(Q(rows.GetString(1)));}
            string fields="rowid,"+string.Join(',',columns);
            using var copy=db.CreateCommand();copy.Transaction=tx;
            copy.CommandText="DELETE FROM main."+Q(table)+";INSERT INTO main."+Q(table)+"("+fields+") SELECT "+fields+" FROM source."+Q(table)+";";
            await copy.ExecuteNonQueryAsync();
        }
        using(var metadata=db.CreateCommand())
        {
            metadata.Transaction=tx;metadata.CommandText="""
                DELETE FROM main.sqlite_sequence;
                INSERT INTO main.sqlite_sequence SELECT * FROM source.sqlite_sequence;
                CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));
                CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));
                INSERT INTO next_schema_metadata VALUES('serve100-next',1);
                INSERT INTO next_schema_modules VALUES('local-entry',$version);
                PRAGMA user_version=1;
                """+(version==23?"UPDATE local_entry_accounts SET treasure_gauge=$gauge;":"");
            metadata.Parameters.AddWithValue("$version",version);metadata.Parameters.AddWithValue("$gauge",gauge);
            await metadata.ExecuteNonQueryAsync();
        }
        tx.Commit();return file;
    }
    private static async Task Migration()
    {
        foreach(int version in new[]{22,23})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true);await f.EnterOwner();await Arm(f);
            Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f)).Result);var saved=await Cold(f);long revision=f.Account.Selected!.Revision;
            await Release(f);
            // The fixture uses today's schema. Recreate the historical item
            // table as well; changing only the version marker is not a v22/23 database.
            using(var reference=new SqliteConnection("Data Source=:memory:"))
            using(var db=new SqliteConnection("Data Source="+f.Database+";Foreign Keys=True;Pooling=False"))
            {
                await reference.OpenAsync();await db.OpenAsync();
                using(var tx=reference.BeginTransaction())
                {
                    foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(version))await step.Apply(reference,tx,default);
                    tx.Commit();
                }
                using var read=reference.CreateCommand();read.CommandText="SELECT sql FROM sqlite_schema WHERE type='table' AND name='local_item_assets'";
                string ddl=(string)read.ExecuteScalar()!;
                var indexes=new List<string>();read.CommandText="SELECT sql FROM sqlite_schema WHERE type='index' AND tbl_name='local_item_assets' AND sql IS NOT NULL";
                using(var index=read.ExecuteReader())while(index.Read())indexes.Add(index.GetString(0));
                using var write=db.CreateCommand();using var transaction=db.BeginTransaction();write.Transaction=transaction;
                write.CommandText="ALTER TABLE local_item_assets RENAME TO fixture_current_items;"+ddl+
                    ";INSERT INTO local_item_assets SELECT * FROM fixture_current_items;DROP TABLE fixture_current_items;"+string.Join(';',indexes)+";";
                write.ExecuteNonQuery();transaction.Commit();
            }
            uint gauge=version==23?137U:0;
            // Build exact historical DDL by replaying its published chain; changing only
            // a modern marker leaves later weapon/exchange/premium constraints in place.
            string historical=await HistoricalSource(f.Database,version,gauge);
            var migrated=new SqliteStateStore(historical);await migrated.InitializeLocalEntryAsync(f.Token);
            LocalAccountSnapshot account;
            using(var login=await migrated.PrepareLoginAsync(Guid.NewGuid(),f.Token)){login.Commit();account=login.Proposed;}
            using(var select=await migrated.PrepareSaveAsync(account,account with {Selected=account.Characters[0],Phase=LocalEntryPhase.TownReady},false,f.Token))
            {select.Commit();account=select.Proposed;}
            var actual=await migrated.ReadAssetsAsync(account,f.Token);
            Check.Equal(saved.AccountRevision,actual.AccountRevision);Check.Equal(revision,account.Selected!.Revision);
            Check.Equal(gauge,actual.TreasureGauge);
            Check.Equal(1,actual.OculusGuideBindings.Length);Check.True(actual.OculusGuideBindings[0].Legacy);
            Check.Equal(saved.OculusGuideBindings[0].EntryInput,actual.OculusGuideBindings[0].EntryInput);
            Check.Equal(saved.Receipts.Count,actual.Receipts.Count);Check.Equal(saved.Gold,actual.Gold);Check.Equal(saved.Coin,actual.Coin);
        }
    }
}
