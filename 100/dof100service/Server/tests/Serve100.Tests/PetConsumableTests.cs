using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class PetConsumableTests
{
    private const string FeedHash="D97E7135ECC340125353D204211E7BEC3E77B7EE2ADA5FAE7F9751F34E477A8F";
    private static LocalItemTemplate Template()=>new(24,LocalItemKind.Stackable,216,271,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,FeedHash)
        {PetConsumable=true,PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None};
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Pet supplies native full56slots grant split merge debit preserve UID and category boundaries",Container);
        yield return("Pet supplies schema17 preserves instances auxiliary graph rolls back and refuses overflow",Migration);
    }
    private static async Task Container()
    {
        var f=await QuestCinematicTests.Fixture.Create("pet-supplies");
        var template=Template();
        using(var w=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(template,10,DateTimeOffset.UtcNow)),default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        var first=f.Assets.Items.Single();Check.Equal((byte)7,first.Location);Check.Equal((ushort)216,first.Slot);
        Check.Equal((ushort)271,LocalItemRules.BagLastSlot(template,f.Assets with {BagExpansion=0}));
        var split=new LocalAssetMove(1,7,216,24,3,7,271,0,0,uint.MaxValue,0,0);
        Check.True(!LocalSpecialMoveRules.IsSpecialRoute(split));
        using(var w=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,LocalAssetsRules.Plan(f.Account,f.Assets,split).Next,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        Check.Equal(7u,f.Assets.Items.Single(x=>x.Slot==216).Count);
        var second=f.Assets.Items.Single(x=>x.Slot==271);Check.True(second.InstanceId!=first.InstanceId);
        Check.True(LocalItemRules.Bytes(first.Raw119,second.Raw119));
        var before=f.Assets;var merge=split with {Sequence=2,SourceSlot=271,Count=3,DestinationSlot=216,DestinationTemplate=24,DestinationStack=7};
        using(var w=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,LocalAssetsRules.Plan(f.Account,f.Assets,merge).Next,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        Check.Equal(first.InstanceId,f.Assets.Items.Single().InstanceId);Check.Equal(10u,f.Assets.Items.Single().Count);
        foreach(var move in new[]{split with {DestinationSlot=215},split with {DestinationSlot=272},split with {DestinationList=0,DestinationSlot=65},split with {DestinationList=7,DestinationSlot=1}})
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account,f.Assets,move));
        var changed=f.Assets.Items.Single() with {Attributes=first.Attributes with {Locked=true}};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account,f.Assets with {Items=[changed]},split));
        Check.Throws<LocalEntryLeaseException>(()=>LocalAssetsRules.Plan(f.Account,before,split));
        var consumed=LocalAssetsRules.Consume(f.Account,f.Assets,new LocalAssetDebit(first.InstanceId,1,f.Assets.Items.Single()));
        Check.Equal(9u,consumed.Items.Single().Count);Check.Equal(first.InstanceId,consumed.Items.Single().InstanceId);
        using(var w=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,consumed,default)) { }
        Check.Equal(10u,(await f.Store.ReadAssetsAsync(f.Account,default)).Items.Single().Count);
        var full=f.Assets with {Items=Enumerable.Range(216,56).Select(slot=>first with {InstanceId=Guid.NewGuid(),Slot=(ushort)slot,Count=uint.MaxValue}).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanGrant(f.Account,full,LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow)));
    }
    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var command=db.CreateCommand();command.Transaction=tx;command.CommandText=sql;command.ExecuteNonQuery();}
    private static string Snapshot(SqliteConnection db)
    {
        using var cmd=db.CreateCommand();cmd.CommandText="SELECT rowid,instance_id,template_json,count,location,slot,attributes_json,hex(raw119),hex(detail) FROM local_item_assets ORDER BY rowid";
        using var reader=cmd.ExecuteReader();var rows=new List<object[]>();while(reader.Read()){var row=new object[reader.FieldCount];reader.GetValues(row);rows.Add(row);}return JsonSerializer.Serialize(rows);
    }
    private static async Task Migration()
    {
        foreach(string mode in new[]{"success","failure","overflow","foreignkey","metadata","cargo","trigger"})
        {
            string path=Path.Combine(Program.Work,"pet-supplies-"+mode+"-"+Guid.NewGuid().ToString("N")+".db");
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,ForeignKeys=true,Pooling=false}.ToString());db.Open();
            Sql(db,"CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));INSERT INTO next_schema_metadata VALUES('serve100-next',1);PRAGMA user_version=1;");
            using(var tx=db.BeginTransaction())
            {foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(16))await step.Apply(db,tx,default);Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',16)",tx);tx.Commit();}
            using(var insert=db.CreateCommand())
            {
                insert.CommandText="""
                    INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json)
                    VALUES(1,'local',0,'Pet','pet',0,1,1,9,'{"Values":{}}','AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',38,0,454,207,5,0,100,$profile)
                    """;insert.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(LocalGameplayProfile.Empty));insert.ExecuteNonQuery();
            }
            var old=Template() with {PetConsumable=false,FirstBagSlot=65,LastBagSlot=120};
            if(mode=="metadata")old=old with {StackLimit=99};
            var node=JsonSerializer.SerializeToNode(old)!.AsObject();node["FutureMetadata"]="保留";
            for(int i=0;i<(mode=="overflow"?57:2);i++)
            {
                using var insert=db.CreateCommand();insert.CommandText="INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail) VALUES(1,$uid,$template,19,0,$slot,'{\"FutureCore\":17}',zeroblob(119),X'1234')";
                insert.Parameters.AddWithValue("$uid",Guid.NewGuid().ToString("N"));insert.Parameters.AddWithValue("$template",node.ToJsonString());insert.Parameters.AddWithValue("$slot",i<56?65+i:3);insert.ExecuteNonQuery();
            }
            Sql(db,"CREATE TABLE supply_audit(n INTEGER); CREATE INDEX supply_count ON local_item_assets(count); CREATE VIEW supply_view AS SELECT instance_id,count FROM local_item_assets; CREATE VIEW supply_view2 AS SELECT * FROM supply_view; CREATE TRIGGER supply_audit_trigger AFTER UPDATE ON local_item_assets BEGIN INSERT INTO supply_audit VALUES(NEW.count); END;");
            if(mode=="foreignkey")Sql(db,"CREATE TABLE foreign_owner(asset TEXT REFERENCES local_item_assets(instance_id));");
            if(mode=="cargo")Sql(db,"UPDATE local_item_assets SET location=2;");
            if(mode=="trigger")Sql(db,"CREATE TRIGGER supply_corrupt AFTER UPDATE ON local_item_assets WHEN NEW.location=7 BEGIN UPDATE local_item_assets SET count=count+1 WHERE rowid=NEW.rowid; END;");
            string before=Snapshot(db);
            if(mode=="failure")
            {
                var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var original=steps[16];
                steps[16]=original with {Apply=async(c,t,k)=>{await original.Apply(c,t,k);throw new InvalidOperationException("after supplies migration");}};
                await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            }
            else if(mode!="success")await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));
            if(mode!="success")
            {
                Check.Equal(before,Snapshot(db));using var version=db.CreateCommand();version.CommandText="SELECT version FROM next_schema_modules WHERE module='local-entry'";Check.Equal(16L,(long)version.ExecuteScalar()!);continue;
            }
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
            var expected=JsonNode.Parse(before)!.AsArray();int next=216;
            foreach(var row in expected)
            {
                var values=row!.AsArray();var template=JsonNode.Parse(values[2]!.GetValue<string>())!;
                template["FirstBagSlot"]=216;template["LastBagSlot"]=271;template["PetConsumable"]=true;
                values[2]=template.ToJsonString();values[4]=7;values[5]=next++;
            }
            Check.True(JsonNode.DeepEquals(expected,JsonNode.Parse(Snapshot(db))));
            using(var query=db.CreateCommand()){query.CommandText="SELECT COUNT(*) FROM supply_view2";Check.Equal(2L,(long)query.ExecuteScalar()!);}
            string after=Snapshot(db);await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);Check.Equal(after,Snapshot(db));
            using(var query=db.CreateCommand()){query.CommandText="SELECT COUNT(*) FROM supply_audit";Check.Equal(2L,(long)query.ExecuteScalar()!);}
        }
    }
}
