using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalDungeonSelectionReturnTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dungeon selector selected lease checks account owner epoch phase character and revision",SelectedLease);
        yield return("Dungeon selector C132 cancellation preserves complete saved facts and uses the existing recovery barrier",Storage);
        yield return("Dungeon selector return SQL rollback and replacement lease never publish a cancelled selector",RollbackAndLease);
        yield return("Dungeon selector real TCP C132 teardown repeat and C35 restore complete assets skills and quests",()=>Tcp(false));
        yield return("Dungeon selector native TCP opens and returns without synthetic party notices",()=>Tcp(true));
    }
    private static readonly LocalQuestDefinition Quest=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc);
    private static readonly ILocalQuestCatalog Quests=new LocalGameplayRulesTests.QuestCatalog(Quest);
    private sealed class Towns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38 && area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==38 && area is 0 or 1 or 2 && x<1000 && y<1000;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>from.Town==38 && from.Area==0 && to.Town==38 && to.Area==2;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>IsRoom(town,area)?new(38,0,699,284,5):null;
        public int? DungeonGate(ushort town,ushort area)=>town==38 && area==2?2:null;
    }
    private sealed class Dungeons : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2?[3U]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==2 && id==3?new(3,1,0,0,0,new(0,0,100,[])):null;
    }
    private sealed record Seed : SessionCommand;
    private sealed record FixtureState(byte State,LocalTownPoint? ReturnPoint=null) : SessionCommand;
    private sealed class Executor(SqliteStateStore store) : ICommandExecutor
    {
        private readonly ICommandExecutor _inner=new LocalRevivalExecutor(store,
            new LocalDungeonExecutor(store,new Towns(),new Dungeons(),
                new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates(),new Towns()))));
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is FixtureState state)
            {
                var before=context.Snapshot.Get<LocalAccountSnapshot>()!;
                var selected=before.Selected! with {State=state.State,Revision=checked(before.Selected!.Revision+1),
                    RoomReturnPoint=state.ReturnPoint??before.Selected.RoomReturnPoint};
                var next=before with {Selected=selected,Characters=before.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()};
                return new("Fixture",Prepared:new EntryWrite(await store.PrepareSaveAsync(before,next,false,token)));
            }
            if(command is not Seed)return await _inner.ExecuteAsync(command,context,token);
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets=await store.ReadAssetsAsync(account,token);
            var profile=new LocalGameplayProfile([new(1,1,0)],new(13,7,2,0,91,156,20261012,37,23),
                new(LocalQuestState.Empty.Active.Add(100,new(Quest.Hash,[1],ImmutableHashSet<string>.Empty)),
                    LocalQuestState.Empty.Cleared.Add(101,1)),true);
            var selectedCharacter=account.Selected! with {Gameplay=profile};
            var template=new LocalItemTemplate(100,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,new('A',64)){WornSlotIsNative=true};
            var planned=LocalAssetMutations.PlanChange(account,assets,[],[new(template,1,new(1234567,45))],new(Gold:321,Coin:7-assets.Coin),new("fixture:earned","opaque-input","opaque-result"));
            return new("Fixture",Prepared:new SeedWrite(await store.PrepareGameplayChangeAsync(account,assets,selectedCharacter,planned,token),context.SessionId));
        }
    }
    private sealed class EntryWrite(IPreparedLocalEntryWrite write) : IPreparedCommandEffect
    {
        public CommandEffect Success=>new("Fixture",new LocalEntryOutcome(LocalEntryStatus.PositionSaved,write.Proposed,true));
        public CommandEffect? Commit(){write.Commit();return null;}
        public void Dispose()=>write.Dispose();
    }
    private sealed class SeedWrite(IPreparedLocalAssetsWrite write,Guid owner) : IPreparedCommandEffect
    {
        public CommandEffect Success=>new("Fixture",new SeedOutcome(write.ProposedAccount,write.ProposedAssets,new(owner,950)));
        public CommandEffect? Commit(){write.Commit();return null;}
        public void Dispose()=>write.Dispose();
    }
    private sealed record SeedOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonActorSpace Space) : IModuleOutcome
    {
        public string Status=>"Fixture";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,Space,LocalDungeonState.Empty,
            new LocalDungeonSettlementState(Account.OwnerGuid,Account.Epoch,Account.Selected!.Id,Guid.NewGuid(),402,true)
                {ExitOption=2,ExitDungeon=3,ExitGate=2,ExitBody="old-confirmation"}];
    }
    private static async Task Initialize(GameSession session)
    {
        foreach(var (command,status) in new (SessionCommand,string)[]{(new LocalLoginCommand(),"LoggedIn"),(new LocalListCommand(),"List"),
            (new LocalCreateCommand(0,"选图回城"),"Created"),(new LocalSelectCommand(0),"Selected"),
            (new LocalTownSyncCommand(),"TownLoading"),(new LocalTownSyncCommand(),"TownReady"),
            // New characters start in the home room (Area1); qualify the outdoor
            // origin through the real room-return command before changing gate.
            (new LocalRoomReturnCommand(),"RoomReturned"),(new LocalTownChangeCommand(38,2,84,249,5,38,0),"TownAreaChanged"),
            (new FixtureState(0,new(38,0,699,284,5)),"PositionSaved"),(new Seed(),"Fixture")})
        {
            var result=await session.SubmitAsync(command);
            Check.True(command is Seed?result.Outcome is SeedOutcome:result.Outcome is LocalEntryOutcome,
                $"Selector fixture {command.GetType().Name}: unexpected outcome {result.Outcome?.GetType().Name}");
            Check.True(result.Status==status,$"Selector fixture {command.GetType().Name}: expected {status}, received {result.Status}");
        }
        var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(LocalEntryPhase.TownReady,account.Phase);Check.Equal(session.Id,account.OwnerGuid);
        Check.Equal(new LocalTownPoint(38,2,84,249,5),LocalTownRules.Point(account.Selected!));
        Check.Equal(new LocalTownPoint(38,0,699,284,5),account.Selected!.RoomReturnPoint!);
        Check.Equal((byte)0,account.Selected.State);Check.Equal(37U,account.Selected.Gameplay.Progression.Hp);
        Check.Equal(23U,account.Selected.Gameplay.Progression.Mp);
        Check.True(session.Snapshot.Get<LocalAssetsSnapshot>()!.Current(account));
    }
    private static async Task SelectedLease()
    {
        string path=Path.Combine(Program.Work,"selector-lease-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        await using var session=new GameSession(8,new Executor(store));await Initialize(session);
        var snapshot=session.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>()!;var character=account.Selected!;
        var dungeon=new LocalDungeonExecutor(store,new Towns(),new Dungeons(),new FoundationExecutor());
        foreach(var stale in new[]{account with {OwnerGuid=Guid.NewGuid()},account with {Epoch=account.Epoch+1},
            account with {Phase=LocalEntryPhase.TownLoading},account with {Selected=character with {Id=checked((ushort)(character.Id+1))}},
            account with {Selected=character with {Revision=character.Revision+1}}})
        {
            var context=new CommandContext(stale.OwnerGuid,snapshot with {Modules=snapshot.Modules!.SetItem(typeof(LocalAccountSnapshot),stale)});
            await Check.ThrowsAsync<LocalEntryLeaseException>(()=>dungeon.ExecuteAsync(new LocalDungeonSelectCommand(0),context,default).AsTask());
        }
        using(LocalAccountContext.Use("other"))
            await Check.ThrowsAsync<LocalEntryLeaseException>(()=>store.ReadSelectedLeaseAsync(session.Id,account.Epoch,default));
        await Check.ThrowsAsync<OperationCanceledException>(()=>store.ReadSelectedLeaseAsync(session.Id,account.Epoch,new CancellationToken(true)));
        Check.Equal("SelectorOpened",(await session.SubmitAsync(new LocalDungeonSelectCommand(0))).Status);
        using(var replacement=await store.PrepareLoginAsync(Guid.NewGuid(),default))replacement.Commit();
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>session.SubmitAsync(new LocalDungeonSelectCommand(0)));
        Check.Equal(account,session.Snapshot.Get<LocalAccountSnapshot>()!);
    }
    private static async Task Storage()
    {
        string path=Path.Combine(Program.Work,"selector-preserve-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        await using var session=new GameSession(8,new Executor(store));await Initialize(session);
        Sql(path,"UPDATE local_weapon_assets SET raw119=CAST(substr(raw119,1,117)||X'A57E' AS BLOB),detail=X'019AF7' WHERE template_id=100;");
        string unopenedFacts=Facts(path);
        var unopened=(LocalRevivalOutcome)(await session.SubmitAsync(new LocalDungeonSelectionReturnCommand())).Outcome!;
        Check.Equal(LocalRevivalStatus.Returned,unopened.Result);Check.True(unopened.CancelledSelector);
        Check.True(unopened.Recovery is {SelectorOnly:false});
        Check.True(!LocalAssetsRules.CanMove(unopened.Account,unopened.Run,unopened.Recovery));
        Check.Equal(unopenedFacts,Facts(path));
        Check.Equal("Restored",(await session.SubmitAsync(new LocalTownRecoveryConfirmedCommand())).Status);
        Check.Equal("SelectorOpened",(await session.SubmitAsync(new LocalDungeonSelectCommand(0))).Status);
        var account=session.Snapshot.Get<LocalAccountSnapshot>()!;var selector=session.Snapshot.Get<LocalDungeonState>()!;
        Check.True(selector.Current(account));Check.Equal(LocalDungeonPhase.Selecting,selector.Phase);Check.Equal(2,selector.Gate);
        var assets=await store.ReadAssetsAsync(account,default);var executor=new LocalRevivalExecutor(store,new FoundationExecutor());
        CommandContext Context(LocalDungeonState run,LocalAccountSnapshot? owner=null)=>new(session.Id,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),owner??account)
                .Add(typeof(LocalDungeonState),run).Add(typeof(LocalAssetsSnapshot),assets)));
        foreach(var denied in new[]{selector with {Phase=LocalDungeonPhase.Idle},selector with {Phase=LocalDungeonPhase.Loading},
            selector with {Phase=LocalDungeonPhase.Ready},selector with {Owner=Guid.NewGuid()},selector with {Epoch=account.Epoch+1},
            selector with {CharacterId=checked((ushort)(account.Selected!.Id+1))},selector with {RunId=Guid.NewGuid()},
            selector with {Definition=new Dungeons().Get(2,3,1)}})
        {
            var result=await executor.ExecuteAsync(new LocalDungeonSelectionReturnCommand(),Context(denied),default);
            Check.Equal(LocalRevivalStatus.Rejected,((LocalRevivalOutcome)result.Outcome!).Result);Check.True(result.Prepared is null);
        }
        Check.Equal(LocalRevivalStatus.Rejected,((LocalRevivalOutcome)(await executor.ExecuteAsync(new LocalDungeonReturnCommand(),Context(selector),default)).Outcome!).Result);
        string before=Facts(path);var space=session.Snapshot.Get<LocalDungeonActorSpace>()!;
        // Even a trigger rejecting every character write cannot block a pure selector cancellation.
        Sql(path,"CREATE TRIGGER fixture_no_write BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'unexpected selector write'); END;");
        var returned=(LocalRevivalOutcome)(await session.SubmitAsync(new LocalDungeonSelectionReturnCommand())).Outcome!;
        Check.True(returned.CancelledSelector && returned.Recovery!.Current(returned.Account));
        Check.True(returned.Recovery is {SelectorOnly:true});
        Check.True(LocalAssetsRules.CanMove(returned.Account,returned.Run,returned.Recovery));
        Check.True(!LocalAssetsRules.CanMove(returned.Account,returned.Run,returned.Recovery! with {SelectorOnly=false}));
        Check.Equal(LocalDungeonPhase.Idle,session.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal(space,session.Snapshot.Get<LocalDungeonActorSpace>()!);
        Check.Equal(LocalDungeonSettlementState.Empty,session.Snapshot.Get<LocalDungeonSettlementState>()!);
        Check.Equal(before,Facts(path));
        Check.Equal((byte)0x7E,returned.Assets!.Weapons.Single().Raw119[118]);Check.Bytes([1,0x9A,0xF7],returned.Assets.Weapons.Single().Detail.ToArray());
        Check.Equal(37U,returned.Account.Selected!.Gameplay.Progression.Hp);Check.Equal(23U,returned.Account.Selected.Gameplay.Progression.Mp);
        Check.Equal("Rejected",(await session.SubmitAsync(new LocalDungeonSelectCommand(0))).Status);
        Check.Equal("Rejected",(await session.SubmitAsync(new LocalDungeonEnterCommand(3,true,0))).Status);
        var replay=(LocalRevivalOutcome)(await session.SubmitAsync(new LocalDungeonSelectionReturnCommand())).Outcome!;
        Check.Equal(LocalRevivalStatus.Returned,replay.Result);Check.True(replay.StateChanges.IsEmpty);Check.Equal(before,Facts(path));
        Check.Equal("Restored",(await session.SubmitAsync(new LocalTownRecoveryConfirmedCommand())).Status);
        Check.Equal("Returned",(await session.SubmitAsync(new LocalDungeonSelectionReturnCommand())).Status);
        Check.Equal(before,Facts(path));
        Check.Equal("Restored",(await session.SubmitAsync(new LocalTownRecoveryConfirmedCommand())).Status);
        Check.Equal("SelectorOpened",(await session.SubmitAsync(new LocalDungeonSelectCommand(0))).Status);
        Check.Equal(before,Facts(path));
    }
    private static async Task RollbackAndLease()
    {
        string path=Path.Combine(Program.Work,"selector-rollback-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        await using var session=new GameSession(8,new Executor(store));await Initialize(session);
        var fixture=await session.SubmitAsync(new FixtureState(3));
        Check.True(fixture.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.PositionSaved});
        Check.Equal("PositionSaved",fixture.Status);
        Check.Equal((byte)3,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.State);
        Check.Equal("SelectorOpened",(await session.SubmitAsync(new LocalDungeonSelectCommand(0))).Status);
        string before=Facts(path);var selector=session.Snapshot.Get<LocalDungeonState>()!;
        Check.True(selector.Current(session.Snapshot.Get<LocalAccountSnapshot>()!));
        Check.Equal(LocalDungeonPhase.Selecting,selector.Phase);Check.Equal(2,selector.Gate);
        Sql(path,"CREATE TRIGGER fixture_cancel_failure BEFORE UPDATE OF state ON local_entry_characters WHEN NEW.state=0 BEGIN SELECT RAISE(ABORT,'selector rollback'); END;");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>await session.SubmitAsync(new LocalDungeonSelectionReturnCommand()));
        Check.Equal(before,Facts(path));Check.Equal(selector,session.Snapshot.Get<LocalDungeonState>()!);
        Check.True(session.Snapshot.Get<LocalTownRecovery>()?.Current(session.Snapshot.Get<LocalAccountSnapshot>()!)!=true);
        Sql(path,"DROP TRIGGER fixture_cancel_failure;");
        var returned=(LocalRevivalOutcome)(await session.SubmitAsync(new LocalDungeonSelectionReturnCommand())).Outcome!;
        Check.Equal((byte)0,returned.Account.Selected!.State);Check.Equal(37U,returned.Account.Selected.Gameplay.Progression.Hp);
        Check.Equal(7L,returned.Assets!.Coin);Check.Equal(321L,returned.Assets.Gold);Check.True(returned.Recovery!.Current(returned.Account));
        var stale=returned.Account;using(var replacement=await store.PrepareLoginAsync(Guid.NewGuid(),default))replacement.Commit();
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await session.SubmitAsync(new LocalDungeonSelectionReturnCommand()));
        Check.Equal(stale,session.Snapshot.Get<LocalAccountSnapshot>()!);
        await store.ReleaseOwnerAsync(stale.OwnerGuid,default);
    }
    private sealed class Lifecycle(SqliteStateStore store) : IConnectionLifecycle
    {
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {if(transport==TransportKind.Game)await Initialize(context.Session);}
        public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
        {if(transport==TransportKind.Game)await store.ReleaseOwnerAsync(session.Id,default);}
    }
    private static async Task Tcp(bool nativePartyNotices)
    {
        string folder=Path.Combine(Program.Work,"selector-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"state.sqlite");var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        await using var sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));
        using var entry=new LocalEntryModule(store,[1],()=>0);GameSession? owner=null;
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(
            LocalRevivalModule.Routes(LocalAssetsModule.Routes(entry.Routes()),Quests),false),sink,NullLogger.Instance,
            ()=>owner=new GameSession(8,new Executor(store)),new Lifecycle(store),nativePartyNotices:nativePartyNotices,nativeChannelInformation:nativePartyNotices);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
        // The reported training popup sends 5000 in C15/C16 before C132.
        // The unsupported entry must retain its rejection, but cancellation
        // must tear down the native scene without closing the TCP owner.
        await LocalEntryTests.Send(socket,15,Convert.FromHexString("88130000"),40);
        Check.Bytes([0,4],(await LocalEntryTests.ReadExpected(socket,1,15,40)).Body);
        await LocalEntryTests.Send(socket,16,Convert.FromHexString("881300000000000001FFFF00000000000000000000"),41);
        Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,41)).Body);
        var session=owner??throw new InvalidOperationException("TCP owner was not created");
        string rejectedFacts=Facts(path);
        byte[] area=Convert.FromHexString("010026000000025400F9000500"),town=Convert.FromHexString("2602010001005400F9000500");
        foreach(ushort sequence in new ushort[]{42,43})
        {
            await LocalEntryTests.Send(socket,132,[],sequence);
            Check.Bytes(area,(await LocalEntryTests.ReadExpected(socket,0,23,sequence)).Body);
            Check.Bytes(town,(await LocalEntryTests.ReadExpected(socket,0,24,sequence)).Body);
            Check.Equal(rejectedFacts,Facts(path));
        }
        await LocalEntryTests.Send(socket,35,Convert.FromHexString("5400F900056400"),44);
        // Selector teardown refreshes the mailbox without announcing unread
        // mail again, including this first recovery on the synthetic owner.
        foreach(ushort op in RecoveryPackets())
        {
            var restored=await LocalEntryTests.ReadExpected(socket,0,op,44);
            if(op==9)Check.Bytes(Convert.FromHexString("01000F270100001300030000"),restored.Body);
        }
        Check.True((await LocalEntryTests.ReadExpected(socket,0,356,0)).Compressed);
        await LocalEntryTests.ReadExpected(socket,0,120,44);
        Check.True(!session.Snapshot.Get<LocalTownRecovery>()!.Current(session.Snapshot.Get<LocalAccountSnapshot>()!));
        Check.Equal(37U,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Hp);
        await OpenSelector(50); // Proves the same TCP owner can resume normal selection.
        Check.Equal(LocalDungeonPhase.Selecting,session.Snapshot.Get<LocalDungeonState>()!.Phase);
        string before=Facts(path);
        await LocalEntryTests.Send(socket,132,[],51);
        // Independent synthetic vectors: no C132 ACK, then the existing native 23/24 teardown.
        Check.Bytes(area,(await LocalEntryTests.ReadExpected(socket,0,23,51)).Body);
        Check.Bytes(town,(await LocalEntryTests.ReadExpected(socket,0,24,51)).Body);Check.Equal(before,Facts(path));
        // Observed C132518 -> C64521 has no intervening C35. Assets remain ready
        // after selector cancellation, while the following15/16 still fail until35.
        Check.True(session.Snapshot.Get<LocalTownRecovery>() is {SelectorOnly:true});
        Check.True(LocalAssetsRules.CanMove(session.Snapshot.Get<LocalAccountSnapshot>()!,
            session.Snapshot.Get<LocalDungeonState>(),session.Snapshot.Get<LocalTownRecovery>()));
        await LocalEntryTests.Send(socket,132,[],52);
        Check.Bytes(area,(await LocalEntryTests.ReadExpected(socket,0,23,52)).Body);
        Check.Bytes(town,(await LocalEntryTests.ReadExpected(socket,0,24,52)).Body);Check.Equal(before,Facts(path));
        await LocalEntryTests.Send(socket,15,new byte[4],53);
        Check.Bytes([0,4],(await LocalEntryTests.ReadExpected(socket,1,15,53)).Body);
        await LocalEntryTests.Send(socket,16,Convert.FromHexString("030000000000000000FFFF00000000000000000000"),54);
        Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,54)).Body);Check.Equal(before,Facts(path));
        await LocalEntryTests.Send(socket,35,Convert.FromHexString("5400F900056400"),55);
        foreach(ushort op in RecoveryPackets())
        {
            var packet=await LocalEntryTests.ReadExpected(socket,0,op,55);
            if(op==9)Check.Bytes(Convert.FromHexString("01000F270100001300030000"),packet.Body);
            if(op==19)Check.True(packet.Body.Length>0);
            if(op==561)Check.Bytes([1,0,0,0,100,0,1,0,0,0],packet.Body);
        }
        var cleared=await LocalEntryTests.ReadExpected(socket,0,356,0);Check.True(cleared.Compressed);
        await LocalEntryTests.ReadExpected(socket,0,120,55);
        Check.True(!session.Snapshot.Get<LocalTownRecovery>()!.Current(session.Snapshot.Get<LocalAccountSnapshot>()!));
        Check.Equal(37U,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Hp);
        await LocalEntryTests.Send(socket,35,Convert.FromHexString("5400F900056400"),56);
        await OpenSelector(57,verifyFacts:false); // ACK15 also drains the preceding C35 position save.
        string afterPosition=Facts(path);
        await LocalEntryTests.Send(socket,132,[0],58);
        using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            byte[] byteBuffer=new byte[1];Check.Equal(0,await socket.ReceiveAsync(byteBuffer,SocketFlags.None,deadline.Token));
        }
        Check.Equal(afterPosition,CharacterFacts(path));
        IEnumerable<ushort> RecoveryPackets()=>new ushort[]{2,2}
            .Concat(new ushort[]{13,14,53,13,2,13,13,105,14,14,14,97,19,561,21});
        async Task OpenSelector(ushort sequence,bool verifyFacts=true)
        {
            string facts=Facts(path);
            await LocalEntryTests.Send(socket,15,new byte[4],sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,sequence)).Body);
            // Native solo leadership is initialized locally; N9 here would
            // create a visible party. Strict packet reads reject any extra N9.
            foreach(ushort op in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(socket,0,op,sequence);
            if(verifyFacts)Check.True(facts==Facts(path),"Opening the selector changed saved character or asset facts");
        }
    }
    private static void Sql(string path,string text)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();
        using var command=db.CreateCommand();command.CommandText=text;command.ExecuteNonQuery();
    }
    private static string Facts(string path)=>CharacterFacts(path);
    private static string CharacterFacts(string path)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());db.Open();
        var rows=new List<string>();
        foreach(string table in new[]{"local_entry_characters","local_weapon_assets","local_item_assets"})
        {
            using var command=db.CreateCommand();command.CommandText=$"SELECT * FROM {table} ORDER BY 1";
            using var reader=command.ExecuteReader();
            while(reader.Read())rows.Add(table+":"+string.Join("|",Enumerable.Range(0,reader.FieldCount).Select(i=>reader.GetValue(i) is byte[] bytes?Convert.ToHexString(bytes):reader.GetValue(i).ToString())));
        }
        return string.Join("\n",rows);
    }
}
