using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class QuestCallbackReplayTests
{
    private static IEnumerable<(string,Func<Task>)> PastCases()
    {
        yield return("Past quests native wire and resource eligibility preserve level branches children and excluded awards",PastRules);
        yield return("Past quests invisible PVF scene flags follow completed parents on skip and N342",PastSceneFlags);
        yield return("Past quests SQLite preview rollback cancellation repeat and replacement owner retain zero rewards",PastLifecycle);
        yield return("Past quests carry required PVF story materials across level and branch boundaries",PastStoryMaterials);
        yield return("Past quests material grants share the SQLite commit and reject partial inventory writes",PastMaterialCommit);
        yield return("Past quests real TCP1422 then1449 publishes committed flags active and manual without invented ACK",PastTcp);
    }
    private static string PastText=>LocalGameplayRulesTests.MeetNpc.Replace("`[normal]`","`[epic]`",StringComparison.Ordinal);
    private sealed class PastCatalog(LocalQuestDefinition[] regular,ImmutableArray<LocalPastQuestDefinition> past) : ILocalQuestCatalog,ILocalPastQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>regular.SingleOrDefault(q=>q.Id==id);
        public ImmutableArray<LocalQuestDefinition> All=>regular.ToImmutableArray();
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>throw new Exception("Skipping must not query rewards");
        public ImmutableArray<LocalPastQuestDefinition> PastQuests=>past;
    }
    private static async Task<Fixture> PastFixture(string name,Guid? owner=null)
    {
        var q=LocalQuestCatalog.Parse(100,PastText);var original=await Fixture.Create("past"+name,[q],owner);
        var character=original.Account.Selected! with {Level=17};
        using(var save=await original.Store.PrepareGameplayChangeAsync(original.Account,original.Assets,character,original.Assets,default))
        {save.Commit();original.Account=save.ProposedAccount;}
        return new(){Store=original.Store,File=original.File,Account=original.Account,Assets=await original.Store.ReadAssetsAsync(original.Account,default),
            Catalog=new PastCatalog([q],[LocalQuestCatalog.ParsePast(100,PastText)!])};
    }
    private static async Task PastRules()
    {
        Check.Equal(0U,LocalPastQuestsPackets.ReadPreview([0,0,0,0]));
        Check.Equal(1234U,LocalPastQuestsPackets.ReadPreview([0xd2,4,0,0]));
        foreach(int length in new[]{0,2,3,5,6})Check.Throws<ProtocolException>(()=>LocalPastQuestsPackets.ReadPreview(new byte[length]));
        LocalPastQuestsPackets.ReadComplete([]);Check.Throws<ProtocolException>(()=>LocalPastQuestsPackets.ReadComplete([0]));
        Check.Bytes([1],LocalPastQuestsPackets.PreviewResult(true));Check.Bytes([0,7,0],LocalPastQuestsPackets.PreviewResult(false));
        var f=await PastFixture("rules");var c=f.Account.Selected!;var q=LocalQuestCatalog.ParsePast(100,PastText)!;
        Check.True(LocalQuestCatalog.ParsePast(101,LocalGameplayRulesTests.MeetNpc) is null);
        Check.True(LocalQuestCatalog.ParsePast(101,PastText+"[account quest]\n") is null);
        Check.True(LocalQuestCatalog.ParsePast(101,PastText+"[job change quest]\n2\n") is null);
        Check.True(LocalQuestCatalog.ParsePast(101,PastText+"[reward type]\n`[awakening type]`\n") is null);
        Check.True(LocalQuestCatalog.ParsePast(101,PastText+"[casecade clear]\n900\n[/casecade clear]\n") is not null);
        Check.True(LocalQuestCatalog.ParsePast(101,PastText.Replace("meet npc","unimplemented objective",StringComparison.Ordinal)) is not null);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParsePast(101,PastText+"[pre required quest]\n0\n[/pre required quest]\n"));
        var definitions=ImmutableArray.Create(q,q with {Id=101,Level=17},q with {Id=102,Job=1},q with {Id=103,Required=[[100]]},
            q with {Id=104,Children=[105]},q with {Id=105,Epic=false,Parent=104},q with {Id=106,Children=[999]},
            q with {Id=107,Answers=[(200,1)]},q with {Id=108,Answers=[(200,0)]},q with {Id=109,Collisions=[200]},
            q with {Id=110,Children=[111]},q with {Id=111,Epic=false,Parent=110,Children=[110]},q with {Id=112,Required=[[999]]},
            q with {Id=113,Children=[114]},q with {Id=114,Epic=false,Parent=113,Required=[[999]]},
            q with {Id=115,Children=[116,117]},q with {Id=116,Epic=false,Parent=115},q with {Id=117,Epic=false,Parent=115,Required=[[116]]},
            q with {Id=118,QuestionChoices=3},q with {Id=119,Answers=[(118,1)]},q with {Id=120,Answers=[(118,0)]});
        c=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(200,2)}}};
        c=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.Add(118,new(q.Hash,[0],ImmutableHashSet<string>.Empty){Answer=1})}}};
        var after=LocalPastQuestsRules.Complete(c,definitions,default);
        Check.True(after.Gameplay.Quests.Cleared.Keys.Order().SequenceEqual(new ushort[]{100,103,104,105,107,115,116,117,118,119,200}));
        Check.Equal((byte)2,after.Gameplay.Quests.Cleared[118]);Check.True(after.Gameplay.Quests.Active.IsEmpty);
        Check.Equal((byte)2,after.Gameplay.Quests.Cleared[200]);Check.Equal(c.Gameplay.Progression,after.Gameplay.Progression);
        Check.True(ReferenceEquals(after,LocalPastQuestsRules.Complete(after,definitions,default)));
        Check.Throws<InvalidDataException>(()=>LocalPastQuestsRules.Complete(c with {Level=16},definitions,default));
        using var canceled=new CancellationTokenSource();canceled.Cancel();
        Check.Throws<OperationCanceledException>(()=>LocalPastQuestsRules.Complete(c,definitions,canceled.Token));
    }
    private static async Task PastLifecycle()
    {
        var f=await PastFixture("life");await f.Apply(new LocalQuestAcceptCommand(100));
        string before=f.Facts();long revision=f.Account.Selected!.Revision;
        Check.Equal(LocalGameplayStatus.Unchanged,(await f.Apply(new LocalPastQuestsCommand(true))).Result);Check.Equal(before,f.Facts());
        Rejected(await f.Apply(new LocalPastQuestsCommand(true,100)));
        var wrongTown=await f.Executor().ExecuteAsync(new LocalPastQuestsCommand(false),f.Context(f.Account with {Phase=LocalEntryPhase.TownLoading}),default);
        Rejected((LocalGameplayOutcome)wrongTown.Outcome!);
        var discarded=await f.Executor().ExecuteAsync(new LocalPastQuestsCommand(false),f.Context(),default);
        Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();Check.Equal(before,f.Facts());
        f.Sql("CREATE TRIGGER past_fail BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'past failure'); END");
        try{Rejected(await f.Apply(new LocalPastQuestsCommand(false)),LocalGameplayStatus.PersistenceFailure);Check.Equal(before,f.Facts());}
        finally{f.Sql("DROP TRIGGER past_fail");}
        using(var canceled=new CancellationTokenSource())
        {canceled.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>await f.Executor().ExecuteAsync(new LocalPastQuestsCommand(false),f.Context(),canceled.Token));}
        Check.Equal(before,f.Facts());var original=f.Account;var assets=f.Assets;
        Check.Equal(LocalGameplayStatus.Completed,(await f.Apply(new LocalPastQuestsCommand(false))).Result);
        Check.Equal(revision+1,f.Account.Selected!.Revision);Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[100]);
        Check.True(f.Account.Selected.Gameplay.Quests.Active.IsEmpty);Check.True(LocalItemRules.SameAssets(assets,f.Assets));
        Check.Equal(original.Selected!.Gameplay.Progression,f.Account.Selected.Gameplay.Progression);Check.True(f.Assets.Receipts.IsEmpty);
        Rejected(await f.Apply(new LocalQuestCompleteCommand(100)));
        string completed=f.Facts();Check.Equal(LocalGameplayStatus.Unchanged,(await f.Apply(new LocalPastQuestsCommand(false))).Result);Check.Equal(completed,f.Facts());
        var stale=f.Context();await f.Reconnect(Guid.NewGuid());
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[100]);
        Rejected((LocalGameplayOutcome)(await f.Executor().ExecuteAsync(new LocalPastQuestsCommand(false),stale,default)).Outcome!,LocalGameplayStatus.LeaseLost);
        Check.Equal(LocalGameplayStatus.Unchanged,(await f.Apply(new LocalPastQuestsCommand(false))).Result);
    }
    private static async Task PastSceneFlags()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare([6211,6218,6308,6315,6352,6380,12372,12373,12384]);
        var f=await PastFixture("scenes");var hero=f.Account.Selected!;
        Check.Equal(3,quests.SceneParents.Length);
        foreach(var (id,flag) in new (ushort,ushort)[]{(6211,6218),(6308,6315),(6352,6380)})
        {
            var parent=quests.SceneParents.Single(q=>q.Id==id);
            Check.True(parent.SceneFlags.SequenceEqual([flag]));
            Check.True(LocalQuestsRules.AcceptanceIssue(hero,quests.Get(flag)!,quests) is not null);
            var older=hero with {Gameplay=hero.Gameplay with {Quests=LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(id,1)}}};
            Check.Equal((byte)1,LocalQuestsModule.NativeCleared(older,quests:quests)[4+flag]);
            Check.True(!older.Gameplay.Quests.Cleared.ContainsKey(flag));
            var skipped=LocalPastQuestsRules.Complete(hero with {Level=100},[parent with {Required=[],Parent=0}],default);
            Check.True(skipped.Gameplay.Quests.Cleared.Keys.ToHashSet().SetEquals([id,flag]));
            Check.True(ReferenceEquals(skipped,LocalPastQuestsRules.Complete(skipped,[parent],default)));
        }
    }
    private static async Task PastTcp()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(8,bootstrap);
        var f=await PastFixture("tcp",owner.Id);await f.Apply(new LocalQuestAcceptCommand(100));
        bootstrap.Fixture=f;await owner.SubmitAsync(new ObserveFrameCommand("SyntheticQuestCallbackBootstrap"));
        using var entry=new LocalEntryModule(f.Store,[],()=>0);var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},
            new RouteRegistry(new LocalQuestsModule(f.Catalog,LocalAssetsModule.ProjectGameplayAsync).Routes(entry.Routes())),sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));await server.StartAsync(deadline.Token);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var close=deadline.Token.Register(client.Dispose);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(client,1422,[0,0,0,0],100);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,1422,100)).Body);
        Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Quests.Cleared.IsEmpty);
        await LocalEntryTests.Send(client,1449,[],101);
        var flags=await LocalEntryTests.ReadExpected(client,0,356,0);Check.True(flags.Compressed);
        Check.Bytes(LocalQuestsPackets.Cleared(new Dictionary<ushort,byte>{{100,1}}),flags.Body);
        Check.Bytes([0,0,0,0],(await LocalEntryTests.ReadExpected(client,0,561,101)).Body);
        await LocalEntryTests.ReadExpected(client,0,21,101);
        var committed=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal((byte)1,(await f.Store.ReadLocalEntryAsync(owner.Id,committed.Epoch,default)).Selected!.Gameplay.Quests.Cleared[100]);
        await LocalEntryTests.Send(client,1422,[1,0,0,0],102);
        Check.Bytes(LocalPastQuestsPackets.PreviewResult(false),(await LocalEntryTests.ReadExpected(client,1,1422,102)).Body);
        Check.Equal(0,sink.Traces.Count(t=>t.Outcome=="Sent"&&t.Class==1&&t.Opcode==1449));
        await server.StopAsync();
    }
}
