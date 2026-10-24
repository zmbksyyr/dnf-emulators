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
    private const ushort AcceptanceQuest=2000;
    private const uint AcceptanceItem=4365;
    private static string AcceptanceText=>LocalGameplayRulesTests.MeetNpc
        .Replace("meet npc","seeking",StringComparison.Ordinal)
        .Replace("100\n[/int data]","4365 3 4366 4\n[/int data]",StringComparison.Ordinal)
        +"[depend give item]\n4365 3\n[/depend give item]\n";
    private static LocalQuestDefinition AcceptanceDefinition=>LocalQuestCatalog.Parse(AcceptanceQuest,AcceptanceText);
    private static LocalItemTemplate AcceptanceTemplate(uint id=AcceptanceItem)=>new(id,LocalItemKind.Stackable,177,232,
        ushort.MaxValue,100,0,1,ushort.MaxValue,new('C',64));
    private static IEnumerable<(string,Func<Task>)> AcceptanceItemCases()
    {
        yield return("Quest acceptance item grammar and native CMD31 absolute inventory tail reject ambiguous rows",AcceptanceGrammar);
        yield return("Quest acceptance items top up once and retain identities across abandonment reconnect and completion",AcceptanceLifecycle);
        yield return("Quest acceptance items roll back the objective and inventory on full bag invalid template cancellation or storage failure",AcceptanceFailures);
        yield return("Real TCP quest acceptance publishes committed absolute item counts and suppresses repeated grants",AcceptanceTcp);
    }
    private static Task AcceptanceGrammar()
    {
        var q=AcceptanceDefinition;Check.Equal(new LocalQuestItemRequirement(AcceptanceItem,3),q.AcceptItems.Single());
        foreach(string invalid in new[]{AcceptanceText.Replace("4365 3\n[/depend","4365 4\n[/depend",StringComparison.Ordinal),
            AcceptanceText.Replace("4365 3\n[/depend","4367 3\n[/depend",StringComparison.Ordinal),
            AcceptanceText.Replace("4365 3\n[/depend","4365 0\n[/depend",StringComparison.Ordinal),
            AcceptanceText.Replace("4365 3\n[/depend","4365\n[/depend",StringComparison.Ordinal),
            AcceptanceText.Replace("4365 3\n[/depend","4365 1 4365 2\n[/depend",StringComparison.Ordinal),
            AcceptanceText.Replace("[/depend give item]","",StringComparison.Ordinal),
            AcceptanceText+"[depend give item]\n4365 1\n[/depend give item]\n"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(AcceptanceQuest,invalid));
        // Independent byte fixture: result, quest, remaining, row count, U16
        // native slot, U32 template and U32 absolute quantity (not a delta).
        Check.Bytes(Convert.FromHexString("01D0070400000001B1000D11000003000000"),
            LocalQuestsPackets.Accepted(AcceptanceQuest,4,[new(177,AcceptanceItem,3)]));
        Check.Bytes(Convert.FromHexString("01D0070400000000"),LocalQuestsPackets.Accepted(AcceptanceQuest,4));
        foreach(var rows in new LocalQuestAcceptItemWire[][]{[new(176,AcceptanceItem,1)],[new(233,AcceptanceItem,1)],
            [new(177,0,1)],[new(177,AcceptanceItem,0)],[new(177,AcceptanceItem,1),new(177,4366,1)]})
            Check.Throws<ProtocolException>(()=>LocalQuestsPackets.Accepted(AcceptanceQuest,4,rows));
        return Task.CompletedTask;
    }
    private static async Task<Fixture> AcceptanceFixture(string name,Guid? owner=null)
    {
        var f=await Fixture.Create(name,[AcceptanceDefinition],owner);f.Items=id=>id is 4365 or 4366?AcceptanceTemplate(id):null;
        return f;
    }
    private static async Task SeedAcceptance(Fixture f,ImmutableArray<LocalAssetGrant> grants)
    {
        var next=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],grants,new());
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private static async Task AcceptanceLifecycle()
    {
        var f=await AcceptanceFixture("grant-life");
        await SeedAcceptance(f,[new(AcceptanceTemplate(),1,new(0,0))]);
        Guid identity=f.Assets.Items.Single().InstanceId;long revision=f.Account.Selected!.Revision;
        var accepted=await f.Apply(new LocalQuestAcceptCommand(AcceptanceQuest));
        Check.Equal(LocalGameplayStatus.Accepted,accepted.Result);Check.Equal(2U,accepted.Remaining);
        Check.Equal(revision+1,f.Account.Selected!.Revision);Check.Equal(3U,f.Assets.Items.Single().Count);
        Check.Equal(identity,f.Assets.Items.Single().InstanceId);Check.True(f.Assets.Receipts.IsEmpty);
        string facts=f.Facts();var assets=f.Assets;
        Check.Equal(LocalQuestReply.AckOnly,(await f.Apply(new LocalQuestAcceptCommand(AcceptanceQuest))).QuestReply);
        Check.Equal(LocalQuestReply.Suppressed,(await f.Apply(new LocalQuestAcceptCommand(AcceptanceQuest))).QuestReply);
        Check.Equal(facts,f.Facts());Check.True(LocalItemRules.SameAssets(assets,f.Assets));
        var priorAccount=f.Account;var priorAssets=f.Assets;var priorReplay=f.Replay;
        await f.Reconnect(Guid.NewGuid());
        var stale=await f.Executor().ExecuteAsync(new LocalQuestAcceptCommand(AcceptanceQuest),Context(priorAccount,priorAssets,priorReplay),default);
        Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)stale.Outcome!).Result);
        Check.Equal(LocalQuestReply.AckOnly,(await f.Apply(new LocalQuestAcceptCommand(AcceptanceQuest))).QuestReply);
        Check.Equal(identity,f.Assets.Items.Single().InstanceId);Check.Equal(3U,f.Assets.Items.Single().Count);
        Check.Equal(LocalGameplayStatus.Abandoned,(await f.Apply(new LocalQuestAbandonCommand(AcceptanceQuest))).Result);
        await f.Apply(new LocalQuestAcceptCommand(AcceptanceQuest));
        Check.Equal(identity,f.Assets.Items.Single().InstanceId);Check.Equal(3U,f.Assets.Items.Single().Count);
        await SeedAcceptance(f,[new(AcceptanceTemplate(4366),4,new(0,0))]);
        Check.Equal(LocalGameplayStatus.Completed,(await f.Apply(new LocalQuestCompleteCommand(AcceptanceQuest))).Result);
        Check.True(f.Assets.Items.IsEmpty);Check.Equal(1,f.Assets.Receipts.Count);
    }
    private static async Task AcceptanceFailures()
    {
        var f=await AcceptanceFixture("grant-fail");string before=f.Facts();
        using(var cancel=new CancellationTokenSource())
        {
            cancel.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>
                await f.Executor().ExecuteAsync(new LocalQuestAcceptCommand(AcceptanceQuest),f.Context(),cancel.Token));
        }
        var discarded=await f.Executor().ExecuteAsync(new LocalQuestAcceptCommand(AcceptanceQuest),f.Context(),default);
        Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();
        Check.Equal(before,f.Facts());Check.True((await f.Store.ReadAssetsAsync(f.Account,default)).Items.IsEmpty);
        f.Sql("CREATE TRIGGER acceptance_no_write BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'acceptance rollback'); END");
        try{Check.Equal(LocalGameplayStatus.PersistenceFailure,(await f.Apply(new LocalQuestAcceptCommand(AcceptanceQuest))).Result);}
        finally{f.Sql("DROP TRIGGER acceptance_no_write");}
        Check.Equal(before,f.Facts());Check.True((await f.Store.ReadAssetsAsync(f.Account,default)).Items.IsEmpty);
        foreach(var template in new LocalItemTemplate?[]{null,AcceptanceTemplate() with {FirstBagSlot=9,LastBagSlot=56},
            AcceptanceTemplate() with {TemplateId=4366}})
        {
            f.Items=_=>template;Check.Equal(LocalGameplayStatus.Rejected,(await f.Apply(new LocalQuestAcceptCommand(AcceptanceQuest))).Result);
            Check.Equal(before,f.Facts());
        }
        f.Items=id=>AcceptanceTemplate(id);
        var filler=AcceptanceTemplate(8000) with {StackLimit=1};
        uint capacity=checked((uint)(LocalItemRules.BagLastSlot(filler,f.Assets)-filler.FirstBagSlot+1));
        await SeedAcceptance(f,[new(filler,capacity,new(0,0))]);
        before=f.Facts();var full=f.Assets;
        Check.Equal(LocalGameplayStatus.Rejected,(await f.Apply(new LocalQuestAcceptCommand(AcceptanceQuest))).Result);
        Check.Equal(before,f.Facts());Check.True(LocalItemRules.SameAssets(full,await f.Store.ReadAssetsAsync(f.Account,default)));
        Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(AcceptanceQuest));
    }
    private static async Task AcceptanceTcp()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(8,bootstrap);
        var f=await AcceptanceFixture("grant-tcp",owner.Id);
        // Existing inventory exceeds the declared grant: the reply must report
        // five, and must neither add three nor overwrite the stack with three.
        await SeedAcceptance(f,[new(AcceptanceTemplate(),5,new(0,0))]);
        bootstrap.Fixture=f;await owner.SubmitAsync(new ObserveFrameCommand("SyntheticQuestCallbackBootstrap"));
        using var entry=new LocalEntryModule(f.Store,[],()=>0);var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(new LocalQuestsModule(f.Catalog,LocalAssetsModule.ProjectGameplayAsync).Routes(entry.Routes())),
            sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));await server.StartAsync(deadline.Token);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        byte[] request=Convert.FromHexString("1F00D007");
        await LocalEntryTests.Send(client,31,request,100);
        Check.Bytes(Convert.FromHexString("01D0070200000001B1000D11000005000000"),(await LocalEntryTests.ReadExpected(client,1,31,100)).Body);
        foreach(ushort op in new ushort[]{561,21,356})await LocalEntryTests.ReadExpected(client,0,op,op==356?(ushort)0:(ushort)100);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        foreach(var packet in LocalAssetsModule.GameplayPackets(committed,character:owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected))
            await LocalEntryTests.ReadExpected(client,0,packet.Opcode,100);
        long revision=committed.Revision;
        await LocalEntryTests.Send(client,31,request,101);
        Check.Bytes(Convert.FromHexString("01D0070200000001B1000D11000005000000"),(await LocalEntryTests.ReadExpected(client,1,31,101)).Body);
        await LocalEntryTests.Send(client,31,request,102);
        await LocalEntryTests.Send(client,31,Convert.FromHexString("1F00CF07"),103);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(client,1,31,103)).Body);
        Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        Check.Equal(5U,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        await server.StopAsync();
    }
}
