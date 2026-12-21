using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;
internal static class OffhandWeaponTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Offhand branch4 light-sword proof skill gates complete swaps and reverse unequip",Rules);
        yield return("Offhand captured slot24 TCP dual weapons rollback replay and cold restoration",Tcp);
        yield return("Offhand schema30 rows views rollback cancellation and external FK preservation",Migration);
    }
    private static LocalItemTemplate Weapon(uint id,bool light)=>new(id,LocalItemKind.Weapon,9,64,12,1,45,1,1<<11,new('A',64))
        {WeaponQualification=light?new(true,[new(11,95)]):LocalWeaponQualification.None};
    private static SqliteConnection Open(string path)
    {var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,ForeignKeys=true,Pooling=false}.ToString());db.Open();return db;}
    private static void Sql(string path,string text)
    {using var db=Open(path);using var command=db.CreateCommand();command.CommandText=text;command.ExecuteNonQuery();}
    private static async Task Reload(LocalGmGameTests.Fixture f,Guid owner)
    {
        using(var login=await f.Store.PrepareLoginAsync(owner,default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=f.Account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
    }
    private static async Task<LocalGmGameTests.Fixture> Create()
    {
        var f=await LocalGmGameTests.New("offhand");
        var profile=f.Account.Selected!.Gameplay with {Skills=[new(95,1,0),new(251,1,1)],Progression=f.Account.Selected.Gameplay.Progression with {GrowType=4}};
        // Offline setup of an isolated synthetic fixture only, never a player database.
        using(var db=Open(f.Path))using(var command=db.CreateCommand())
        {
            command.CommandText="UPDATE local_entry_characters SET job=11,level=100,gameplay_json=$json,revision=revision+1";
            command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(profile));command.ExecuteNonQuery();
        }
        await Reload(f,Guid.NewGuid());
        await f.Save(f.Account.Selected!,LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            new(Weapon(401040099,true),1,new(123,45)),new(Weapon(6000,false),1,new(124,45))));
        await Move(f,Request(LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==6000),12));return f;
    }
    private static LocalAssetMove Request(LocalItemAsset row,ushort slot,LocalItemAsset? target=null)=>new(90,row.Location,row.Slot,row.Template.TemplateId,1,3,slot,target?.Template.TemplateId??0,0,uint.MaxValue,0,0);
    private static async Task Move(LocalGmGameTests.Fixture f,LocalAssetMove request)
    {
        var next=LocalAssetsRules.Plan(f.Account,f.Assets,request).Next;
        using var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,next,default);write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private static async Task Rules()
    {
        var f=await Create();var source=LocalItemRules.All(f.Assets).Single(row=>row.Location==0);var primary=f.Assets.Equipped;
        var request=Request(source,24);var plan=LocalAssetsRules.Plan(f.Account,f.Assets,request);
        Check.Equal(primary,plan.Next.Equipped);Check.Equal(2,plan.Next.Worn.Length);
        Check.True(LocalItemRules.Same(source with {Location=3,Slot=24},plan.Next.Worn.Single(row=>row.Slot==24)));
        var character=f.Account.Selected!;
        foreach(var invalid in new[]{character with {Job=0},character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {GrowType=3}}},
            character with {Gameplay=character.Gameplay with {Skills=[new(95,1,0)]}},
            character with {Gameplay=character.Gameplay with {Skills=[new(251,1,0)]}}})
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account with {Selected=invalid},f.Assets,request));
        foreach(var wrong in new[]{source with {Template=Weapon(401040099,false)},source with {Attributes=source.Attributes with {Locked=true}},
            source with {Attributes=source.Attributes with {ExpiresAt=0}}})
        {
            var before=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.InstanceId==source.InstanceId?wrong:row));
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account,before,Request(wrong,24)));
        }
        await Move(f,request);var first=f.Assets.Worn.Single(row=>row.Slot==24);
        await f.Save(f.Account.Selected!,LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Weapon(6002,true),1,new(125,44))));
        var replacement=LocalItemRules.All(f.Assets).Single(row=>row.Location==0);await Move(f,Request(replacement,24,first));
        Check.True(LocalItemRules.Same(first with {Location=0,Slot=replacement.Slot},LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==first.InstanceId)));
        var offhand=f.Assets.Worn.Single(row=>row.Slot==24);await Move(f,new(91,0,11,0,1,3,24,offhand.Template.TemplateId,0,uint.MaxValue,0,0));
        Check.True(LocalItemRules.Same(offhand with {Location=0,Slot=11},LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==offhand.InstanceId)));
        Check.Equal(primary,f.Assets.Equipped);Check.Equal(1,f.Assets.Worn.Length);await f.ColdUnchanged(f.Assets);
    }
    private sealed record Boot(LocalGmGameTests.Fixture Fixture):IModuleOutcome
    {public string Status=>"OffhandBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets];}
    private sealed class Bootstrap(LocalGmGameTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is ObserveFrameCommand {Name:"OffhandBoot"}
        ?ValueTask.FromResult(new CommandEffect("OffhandBoot",new Boot(f))):inner.ExecuteAsync(command,context,token);}
    private static async Task Tcp()
    {
        var f=await Create();await using var owner=new GameSession(8,new Bootstrap(f,new LocalAssetsExecutor(f.Store,new FoundationExecutor())));
        await Reload(f,owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("OffhandBoot"));var before=f.Assets;var primary=before.Equipped;
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalAssetsModule.Routes([])),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        byte[] request=Convert.FromHexString("000900E362E717010000000318000000000000000000FFFFFFFF0000");
        Sql(f.Path,"CREATE TRIGGER fail_offhand BEFORE UPDATE OF slot ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'offhand rollback'); END");
        await LocalEntryTests.Send(socket,19,request,90);Check.Bytes([0,4,0,0,3,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,1,19,90)).Body);
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));Sql(f.Path,"DROP TRIGGER fail_offhand");
        foreach(ushort sequence in new ushort[]{91,91})
        {
            await LocalEntryTests.Send(socket,19,request,sequence);Check.Bytes(Convert.FromHexString("0100090001000000031800"),(await LocalEntryTests.ReadExpected(socket,1,19,sequence)).Body);
            await LocalEntryTests.ReadExpected(socket,0,13,sequence);var worn=(await LocalEntryTests.ReadExpected(socket,0,14,sequence)).Body;
            Check.Equal((ushort)15,BinaryPrimitives.ReadUInt16LittleEndian(worn.AsSpan(1)));
            Check.Equal(401040099u,BinaryPrimitives.ReadUInt32LittleEndian(worn.AsSpan(5+12*119)));
            Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,0,2,sequence)).Body[0]);
        }
        var saved=await f.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.Equal(before.Revision+1,saved.Revision);Check.Equal(primary,saved.Equipped);Check.Equal(2,saved.Worn.Length);
        await server.StopAsync();await Reload(f,Guid.NewGuid());Check.Equal(primary,f.Account.Selected!.Weapon);Check.Equal(2,f.Account.Selected.Worn.Length);
        Check.True(LocalItemRules.SameAssets(saved,f.Assets));var view=LocalEntryModule.View(f.Account.Selected);
        Check.Equal(56,LocalEquipmentPackets.ActorRow(view.Worn.Single(row=>row.Slot==24)).Length);
        var main=f.Assets.Worn.Single(row=>row.Slot==12);
        await Move(f,new(92,3,12,main.Template.TemplateId,1,0,10,0,0,uint.MaxValue,0,0));await Reload(f,Guid.NewGuid());
        Check.True(f.Account.Selected!.Weapon is null);Check.Equal((ushort)24,f.Assets.Worn.Single().Slot);
        await Move(f,Request(LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==main.InstanceId),12));await Reload(f,Guid.NewGuid());
        Check.Equal(primary,f.Account.Selected!.Weapon);
        await Move(f,new(92,0,11,0,1,3,24,401040099,0,uint.MaxValue,0,0));await Reload(f,Guid.NewGuid());
        Check.Equal(primary,f.Account.Selected!.Weapon);Check.Equal(1,f.Account.Selected.Worn.Length);
        Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(LocalAssetsModule.WornPacket(f.Assets).AsSpan(5+12*119)));
    }
    private static async Task<SqliteConnection> V29()
    {
        string path=await ItemQuickSlotMigrationTests.V24();var db=Open(path);
        using var tx=db.BeginTransaction();
        foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Skip(24).Take(5))await step.Apply(db,tx,default);
        using var command=db.CreateCommand();command.Transaction=tx;command.CommandText="UPDATE next_schema_modules SET version=29 WHERE module='local-entry'";command.ExecuteNonQuery();
        tx.Commit();return db;
    }
    private static async Task Migration()
    {
        foreach(bool cancel in new[]{false,true})
        {
            using var db=await V29();string before=ItemQuickSlotMigrationTests.Image(db);var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();
            var migration=steps[29];using var cts=new CancellationTokenSource();steps[29]=migration with {Apply=async(c,tx,t)=>
                {await migration.Apply(c,tx,t);if(cancel){cts.Cancel();t.ThrowIfCancellationRequested();}throw new InvalidOperationException("after offhand rebuild");}};
            if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
            else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(before,ItemQuickSlotMigrationTests.Image(db));await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
            using var command=db.CreateCommand();command.CommandText="UPDATE local_weapon_assets SET location=3,slot=24 WHERE rowid=73";command.ExecuteNonQuery();
            command.CommandText="SELECT count(*) FROM local_equipped_weapons WHERE instance_id=(SELECT instance_id FROM local_weapon_assets WHERE rowid=73)";Check.Equal(0L,(long)command.ExecuteScalar()!);
            // The historical fixture already has another main weapon. Slot24
            // must not overwrite it or become visible through the legacy view.
            command.CommandText="UPDATE local_weapon_assets SET slot=12 WHERE rowid=73";Check.Throws<SqliteException>(()=>command.ExecuteNonQuery());
            command.CommandText="SELECT count(*) FROM local_equipped_weapons WHERE instance_id=(SELECT instance_id FROM local_weapon_assets WHERE rowid=73)";Check.Equal(0L,(long)command.ExecuteScalar()!);
            command.CommandText="UPDATE local_weapon_assets SET slot=26 WHERE rowid=73";Check.Throws<SqliteException>(()=>command.ExecuteNonQuery());
            string stable=ItemQuickSlotMigrationTests.Image(db);await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);Check.Equal(stable,ItemQuickSlotMigrationTests.Image(db));
        }
        using(var db=await V29())
        {
            using var command=db.CreateCommand();command.CommandText="CREATE TABLE offhand_external(uid TEXT REFERENCES local_weapon_assets(instance_id));INSERT INTO offhand_external VALUES('112233445566778899aabbccddeeff00')";command.ExecuteNonQuery();
            string before=ItemQuickSlotMigrationTests.Image(db);await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));Check.Equal(before,ItemQuickSlotMigrationTests.Image(db));
        }
    }
}
