using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class PetBagTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native pet front slots captured reverse moves full capacity and category boundaries",Ranges);
        yield return("Pet schema16 relocates legacy artifacts once preserving identities cores and unknown fields",Migration);
    }
    private static Task Ranges()
    {
        var pet=SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet,id:100330837);
        var profile=LocalGameplayProfile.Empty with {SpecialAssets=new([pet])};
        var character=new LocalCharacter(1,0,"TEST",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""){Gameplay=profile};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
        foreach(ushort slot in new ushort[]{0,1,57,90,99,139,140,159})
        {
            // Captured client reverse exchange: empty source, occupied destination, count0.
            var move=new LocalAssetMove(1,7,slot,0,0,7,100,100330837,0,uint.MaxValue,0,0);
            var result=LocalSpecialMoveRules.Plan(account,profile,move);
            Check.True(LocalSpecialAssetsRules.Same(pet with {Slot=slot},result.Next.SpecialAssets.Items.Single()));
            byte[] bag=LocalSpecialAssetsPackets.PetBag(result.Next.SpecialAssets.Items.Select(LocalSpecialAssetsModule.ItemView).ToArray());
            Check.Equal(slot,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
        }
        foreach(ushort slot in new ushort[]{160,215,216,ushort.MaxValue})
            Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(account,profile,new(2,7,100,100330837,0,7,slot,0,0,uint.MaxValue,0,0)));
        var grant=new LocalSpecialAssetGrant(pet.Template,new(0,0),new byte[153].ToImmutableArray(),Pet:new(Guid.Empty,0,"PET",1,0,100,0,0,0,0,0));
        var full=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,Enumerable.Repeat(grant,160).ToImmutableArray());uint serial=0;
        full=full.MaterializeSpecialAssets(Guid.NewGuid,()=>++serial);
        Check.Equal((ushort)0,full.SpecialAssets.Items[0].Slot);Check.Equal((ushort)159,full.SpecialAssets.Items[^1].Slot);
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.PlanGrant(full,[grant]));
        var artifact=SpecialAssetsTests.Asset(LocalSpecialItemKind.PetArtifact);
        full=full with {SpecialAssets=full.SpecialAssets with {Items=full.SpecialAssets.Items.AddRange(Enumerable.Range(160,56).Select(s=>artifact with {InstanceId=Guid.NewGuid(),Slot=(ushort)s,Artifact=artifact.Artifact! with {DetailId=Guid.NewGuid()}}))}};
        LocalSpecialAssetsRules.Validate(full.SpecialAssets);
        Check.Equal(3+216*119,LocalSpecialAssetsPackets.PetBag(full.SpecialAssets.Items.Select(LocalSpecialAssetsModule.ItemView).ToArray()).Length);
        var views=full.SpecialAssets.Items.Where(r=>r.Pet is not null).Select(r=>LocalSpecialAssetsModule.CreatureView(r)).Append(new(200,161,"WORN",1,0,100,0,0,0,0)).ToArray();
        Check.Equal((byte)161,LocalSpecialAssetsPackets.Creatures(views)[0]);
        return Task.CompletedTask;
    }
    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var command=db.CreateCommand();command.Transaction=tx;command.CommandText=sql;command.ExecuteNonQuery();}
    private static string Read(SqliteConnection db)
    {using var command=db.CreateCommand();command.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=1";return (string)command.ExecuteScalar()!;}
    private static async Task Migration()
    {
        foreach(bool fail in new[]{true,false})
        {
            string path=Path.Combine(Program.Work,"pet-bag-v15-"+Guid.NewGuid().ToString("N")+".db");
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,ForeignKeys=true,Pooling=false}.ToString());db.Open();
            Sql(db,"CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));INSERT INTO next_schema_metadata VALUES('serve100-next',1);PRAGMA user_version=1;");
            using(var tx=db.BeginTransaction())
            {foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(15))await step.Apply(db,tx,default);Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',15)",tx);tx.Commit();}
            var artifact=SpecialAssetsTests.Asset(LocalSpecialItemKind.PetArtifact) with {Slot=140};
            var profile=LocalGameplayProfile.Empty with {SpecialAssets=new([SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet),artifact,artifact with {InstanceId=Guid.NewGuid(),Slot=188,Artifact=artifact.Artifact! with {DetailId=Guid.NewGuid()}}])};
            var root=JsonSerializer.SerializeToNode(profile)!.AsObject();root["FutureOwner"]=new JsonArray("保留",123);string before=root.ToJsonString();
            using(var insert=db.CreateCommand())
            {
                insert.CommandText="""
                    INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json)
                    VALUES(1,'local',0,'Pet','pet',0,1,1,9,'{"Values":{}}','AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',38,0,454,207,5,0,100,$profile)
                    """;insert.Parameters.AddWithValue("$profile",before);insert.ExecuteNonQuery();
            }
            if(fail)
            {
                var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var original=steps[15];
                steps[15]=original with {Apply=async (c,t,k)=>{await original.Apply(c,t,k);throw new InvalidOperationException("after pet migration");}};
                await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));Check.Equal(before,Read(db));
                using var version=db.CreateCommand();version.CommandText="SELECT version FROM next_schema_modules WHERE module='local-entry'";Check.Equal(15L,(long)version.ExecuteScalar()!);
            }
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);var migrated=JsonNode.Parse(Read(db))!;
            Check.Equal(100,migrated["SpecialAssets"]!["Items"]![0]!["Slot"]!.GetValue<int>());
            Check.Equal(160,migrated["SpecialAssets"]!["Items"]![1]!["Slot"]!.GetValue<int>());
            Check.Equal(208,migrated["SpecialAssets"]!["Items"]![2]!["Slot"]!.GetValue<int>());
            migrated["SpecialAssets"]!["Items"]![1]!["Slot"]=140;migrated["SpecialAssets"]!["Items"]![2]!["Slot"]=188;
            Check.True(JsonNode.DeepEquals(root,migrated));string after=Read(db);
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);Check.Equal(after,Read(db));
        }
    }
}
