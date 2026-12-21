using System.Buffers.Binary;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalWeaponTests
{
    private const uint Template=0x11223344,Quality=0x01234567;
    private static readonly Guid Instance=Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weapon plain native slot12 independent row and roster actor projections",Wire);
        yield return("Weapon legacy schema upgrade retains character and transactional grant failure rolls back",Migration);
        yield return("Weapon duplicate instance and invalid durability fail without replacing saved data",Constraints);
        yield return("Weapon real TCP town dungeon replacement and restart retain one saved instance",Tcp);
    }
    private static Task Wire()
    {
        var stats=new byte[92];stats[84]=100;
        var view=new LocalCharacterView(1,"WEAPON",0,3,0,1,stats,true,Weapon:new(Template,Quality,51));
        byte[] expected=Convert.FromHexString("0C4433221167452301003300"+new string('0',88));
        Check.Equal(56,expected.Length);
        foreach(var pair in new[]{(Body:LocalEntryPackets.Mode1(view,true),Mode:(byte)1,Offset:129),
            (Body:LocalEntryPackets.Mode3(view),Mode:(byte)3,Offset:121)})
        {
            Check.Bytes(expected,pair.Body[pair.Offset..(pair.Offset+56)]);
            var parsed=LocalEntryTests.WalkActor(pair.Body,pair.Mode);Check.Equal(1,parsed.Wear.Count);Check.Equal(Template,parsed.Wear[12]);
        }
        Check.Equal(0,LocalEntryTests.WalkActor(LocalEntryPackets.Mode1(view),1).Wear.Count);
        var appearance=LocalEntryTests.WalkActor(LocalEntryPackets.Mode0(view),0);
        Check.Equal(Template,appearance.Wear[12]);Check.True(appearance.Wear.Where(p=>p.Key!=12).All(p=>p.Value==uint.MaxValue));
        byte[] roster=LocalEntryPackets.Roster([view,view with {Id=2,Name="SECOND",Weapon=null}]);
        int summary=15+2+4+6+2+3+2;
        Check.Equal((byte)1,roster[summary]);Check.Equal((byte)12,roster[summary+1]);
        Check.Equal(Template,BinaryPrimitives.ReadUInt32LittleEndian(roster.AsSpan(summary+2)));
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(roster.AsSpan(summary+1+19+68)));
        Check.True(LocalEntryPackets.Roster(Enumerable.Range(1,32).Select(i=>view with
            {Id=(ushort)i,Name="ABCDEFGHIJKLMNOPQRSTUVWXYZ"+i.ToString("D4")}).ToArray()).Length>4096);
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode3(view with {Weapon=new(0,Quality,45)}));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode3(view with {Weapon=new(Template,999_999_999,45)}));
        var weapon=new LocalEquippedWeapon(Instance,Template,Quality,45,45,3,1,new string('A',64));
        Check.True(weapon.IsValidFor(0,3));Check.True(!weapon.IsValidFor(0,1));Check.True(!weapon.IsValidFor(1,3));
        Check.True(!(weapon with {Durability=46}).IsValidFor(0,3));Check.True(!(weapon with {InstanceId=Guid.Empty}).IsValidFor(0,3));
        return Task.CompletedTask;
    }
    private static async Task<ushort> Seed(string database)
    {
        var store=new SqliteStateStore(database);await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot state;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();state=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(state,state with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();state=list.Proposed;}
        using(var create=await store.PrepareCreateAsync(state,"WEAPON",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default)){create.Commit();state=create.Proposed;}
        using(var exit=await store.PrepareSaveAsync(state,state with {OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        return state.Characters.Single().Id;
    }
    private static SqliteConnection Open(string database)
    {
        string path=Path.GetFullPath(database);
        if(OperatingSystem.IsWindows() && !path.StartsWith(@"\\?\",StringComparison.Ordinal))
            path=path.StartsWith(@"\\",StringComparison.Ordinal)?@"\\?\UNC\"+path[2..]:@"\\?\"+path;
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,ForeignKeys=true,Pooling=false}.ToString());db.Open();return db;
    }
    private static void Grant(string database,ushort id,uint quality=Quality)
    {
        using var db=Open(database);using var transaction=db.BeginTransaction();using var command=db.CreateCommand();command.Transaction=transaction;
        command.CommandText="""
            UPDATE local_entry_characters SET level=3,town=38,area=2,revision=revision+1 WHERE id=$id;
            INSERT INTO local_equipped_weapons VALUES($id,$instance,$template,$quality,45,45,3,1,$hash);
            """;
        command.Parameters.AddWithValue("$id",id);command.Parameters.AddWithValue("$instance",Instance.ToString("N"));
        command.Parameters.AddWithValue("$template",(long)Template);command.Parameters.AddWithValue("$quality",(long)quality);
        command.Parameters.AddWithValue("$hash",new string('A',64));command.ExecuteNonQuery();transaction.Commit();
    }
    private static async Task Migration()
    {
        string db=DatabaseMigrationTests.HistoricalLocalDatabase(1);const ushort id=200;
        using(var connection=Open(db))using(var command=connection.CreateCommand())
        {
            command.CommandText="UPDATE local_entry_characters SET level=1,revision=0;UPDATE local_entry_accounts SET owner=NULL,phase=5,selected_id=NULL;";
            command.ExecuteNonQuery();
        }
        var store=new SqliteStateStore(db);await store.InitializeLocalEntryAsync(default);await store.InitializeLocalEntryAsync(default);
        Check.Throws<SqliteException>(()=>Grant(db,id,0));
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default))
        {Check.Equal((byte)1,login.Proposed.Characters.Single().Level);Check.True(login.Proposed.Characters.Single().Weapon is null);}
        Grant(db,id);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default))
        {Check.Equal((byte)3,login.Proposed.Characters.Single().Level);Check.Equal(Instance,login.Proposed.Characters.Single().Weapon!.InstanceId);}
    }
    private static async Task Constraints()
    {
        string db=Path.Combine(Program.Work,"weapon-constraints.db");ushort id=await Seed(db);Grant(db,id);
        Check.Throws<SqliteException>(()=>Grant(db,id)); // no replacement/upsert
        using(var connection=Open(db))using(var command=connection.CreateCommand())
        {command.CommandText="UPDATE local_equipped_weapons SET durability=46";Check.Throws<SqliteException>(()=>command.ExecuteNonQuery());}
        var store=new SqliteStateStore(db);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default))
        {Check.Equal(Instance,login.Proposed.Characters.Single().Weapon!.InstanceId);Check.Equal((ushort)45,login.Proposed.Characters.Single().Weapon!.Durability);}
        using(var connection=Open(db))using(var command=connection.CreateCommand())
        {command.CommandText="UPDATE local_entry_characters SET level=1";command.ExecuteNonQuery();}
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var login=await store.PrepareLoginAsync(Guid.NewGuid(),default);});
    }
    private static async Task<WirePacket> Until(Socket socket,byte cls,ushort op)
    {for(int i=0;i<25;i++){var p=await LocalEntryTests.Read(socket);if(p.Class==cls && p.Opcode==op)return p;}throw new IOException("Expected weapon scene packet is absent");}
    private static async Task EnterTown(Socket socket)
    {
        await LocalEntryTests.Send(socket,4,[0,0],10);await LocalEntryTests.ReadExpected(socket,1,4,10);await LocalEntryTests.ReadExpected(socket,0,1378,10);
        await LocalEntryTests.Send(socket,143,Convert.FromHexString("002400000001"),11);
        await Until(socket,0,2); // actor mode0
        var binding=await Until(socket,0,2);Check.Equal(0,LocalEntryTests.WalkActor(binding.Body,1).Wear.Count);
        await Until(socket,0,24);
        await LocalEntryTests.Send(socket,120,[],12);await LocalEntryTests.ReadExpected(socket,1,120,12);
        var actor=await LocalEntryTests.ReadExpected(socket,0,2,12);Check.Equal(Template,LocalEntryTests.WalkActor(actor.Body,3).Wear[12]);
    }
    private static async Task Tcp()
    {
        string folder=Path.Combine(Program.Work,"weapon-tcp");Directory.CreateDirectory(folder);string db=Path.Combine(folder,"gran.db");
        ushort id=await Seed(db);Grant(db,id);
        await using(var first=await GranForestTests.Fixture.Create(folder:folder))
        {
            using var old=await first.Open();await LocalEntryTests.List(old);await EnterTown(old);var retired=first.Account;
            using var socket=await first.Open();await LocalEntryTests.List(socket);await EnterTown(socket);
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await first.Store.ReadLocalEntryAsync(retired.OwnerGuid,retired.Epoch,default));
            // Selection now enters the home room. The preserved Gran entrance
            // is reached through the real room-return request before selecting.
            await LocalEntryTests.Send(socket,1418,[],19);await LocalEntryTests.ReadExpected(socket,1,1418,19);
            var area=await LocalEntryTests.ReadExpected(socket,0,23,19);
            Check.Equal((uint)38,BinaryPrimitives.ReadUInt32LittleEndian(area.Body.AsSpan(2)));Check.Equal((byte)2,area.Body[6]);
            var town=await LocalEntryTests.ReadExpected(socket,0,24,19);Check.Equal((byte)38,town.Body[0]);Check.Equal((byte)2,town.Body[1]);
            await LocalEntryTests.Send(socket,15,new byte[4],20);await Until(socket,0,27);
            var entry=new byte[21];entry[0]=3;entry[9]=255;entry[10]=255;
            await LocalEntryTests.Send(socket,16,entry,21);
            bool full=false;
            for(int i=0;i<11;i++)
            {
                var packet=await LocalEntryTests.Read(socket);
                if(packet.Class==0 && packet.Opcode==2 && packet.Body[0]==1)
                {var actor=LocalEntryTests.WalkActor(packet.Body,1);if(actor.Wear.Count==1){Check.Equal(Template,actor.Wear[12]);full=true;}}
            }
            Check.True(full,"Dungeon full actor omitted the stored weapon");
            await LocalEntryTests.Send(socket,37,new byte[8],22);await Until(socket,0,3);
            Check.Equal(Instance,first.Account.Selected!.Weapon!.InstanceId);
            Check.Equal(Instance,(await first.Store.ReadLocalEntryAsync(first.Account.OwnerGuid,first.Account.Epoch,default)).Selected!.Weapon!.InstanceId);
        }
        await using var restarted=await GranForestTests.Fixture.Create(folder:folder);using var after=await restarted.Open();
        await LocalEntryTests.List(after);await EnterTown(after);Check.Equal(id,restarted.Account.Selected!.Id);
        Check.Equal(Instance,restarted.Account.Selected.Weapon!.InstanceId);
    }
}
