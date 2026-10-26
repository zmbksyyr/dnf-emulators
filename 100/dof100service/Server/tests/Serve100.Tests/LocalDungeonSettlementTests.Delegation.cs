using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;
internal static partial class LocalDungeonSettlementTests
{
    private static void DelegationRun(Fixture f,int route)
    {
        var definition=f.Run.Definition! with {Id=route==2?100000214U:100000002U};
        if(route==2)definition=definition with {Difficulty=4,SelectableDifficulties=[4],ChallengeStages=[1,2],ChallengeStage=2};
        f.Run=f.Run with {Definition=definition};
    }
    private static async Task PremiumDelegationAtomic()
    {
        foreach(int route in new[]{0,1,2})
        {
            var f=await Seed("premium-delegation-"+route);DelegationRun(f,route);await SetCardLuck(f,8000);
            var material=new LocalItemTemplate(222,LocalItemKind.Stackable,9,64,ushort.MaxValue,100,0,1,ushort.MaxValue,new('A',64));
            await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(material,2,DateTimeOffset.UnixEpoch)],new(Gold:1000)));
            var original=LocalItemRules.All(f.Assets).Single();await Kill(f,402);await Kill(f,403);
            var catalog=LocalDungeonPaidCardRewardCatalogTests.DelegationCatalog(f.Run.Definition!,route);
            await Execute(f,Boss());Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),paidRewards:catalog,luck:CardLuckSettings)).Result);
            await Execute(f,new LocalDungeonCardLayoutCommand());
            string frozen=f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result;
            var result=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(frozen)!;
            Check.True(!result.PaidCardReward!.Surprise);long cost=result.PaidCardReward.Cost;
            Sql(f.Path,"CREATE TRIGGER delegated_paid_rollback BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'delegated paid rollback'); END");
            Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Paid(),paidRewards:catalog,luck:CardLuckSettings)).Result);
            Check.Equal(1000L,f.Assets.Gold);Check.Equal(8000,f.Account.Selected!.Gameplay.Progression.LuckPoints);
            Check.True(LocalItemRules.Same(original,LocalItemRules.All(f.Assets).Single()));
            Sql(f.Path,"DROP TRIGGER delegated_paid_rollback");
            Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:catalog,luck:CardLuckSettings)).Result);
            var received=LocalItemRules.All(f.Assets).Single();Check.Equal(3U,received.Count);Check.Equal(original.InstanceId,received.InstanceId);
            Check.Equal(1000-cost,f.Assets.Gold);Check.Equal(8000,f.Account.Selected.Gameplay.Progression.LuckPoints);
            var replacement=LocalDungeonPaidCardRewardCatalogTests.DelegationCatalog(f.Run.Definition!,route,333);
            long revision=f.Account.Selected.Revision;await Execute(f,Paid(),paidRewards:replacement,luck:CardLuckSettings);
            Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(frozen,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result);
            var cold=new SqliteStateStore(f.Path);var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            var assets=await cold.ReadAssetsAsync(account,default);Check.True(LocalItemRules.SameAssets(f.Assets,assets));
            Check.True(LocalDungeonSettlementRules.HasPaidCardClaim(assets,f.Run,result));Check.Equal(8000,account.Selected!.Gameplay.Progression.LuckPoints);
        }
    }
    private static async Task PremiumDelegationTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));var bootstrap=new SyntheticBootstrapExecutor();
        await using var owner=new GameSession(8,bootstrap);var f=await Seed("production-premium-delegation-tcp",owner:owner.Id,token:deadline.Token);
        DelegationRun(f,0);await Kill(f,402);await Kill(f,403);await SetCardLuck(f,8000);
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:1000)));await Execute(f,Boss());
        var paid=LocalDungeonPaidCardRewardCatalogTests.DelegationCatalog(f.Run.Definition!,0);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor(),paidCardRewards:paid,luck:CardLuckSettings);
        await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalDungeonSettlementModule.Routes([]),false),new MemorySink(),NullLogger.Instance,()=>owner);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var registration=deadline.Token.Register(client.Dispose);
        await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),1);
        foreach(ushort op in new ushort[]{34,37,35,36})await LocalEntryTests.ReadExpected(client,0,op,1);
        await LocalEntryTests.Send(client,70,[],2);await LocalEntryTests.ReadExpected(client,1,70,2);
        long revision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
        for(ushort seq=3;seq<=4;seq++)
        {
            await LocalEntryTests.Send(client,71,[1,0],seq);await LocalEntryTests.ReadExpected(client,1,71,seq);
            await LocalEntryTests.ReadExpected(client,0,14,seq);await LocalEntryTests.ReadExpected(client,0,13,seq);
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(revision+1,account.Selected!.Revision);Check.Equal(900L,assets.Gold);Check.Equal(8000,account.Selected.Gameplay.Progression.LuckPoints);
            Check.Equal(222U,LocalItemRules.All(assets).Single().Template.TemplateId);Check.Equal(1U,LocalItemRules.All(assets).Single().Count);
        }
    }
}
