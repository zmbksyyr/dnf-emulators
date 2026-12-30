using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RevivalMigrationTests
{
    private sealed class CoinTemplates : ILocalItemTemplates
    {public LocalItemTemplate? Get(uint template)=>null;}
    private sealed class CoinClock : TimeProvider
    {
        public long Ticks=Stopwatch.GetTimestamp();
        public override long GetTimestamp()=>Ticks;
        public override long TimestampFrequency=>Stopwatch.Frequency;
    }
    private static void CoinSql(string path,string text)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();
        using var sql=db.CreateCommand();sql.CommandText=text;sql.ExecuteNonQuery();
    }
    private static async Task CountdownCoinStorage()
    {
        string path=Path.Combine(Program.Work,"countdown-coin-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        var clock=new CoinClock();var catalog=CommerceTests.FixtureCatalog(cashServices:true);
        await using var session=new GameSession(8,new FixtureExecutor(store,()=>clock.Ticks,catalog,clock));
        foreach(SessionCommand command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"倒计时购买"),
            new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new Seed(Coin:0,Cera:1000)})await session.SubmitAsync(command);
        var buy=new LocalCashBuyCommand(616,100004);
        Check.Equal("Rejected",(await session.SubmitAsync(buy)).Status); // Alive in dungeon.
        Check.Equal("Dead",(await session.SubmitAsync(new LocalPlayerDeathCommand(809,218,0))).Status);
        var dead=session.Snapshot.Get<LocalDungeonState>()!;
        var before=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var assets=await store.ReadAssetsAsync(before,default);
        foreach(var invalid in new LocalCashBuyCommand[]{new(617,100000),new(618,[100004,99]),new(619,[100004,100004])})
            Check.Equal("Rejected",(await session.SubmitAsync(invalid)).Status);
        Check.True(LocalItemRules.SameAssets(assets,await store.ReadAssetsAsync(before,default)));
        CoinSql(path,"CREATE TRIGGER fail_countdown BEFORE UPDATE OF coin ON local_entry_characters BEGIN SELECT RAISE(ABORT,'countdown rollback'); END");
        Check.Equal("PersistenceFailure",(await session.SubmitAsync(buy)).Status);
        Check.True(LocalItemRules.SameAssets(assets,await store.ReadAssetsAsync(before,default)));
        CoinSql(path,"DROP TRIGGER fail_countdown");
        Check.Equal("CashBought",(await session.SubmitAsync(buy)).Status);
        var purchased=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(1L,purchased.Coin);Check.Equal(900L,purchased.Cera);
        Check.Equal(0u,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Hp);
        Check.Equal(dead,session.Snapshot.Get<LocalDungeonState>()!);
        Check.Equal("Replayed",(await session.SubmitAsync(buy)).Status);
        Check.True(LocalItemRules.SameAssets(purchased,await store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default)));
        ushort id=before.Selected!.Id;
        Check.Equal("Revived",(await session.SubmitAsync(new LocalCoinRevivalCommand(id))).Status);
        Check.Equal(0L,session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
        Check.Equal("Rejected",(await session.SubmitAsync(buy)).Status);
        Check.Equal("Dead",(await session.SubmitAsync(new LocalPlayerDeathCommand(810,218,4096))).Status);
        // Same sequence in a new death cycle is a new purchase, never the old receipt.
        Check.Equal("CashBought",(await session.SubmitAsync(buy)).Status);
        Check.Equal(800L,session.Snapshot.Get<LocalAssetsSnapshot>()!.Cera);
        clock.Ticks+=10*Stopwatch.Frequency;
        Check.Equal("Rejected",(await session.SubmitAsync(buy)).Status);
        Check.Equal("Returned",(await session.SubmitAsync(new LocalDeathExpiryCommand(dead.RunId,dead.DeathCycle+1))).Status);
        Check.Equal("Rejected",(await session.SubmitAsync(buy)).Status);
        var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var durable=await store.ReadAssetsAsync(account,default);Check.Equal(1L,durable.Coin);Check.Equal(800L,durable.Cera);
        // A fresh seed isolates insufficient funds from the timeout and recovery gates.
        await session.SubmitAsync(new LocalTownRecoveryConfirmedCommand());
        await session.SubmitAsync(new Seed(Coin:0,Cera:99,RunId:Guid.NewGuid()));
        await session.SubmitAsync(new LocalPlayerDeathCommand(809,218,0));
        var refused=(LocalCommerceOutcome)(await session.SubmitAsync(buy)).Outcome!;
        Check.Equal(LocalCommerceStatus.Rejected,refused.Result);Check.Equal((ushort)11,refused.Error);
        account=session.Snapshot.Get<LocalAccountSnapshot>()!;durable=await store.ReadAssetsAsync(account,default);
        Check.Equal(0L,durable.Coin);Check.Equal(99L,durable.Cera);
    }
    private sealed class CoinLifecycle(SqliteStateStore store) : IConnectionLifecycle
    {
        public GameSession? Owner;
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            if(transport!=TransportKind.Game)return;Owner=context.Session;
            foreach(SessionCommand command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"购买线包"),
                new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new Seed(Coin:0,Cera:1000)})
                await context.Session.SubmitAsync(command,token);
        }
        public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
        {if(transport==TransportKind.Game)await store.ReleaseOwnerAsync(session.Id,default);}
    }
    private static async Task CountdownCoinTcp()
    {
        string folder=Path.Combine(Program.Work,"countdown-coin-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var store=new SqliteStateStore(Path.Combine(folder,"state.sqlite"));await store.InitializeLocalEntryAsync(default);
        var catalog=CommerceTests.FixtureCatalog(cashServices:true);var lifecycle=new CoinLifecycle(store);var clock=new CoinClock();
        await using var sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));
        using var entry=new LocalEntryModule(store,[1],()=>0);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(
            LocalRevivalModule.Routes(LocalAssetsModule.Routes(entry.Routes())).Concat(LocalCommerceModule.Routes()),false),sink,NullLogger.Instance,
            ()=>new GameSession(8,new FixtureExecutor(store,()=>clock.Ticks,catalog,clock)),lifecycle);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
        await LocalEntryTests.Send(socket,40,Convert.FromHexString("2903DA000000"),614);
        Check.Bytes([1,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,32,614)).Body);
        // Exact body observed at 2026-10-22 15:02:29; fixture identity and transport are synthetic.
        byte[] request=Convert.FromHexString("0000010000FF00A48601000000000000000000");
        foreach(int attempt in new[]{0,1})
        {
            await LocalEntryTests.Send(socket,64,request,616);
            byte[] ack=new byte[24];ack[0]=1;ack.AsSpan(2,4).Fill(255);BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(6),100004);
            Check.Bytes(ack,(await LocalEntryTests.ReadExpected(socket,1,64,616)).Body);
            Check.Equal(900u,BinaryPrimitives.ReadUInt32LittleEndian((await LocalEntryTests.ReadExpected(socket,0,53,616)).Body.AsSpan(1)));
            if(attempt==0)Check.Bytes(Convert.FromHexString("000000000001000000010000000000000000000000000000"),
                (await LocalEntryTests.ReadExpected(socket,0,524,616)).Body);
            byte[] bag=(await LocalEntryTests.ReadExpected(socket,0,13,616)).Body;
            Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(5+119+6)));
        }
        var owner=lifecycle.Owner!;var run=owner.Snapshot.Get<LocalDungeonState>()!;
        Check.True(run.Death is not null);Check.Equal(0u,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Hp);
        await LocalEntryTests.Send(socket,41,[1,0],617);
        Check.Bytes([1,1,0,0],(await LocalEntryTests.ReadExpected(socket,1,41,617)).Body);
        Check.Bytes([1,0,1,0],(await LocalEntryTests.ReadExpected(socket,0,32,617)).Body);
        var coin=(await LocalEntryTests.ReadExpected(socket,0,14,617)).Body;
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(coin.AsSpan(9)));
        var saved=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.Equal(0L,saved.Coin);Check.Equal(900L,saved.Cera);Check.Equal(1L,saved.Mileage);
    }
}
