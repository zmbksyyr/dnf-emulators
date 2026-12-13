using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Real Host handlers, GameSession and isolated SQLite. The existing unlocked
// pages below are handwritten synthetic saved state, not a purchase policy.
internal static class LocalSkillStyleIntegrationTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("SkillStyle260 Host owner route rejects locked character with native error1 and no write",Locked);
        yield return("SkillStyle260 Host owner route switches saved synthetic pages reconnects and refuses stale index without write",SwitchAndRestore);
        yield return("SkillStyle29 Host training persists independent ordinary pages across switches and reconnect",TrainAndRestore);
        yield return("SkillStyle260 actual deferred SQLite COMMIT failure rolls back pages wallets revision and owner publication",CommitFailure);
    }
    private static async Task Locked()
    {
        var fixture=await Seed("locked",false);
        await using var route=await Harness.Open(fixture);
        var account=route.Account;var assets=route.Assets;string facts=Facts(fixture);
        var result=await route.Call(0);
        Check.Equal("LocalSkillsRejected",result.Outcome);Rejected(route,1);
        Check.Equal(0,route.Store.Prepares);Check.Equal(0,route.Store.Commits);
        Check.True(ReferenceEquals(account,route.Account));Check.True(ReferenceEquals(assets,route.Assets));
        Check.True(route.Account.Selected!.Gameplay.SkillStyles is null);
        Check.Equal(facts,Facts(fixture));
        Check.Equal(10000L,route.Assets.Cera);Check.Equal(123456L,route.Assets.Gold);Check.Equal(23L,route.Assets.Coin);
    }
    private static async Task SwitchAndRestore()
    {
        var fixture=await Seed("switch",true);
        await using var route=await Harness.Open(fixture);
        var initial=route.Account.Selected!.Gameplay;long revision=route.Account.Selected!.Revision;
        Check.Equal((byte)0,initial.SkillStyles!.Active);
        var switched=await route.Call(0);
        Check.Equal("LocalSkillsSkillStyleSwitched",switched.Outcome);Accepted(route,1);
        EqualProfile(ExpectedPage1(initial),route.Account.Selected!.Gameplay);
        Check.Equal(revision+1,route.Account.Selected!.Revision);
        Check.Equal(1,route.Store.Prepares);Check.Equal(1,route.Store.Commits);
        Check.Equal(10000L,route.Assets.Cera);Check.Equal(123456L,route.Assets.Gold);Check.Equal(23L,route.Assets.Coin);
        var account=route.Account;var assets=route.Assets;string saved=Facts(fixture);
        var stale=await route.Call(0);
        Check.Equal("LocalSkillsRejected",stale.Outcome);Rejected(route,19);
        Check.Equal(saved,Facts(fixture));Check.Equal(1,route.Store.Prepares);Check.Equal(1,route.Store.Commits);
        Check.True(ReferenceEquals(account,route.Account));Check.True(ReferenceEquals(assets,route.Assets));
        // Reconnect while page1 is selected, through login and a new session
        // owner. No synthetic state is reapplied during this restoration.
        await route.DisposeAsync();
        await using var restored=await Harness.Open(fixture);
        EqualProfile(ExpectedPage1(initial),restored.Account.Selected!.Gameplay);
        Check.Equal(revision+1,restored.Account.Selected!.Revision);
        var returned=await restored.Call(1);
        Check.Equal("LocalSkillsSkillStyleSwitched",returned.Outcome);Accepted(restored,0);
        EqualProfile(initial,restored.Account.Selected!.Gameplay);
        Check.Equal(revision+2,restored.Account.Selected!.Revision);
        await restored.DisposeAsync();
        await using var secondRestore=await Harness.Open(fixture);
        EqualProfile(initial,secondRestore.Account.Selected!.Gameplay);
        Check.Equal(10000L,secondRestore.Assets.Cera);Check.Equal(123456L,secondRestore.Assets.Gold);Check.Equal(23L,secondRestore.Assets.Coin);
    }
    private static async Task TrainAndRestore()
    {
        var fixture=await Seed("training",true);
        await using var route=await Harness.Open(fixture);
        var initial=route.Account.Selected!.Gameplay;
        Check.Equal("LocalSkillsSkillStyleSwitched",(await route.Call(0)).Outcome);
        // Native C29: page1, one skill10 increment, manual mode, checksum tail.
        var learned=await route.CallPacket(29,[1,1,10,0,0,1,0,0,0,0,0]);
        Check.Equal("LocalSkillsLearned",learned.Outcome);
        Check.Equal((ushort)13,route.Account.Selected!.Gameplay.Progression.Sp);
        Check.Equal((byte)2,route.Account.Selected!.Gameplay.Skills.Single(s=>s.Id==10).Level);
        Check.Equal((ushort)4,route.Account.Selected!.Gameplay.Skills.Single(s=>s.Id==10).Slot);
        Check.Equal((ushort)17,route.Account.Selected!.Gameplay.SkillStyles!.Other.Sp);
        Check.True(initial.Skills.SequenceEqual(route.Account.Selected!.Gameplay.SkillStyles!.Other.Skills));
        Check.Equal(2,route.Frames.Count);
        Check.Equal((ushort)29,route.Frames[0].Opcode);
        Check.Bytes([1,1,13,0,16,0,1,4,10,0,2,0,0],route.Frames[0].Body);
        Check.Equal((ushort)19,route.Frames[1].Opcode);
        string beforeInvalid=Facts(fixture);
        Check.Equal("LocalSkillsRejected",(await route.CallPacket(29,[0,1,10,0,0,1,0,0,0,0,0])).Outcome);
        Check.Bytes([0,19,0],route.Frames.Single().Body);
        Check.Equal(beforeInvalid,Facts(fixture));
        Check.Equal("LocalSkillsSkillStyleSwitched",(await route.Call(1)).Outcome);
        Check.True(initial.Skills.SequenceEqual(route.Account.Selected!.Gameplay.Skills));
        Check.Equal(initial.Progression,route.Account.Selected!.Gameplay.Progression);
        Check.Equal("LocalSkillsLearned",(await route.CallPacket(29,[0,1,11,0,0,1,0,0,0,0,0])).Outcome);
        Check.Equal((ushort)7,route.Account.Selected!.Gameplay.Progression.Sp);
        var saved=route.Account.Selected!.Gameplay;
        await route.DisposeAsync();
        await using var restored=await Harness.Open(fixture);
        EqualProfile(saved,restored.Account.Selected!.Gameplay);
        Check.Equal("LocalSkillsSkillStyleSwitched",(await restored.Call(0)).Outcome);
        var second=restored.Account.Selected!.Gameplay;
        Check.Equal((ushort)13,second.Progression.Sp);
        Check.Equal((byte)2,second.Skills.Single(s=>s.Id==10).Level);
        Check.True(second.Skills.All(s=>s.Id!=11));
        Check.Equal((ushort)7,second.SkillStyles!.Other.Sp);
        Check.Equal((byte)2,second.SkillStyles.Other.Skills.Single(s=>s.Id==11).Level);
        Check.Equal(10000L,restored.Assets.Cera);
        Check.True(initial.DuelSkills!.Skills.SequenceEqual(second.DuelSkills!.Skills));
        Check.Bytes(initial.CommandLocks!.Value.ToArray(),second.CommandLocks!.Value.ToArray());
    }
    private static async Task CommitFailure()
    {
        var fixture=await Seed("commit",true);
        await using var route=await Harness.Open(fixture);
        var account=route.Account;var assets=route.Assets;string facts=Facts(fixture);
        fixture.Sql("""
            CREATE TABLE skill_style_fault_parent(id INTEGER PRIMARY KEY);
            CREATE TABLE skill_style_fault_child(id INTEGER REFERENCES skill_style_fault_parent(id) DEFERRABLE INITIALLY DEFERRED);
            CREATE TRIGGER skill_style_commit_fault AFTER UPDATE OF gameplay_json ON local_entry_characters
                WHEN NEW.gameplay_json<>OLD.gameplay_json
                BEGIN INSERT INTO skill_style_fault_child VALUES(999); END;
            """);
        var failed=await route.Call(0);
        Check.Equal("LocalSkillsPersistenceFailure",failed.Outcome);Check.Equal("Commit",failed.Detail);
        Rejected(route,7);
        Check.Equal(1,route.Store.Prepares);Check.Equal(1,route.Store.Commits);
        Check.Equal("AssetsCommit",route.Store.LastCommitFailure);
        Check.Equal(1,route.Store.Disposals);
        Check.Equal(facts,Facts(fixture));Check.Equal(0L,Scalar(fixture,"SELECT COUNT(*) FROM skill_style_fault_child"));
        Check.True(ReferenceEquals(account,route.Account));Check.True(ReferenceEquals(assets,route.Assets));
        Check.True(route.Session.Snapshot.Active);Check.True(route.Session.UncertainCommit is null);
        fixture.Sql("DROP TRIGGER skill_style_commit_fault");
        var retry=await route.Call(0);
        Check.Equal("LocalSkillsSkillStyleSwitched",retry.Outcome);Accepted(route,1);
        EqualProfile(ExpectedPage1(account.Selected!.Gameplay),route.Account.Selected!.Gameplay);
        Check.Equal(2,route.Store.Commits);Check.Equal(10000L,route.Assets.Cera);
    }
    private static void Rejected(Harness route,ushort code)
    {
        Check.Equal(1,route.Frames.Count);var packet=route.Frames.Single();
        Check.Equal((byte)1,packet.Class);Check.Equal((ushort)260,packet.Opcode);Check.Equal(route.Sequence,packet.Sequence);
        // Independent native shared-ACK vector; no builder creates expected bytes.
        Check.Bytes([0,(byte)code,(byte)(code>>8)],packet.Body);
    }
    private static void Accepted(Harness route,byte active)
    {
        Check.Equal(2,route.Frames.Count);
        Check.Equal((byte)0,route.Frames[0].Class);Check.Equal((ushort)19,route.Frames[0].Opcode);
        Check.Equal((byte)1,route.Frames[1].Class);Check.Equal((ushort)260,route.Frames[1].Opcode);
        Check.Equal(route.Sequence,route.Frames[0].Sequence);Check.Equal(route.Sequence,route.Frames[1].Sequence);
        // Hand-encoded protobuf page0: SP17/TP11, skill10 rank2 slot8 and
        // skill11 rank1 slot2. Page1: SP23/TP16, skill10 rank1 slot4 and
        // skill12 rank3 slot102. Page ordering remains fixed across selection.
        Check.Bytes(Convert.FromHexString("2E000000081312140811100B1A060808100A18021A060802100B18011214081710101A060804100A18011A060866100C1803"),route.Frames[0].Body);
        Check.Bytes([1,active],route.Frames[1].Body);
    }
    private static LocalGameplayProfile ExpectedPage1(LocalGameplayProfile initial)=>initial with
    {
        Skills=[new(10,1,4),new(12,3,102)],Progression=initial.Progression with {Sp=23,Tp=16},
        SkillStyles=new(1,new([new(10,2,8),new(11,1,2)],17,11))
    };
    private static void EqualProfile(LocalGameplayProfile expected,LocalGameplayProfile actual)
        =>Check.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(expected),JsonSerializer.SerializeToNode(actual)),"Complete saved gameplay differs");
    private static async Task<QuestCinematicTests.Fixture> Seed(string name,bool unlocked)
    {
        var fixture=await QuestCinematicTests.Fixture.Create("skill-style-"+name);
        var original=fixture.Account.Selected!.Gameplay;
        var profile=original with
        {
            Skills=[new(10,2,8),new(11,1,2)],Progression=original.Progression with {Sp=17,Tp=11},
            SkillStyles=unlocked?new(0,new([new(10,1,4),new(12,3,102)],23,16)):null,
            DuelSkills=new([new(10,4,6)],42,7),
            CommandLocks=Enumerable.Range(0,512).Select(i=>(byte)(i*13)).ToImmutableArray()
        };
        // Offline setup of this isolated synthetic database only. This creates
        // an existing legal two-page save without invoking acquisition rules.
        await fixture.Store.ReleaseOwnerAsync(fixture.Account.OwnerGuid,default);
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=fixture.File,Pooling=false}.ToString()))
        {
            db.Open();using var transaction=db.BeginTransaction();
            using var sql=db.CreateCommand();sql.Transaction=transaction;
            sql.CommandText="UPDATE local_entry_characters SET gameplay_json=$profile,gold=123456,coin=23 WHERE id=$id; UPDATE local_entry_accounts SET cera=10000 WHERE account='local'";
            sql.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(profile));sql.Parameters.AddWithValue("$id",fixture.Account.Selected!.Id);
            sql.ExecuteNonQuery();transaction.Commit();
        }
        return fixture;
    }
    private static string Facts(QuestCinematicTests.Fixture fixture)=>fixture.Facts()+"|"+
        Scalar(fixture,"SELECT cera FROM local_entry_accounts WHERE account='local'")+"|"+
        Scalar(fixture,"SELECT asset_revision FROM local_entry_accounts WHERE account='local'");
    private static long Scalar(QuestCinematicTests.Fixture fixture,string text)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=fixture.File,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
        db.Open();using var sql=db.CreateCommand();sql.CommandText=text;return Convert.ToInt64(sql.ExecuteScalar());
    }
    private sealed record Bootstrap : SessionCommand;
    private sealed record BootstrapOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) : IModuleOutcome
    {public string Status=>"SyntheticSkillStyleState";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Owner(QuestCinematicTests.Fixture fixture,TrackedStore store) : ICommandExecutor
    {
        private readonly LocalSkillsExecutor _skills=new(store,new LocalGameplayRulesTests.SlotSkillsCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Bootstrap?ValueTask.FromResult(new CommandEffect("SyntheticSkillStyleState",new BootstrapOutcome(fixture.Account,fixture.Assets)))
                :_skills.ExecuteAsync(command,context,token);
    }
    private sealed class Harness : IAsyncDisposable
    {
        private readonly QuestCinematicTests.Fixture _fixture;private readonly RouteContext _context;
        private bool _disposed;
        public GameSession Session {get;}
        public TrackedStore Store {get;}
        public List<WirePacket> Frames {get;}=[];
        public ushort Sequence {get;private set;}=10;
        public LocalAccountSnapshot Account=>Session.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalAssetsSnapshot Assets=>Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        private Harness(QuestCinematicTests.Fixture fixture,GameSession session,TrackedStore store)
        {
            _fixture=fixture;Session=session;Store=store;
            _context=new(session,(bytes,_)=>{Frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        }
        public static async Task<Harness> Open(QuestCinematicTests.Fixture fixture)
        {
            var store=new TrackedStore(fixture.Store);var session=new GameSession(8,new Owner(fixture,store));
            try
            {
                await fixture.Reconnect(session.Id);await session.SubmitAsync(new Bootstrap());
                return new(fixture,session,store);
            }
            catch{await session.DisposeAsync();throw;}
        }
        public Task<RouteResult> Call(byte current)=>CallPacket(260,[current,0,0,0,0]);
        public async Task<RouteResult> CallPacket(ushort opcode,byte[] body)
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));Frames.Clear();Sequence++;
            byte[] frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,Sequence,body);
            var handler=LocalSkillsModule.Routes([]).Single(route=>route.Key.Opcode==opcode).Value;
            return await handler.HandleAsync(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ClientToServer),_context,deadline.Token);
        }
        public async ValueTask DisposeAsync()
        {
            if(_disposed)return;_disposed=true;_fixture.Account=Account;_fixture.Assets=Assets;
            await Session.DisposeAsync();
        }
    }
    // Observe actual preparation/COMMIT boundaries without changing their
    // proposals, exceptions or SQLite behavior.
    private sealed class TrackedStore(SqliteStateStore actual) : ILocalAssetsStore
    {
        public int Prepares,Commits,Disposals;public string? LastCommitFailure;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            var write=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);Prepares++;
            return new TrackedWrite(this,write);
        }
        private sealed class TrackedWrite(TrackedStore owner,IPreparedLocalAssetsWrite actual) : IPreparedLocalAssetsWrite
        {
            private int _disposed;
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public LocalBattlePassGameplayProgress? BattlePassProgress=>actual.BattlePassProgress;
            public void Commit()
            {
                owner.Commits++;
                try{actual.Commit();}
                catch(LocalEntryPersistenceException ex){owner.LastCommitFailure=ex.Phase;throw;}
            }
            public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0){owner.Disposals++;actual.Dispose();}}
        }
    }
}
