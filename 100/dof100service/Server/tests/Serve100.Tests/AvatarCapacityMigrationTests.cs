using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class AvatarCapacityMigrationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Avatar schema15 legacy210 rounds once to216 preserving slot209 complete identities detail and unknown JSON",Upgrade);
        yield return("Avatar schema15 preserves existing valid stages and rolls back JSON version on failure cancellation or hidden slots",Rollback);
    }
    private static SqliteConnection Open(string path)
    {var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,ForeignKeys=true,Pooling=false}.ToString());db.Open();return db;}
    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var command=db.CreateCommand();command.Transaction=tx;command.CommandText=sql;command.ExecuteNonQuery();}
    private static string Rows(SqliteConnection db,string sql)
    {
        using var command=db.CreateCommand();command.CommandText=sql;using var rows=command.ExecuteReader();var lines=new List<string>();
        while(rows.Read())lines.Add(JsonSerializer.Serialize(Enumerable.Range(0,rows.FieldCount).Select(i=>rows.IsDBNull(i)?null:rows.GetValue(i)).ToArray()));
        return string.Join('\n',lines);
    }
    private static string Image(SqliteConnection db)=>Rows(db,"SELECT * FROM next_schema_modules")
        +Rows(db,"SELECT * FROM local_entry_characters")+Rows(db,"SELECT * FROM local_entry_accounts")
        +Rows(db,"SELECT type,name,tbl_name,sql FROM sqlite_schema ORDER BY type,name");
    private static string Profile(bool legacy=true,ushort expansion=8,ushort slot=209)
    {
        var state=new LocalSpecialAssetsState([SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,slot)]){AvatarExpansion=expansion};
        var root=JsonSerializer.SerializeToNode(LocalGameplayProfile.Empty with {SpecialAssets=state})!.AsObject();
        root["FutureOwner"]=new JsonObject{["Text"]="中文🟨",["Counter"]=1234567890123456789L};
        var special=root["SpecialAssets"]!.AsObject();special["FutureDetail"]=new JsonArray(1,"kept",false);
        if(legacy)special.Remove("AvatarExpansion");return root.ToJsonString();
    }
    private static async Task<string> V14()
    {
        string path=Path.Combine(Program.Work,"avatar-v14-"+Guid.NewGuid().ToString("N")+".db");using var db=Open(path);
        Sql(db,"CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));INSERT INTO next_schema_metadata VALUES('serve100-next',1);PRAGMA user_version=1;");
        using(var tx=db.BeginTransaction())
        {
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(14))await step.Apply(db,tx,default);
            Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',14)",tx);tx.Commit();
        }
        foreach(var row in new[]{(Id:1,Json:Profile()),(Id:2,Json:Profile(false,8,127)),(Id:3,Json:"{\"FutureOwner\":{\"Kept\":true}}")})
        {
            using var insert=db.CreateCommand();insert.CommandText="""
                INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json)
                VALUES($id,'local',$slot,$name,$name,0,1,1,9,'{"Values":{}}','AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',38,0,454,207,5,0,100,$profile)
                """;
            insert.Parameters.AddWithValue("$id",row.Id);insert.Parameters.AddWithValue("$slot",row.Id-1);insert.Parameters.AddWithValue("$name","Avatar"+row.Id);
            insert.Parameters.AddWithValue("$profile",row.Json);insert.ExecuteNonQuery();
        }
        return path;
    }
    private static string ReadProfile(SqliteConnection db,int id)
    {using var command=db.CreateCommand();command.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=$id";command.Parameters.AddWithValue("$id",id);return (string)command.ExecuteScalar()!;}
    private static void SetProfile(SqliteConnection db,string value)
    {using var command=db.CreateCommand();command.CommandText="UPDATE local_entry_characters SET gameplay_json=$profile WHERE id=1";command.Parameters.AddWithValue("$profile",value);command.ExecuteNonQuery();}
    private static async Task Upgrade()
    {
        string path=await V14();using var db=Open(path);var before=JsonNode.Parse(ReadProfile(db,1))!;
        string retained=ReadProfile(db,2);await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
        var migrated=JsonNode.Parse(ReadProfile(db,1))!;Check.Equal(96,migrated["SpecialAssets"]!["AvatarExpansion"]!.GetValue<int>());
        var expected=before.DeepClone();expected["SpecialAssets"]!["AvatarExpansion"]=96;Check.True(JsonNode.DeepEquals(expected,migrated));
        var state=JsonSerializer.Deserialize<LocalGameplayProfile>(ReadProfile(db,1))!.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        Check.Equal((ushort)209,state.Items.Single().Slot);Check.Equal((ushort)96,state.AvatarExpansion);Check.Equal(retained,ReadProfile(db,2));
        var missing=JsonNode.Parse(ReadProfile(db,3))!;Check.True(missing["FutureOwner"]!["Kept"]!.GetValue<bool>());
        Check.Equal(96,missing["SpecialAssets"]!["AvatarExpansion"]!.GetValue<int>());Check.Equal(0,missing["SpecialAssets"]!["Items"]!.AsArray().Count);
        string stable=Image(db);await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);Check.Equal(stable,Image(db));
        Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
        Check.Equal($"[{SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[^1].Version}]",Rows(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        var fresh=await QuestCinematicTests.Fixture.Create("avatar-migration-new-character");
        Check.Equal((ushort)0,fresh.Account.Selected!.Gameplay.SpecialAssets.AvatarExpansion);
    }
    private static async Task Rollback()
    {
        foreach(bool cancellation in new[]{false,true})
        {
            string path=await V14();using var db=Open(path);string before=Image(db);
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var published=steps[14];using var cts=new CancellationTokenSource();
            steps[14]=published with {Apply=async (connection,tx,token)=>
            {
                await published.Apply(connection,tx,token);
                if(cancellation){cts.Cancel();token.ThrowIfCancellationRequested();}
                throw new InvalidOperationException("injected after avatar capacity migration");
            }};
            if(cancellation)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
            else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(before,Image(db));
        }
        foreach(string invalid in new[]{Profile(false,7,0),Profile(false,360,480),"{\"SpecialAssets\":null}"})
        {
            string path=await V14();using var db=Open(path);SetProfile(db,invalid);string before=Image(db);
            await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));Check.Equal(before,Image(db));
        }
    }
}
