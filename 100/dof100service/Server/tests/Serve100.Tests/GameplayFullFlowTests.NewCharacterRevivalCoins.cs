using Microsoft.Data.Sqlite;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static async Task NewCharacterRevivalCoins()
    {
        await using var f=await Fixture.Create();
        ushort id;
        using(var socket=await f.Open())
        {
            await LocalEntryTests.List(socket);id=await LocalEntryTests.Create(socket,"NEWCOINS",2);
            Check.Equal(10L,Coins(id));
            var initial=await SelectTown(f,socket,id,3);
            AssertBag(initial.First(p=>p.Opcode==13).Body,0,10);
            Check.Equal(10L,f.Assets.Coin);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var reconnect=await f.Open())
        {
            await LocalEntryTests.List(reconnect);var restored=await SelectTown(f,reconnect,id,10);
            AssertBag(restored.First(p=>p.Opcode==13).Body,0,10);
            Check.Equal(10L,f.Assets.Coin);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        // Only the isolated test DB is changed: model an existing spent balance.
        using(var db=Open())using(var update=db.CreateCommand())
        {update.CommandText="UPDATE local_entry_characters SET coin=0 WHERE id=$id";update.Parameters.AddWithValue("$id",id);update.ExecuteNonQuery();}
        await f.Store.InitializeLocalEntryAsync(default);
        using(var reconnect=await f.Open())
        {
            await LocalEntryTests.List(reconnect);ushort other=await LocalEntryTests.Create(reconnect,"OTHERCOINS",20,2,"NEWCOINS");
            Check.Equal(0L,Coins(id));Check.Equal(10L,Coins(other));
            var restored=await SelectTown(f,reconnect,id,21);
            AssertBag(restored.First(p=>p.Opcode==13).Body,0,0);
            Check.Equal(0L,f.Assets.Coin);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        long Coins(ushort character)
        {using var db=Open();using var command=db.CreateCommand();command.CommandText="SELECT coin FROM local_entry_characters WHERE id=$id";command.Parameters.AddWithValue("$id",character);return (long)command.ExecuteScalar()!;}
        SqliteConnection Open()
        {var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Database,Pooling=false}.ToString());db.Open();return db;}
    }
}
