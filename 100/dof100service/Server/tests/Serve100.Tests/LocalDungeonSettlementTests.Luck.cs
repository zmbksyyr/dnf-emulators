using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;
internal static partial class LocalDungeonSettlementTests
{
    private static readonly LocalDungeonCardRewardCatalogTests.CardLuckPolicy CardLuckSettings=new();
    private sealed class LuckyFree:ILocalDungeonCardRewardCatalog
    {
        public int Calls;
        public string Hash=>new('A',64);
        public LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weight)=>new("SyntheticLuckFree/v1",Hash,100,[PaidItem()]);
        public LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weight,byte rank,LocalCharacter character,ILocalDungeonLuckPolicy? luck)
        {Calls++;var plan=Plan(run,weight);return plan with {Luck=LocalDungeonCardLuckRules.Freeze(character,luck!,plan.Items,t=>new(t.TemplateId,4,2))};}
    }
    private sealed class LuckyPaid:ILocalDungeonPaidCardRewardCatalog
    {
        public int Calls;
        public string Hash=>new('A',64);
        public LocalDungeonPaidCardRewardPlan Plan(LocalDungeonState run,uint weight)=>PaidPlan(gold:0);
        public LocalDungeonPaidCardRewardPlan Plan(LocalDungeonState run,uint weight,LocalCharacter character,ILocalDungeonLuckPolicy? luck)
        {Calls++;var plan=Plan(run,weight);return plan with {Luck=LocalDungeonCardLuckRules.Freeze(character,luck!,plan.Items,t=>new(t.TemplateId,4,2))};}
    }
    private static async Task SetCardLuck(Fixture f,int points)
    {
        var character=f.Account.Selected!;var next=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {LuckPoints=points}}};
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,next,f.Assets,default);write.Commit();
        f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private static LocalDungeonSettlementExecutor LuckExecutor(Fixture f,LuckyFree free,LuckyPaid paid,ILocalAssetsStore? store=null)
        =>new(f.Store,store??f.Store,new FoundationExecutor(),free,paid,luck:CardLuckSettings);
    private static async Task<(Fixture F,LuckyFree Free,LuckyPaid Paid)> CardLuckFixture(string name,Guid? owner=null)
    {
        var f=await Seed("luck-card-"+name,owner:owner);await Kill(f,402);await Kill(f,403);await SetCardLuck(f,8000);
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:1000)));
        var free=new LuckyFree();var paid=new LuckyPaid();
        await Execute(f,Boss());await Execute(f,Play(),rewards:free,paidRewards:paid,luck:CardLuckSettings);
        await Execute(f,new LocalDungeonCardLayoutCommand());return(f,free,paid);
    }
    private static async Task CardLuckClaims()
    {
        foreach(bool freeFirst in new[]{true,false})
        {
            var (f,free,paid)=await CardLuckFixture("order"+freeFirst);
            string frozen=f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result;
            Check.Equal(8000,f.Account.Selected!.Gameplay.Progression.LuckPoints);
            var result=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(frozen)!;
            Check.Equal(8000,result.FreeCardReward!.Luck!.Points);Check.Equal(8000,result.PaidCardReward!.Luck!.Points);
            await SetCardLuck(f,10000); // A legitimate timer update after previews.
            var executor=LuckExecutor(f,free,paid);
            foreach(var command in freeFirst?new SessionCommand[]{Free(),Paid()}:new SessionCommand[]{Paid(),Free()})
            {var effect=await executor.ExecuteAsync(command,f.Context,default);Check.True(effect.Prepared is not null);f.Apply(effect);}
            Check.Equal(3600,f.Account.Selected!.Gameplay.Progression.LuckPoints);Check.Equal(1080L,f.Assets.Gold);
            Check.Equal(2,LocalItemRules.All(f.Assets).Count());Check.Equal(frozen,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result);
            var freeProof=JsonSerializer.Deserialize<LocalDungeonFreeCardReceiptResult>(f.Assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)].Result)!.Luck!;
            var paidProof=JsonSerializer.Deserialize<LocalDungeonPaidCardReceiptResult>(f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(f.Run)].Result)!.Luck!;
            Check.Equal(freeFirst?10000:6000,freeProof.Before);Check.Equal(freeFirst?6000:10000,paidProof.Before);
            long revision=f.Account.Selected.Revision;
            foreach(var command in new SessionCommand[]{Free(true),Paid(),Free(),Paid()})
            {var effect=await executor.ExecuteAsync(command,f.Context,default);Check.True(effect.Prepared is null);f.Apply(effect);}
            Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(3600,f.Account.Selected.Gameplay.Progression.LuckPoints);
            var cold=new SqliteStateStore(f.Path);var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            var assets=await cold.ReadAssetsAsync(account,default);Check.Equal(3600,account.Selected!.Gameplay.Progression.LuckPoints);
            Check.True(LocalItemRules.SameAssets(f.Assets,assets));
            Check.True(LocalDungeonSettlementRules.HasFreeCardClaim(assets,f.Run,result));Check.True(LocalDungeonSettlementRules.HasPaidCardClaim(assets,f.Run,result));
            var receipt=assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)];
            var output=JsonSerializer.Deserialize<LocalDungeonFreeCardReceiptResult>(receipt.Result)!;
            var tampered=assets with {Receipts=assets.Receipts.SetItem(receipt.Key,receipt with {Result=JsonSerializer.Serialize(output with {Luck=output.Luck! with {After=12}})})};
            Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.HasFreeCardClaim(tampered,f.Run,result));
        }
    }
    private static async Task CardLuckFailures()
    {
        foreach(bool isPaid in new[]{false,true})
        {
            var (f,free,paid)=await CardLuckFixture("fail"+isPaid);var executor=LuckExecutor(f,free,paid);SessionCommand command=isPaid?Paid():Free();
            var before=f.Assets;long revision=f.Account.Selected!.Revision;
            Sql(f.Path,"CREATE TRIGGER card_luck_failure BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'card luck rollback'); END");
            var effect=await executor.ExecuteAsync(command,f.Context,default);var failed=(LocalDungeonSettlementOutcome)f.Apply(effect).Outcome!;
            Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,failed.Result);Check.Equal(revision,f.Account.Selected.Revision);
            Check.Equal(8000,f.Account.Selected.Gameplay.Progression.LuckPoints);Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
            Sql(f.Path,"DROP TRIGGER card_luck_failure");
            var full=PaidItem().Template with {TemplateId=888};
            await SaveAssets(f,LocalAssetsRules.PlanGrant(f.Account,f.Assets,Enumerable.Range(9,LocalItemRules.BagLastSlot(full,f.Assets)-8).Select(_=>new LocalAssetGrant(full,1,new(123,45))).ToArray()));
            Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!).Result);
            Check.Equal(8000,f.Account.Selected.Gameplay.Progression.LuckPoints);
        }
        var (poor,freePoor,paidPoor)=await CardLuckFixture("poor");
        await SaveAssets(poor,LocalAssetMutations.PlanChange(poor.Account,poor.Assets,[],[],new(Gold:-1000)));
        Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)poor.Apply(await LuckExecutor(poor,freePoor,paidPoor).ExecuteAsync(Paid(),poor.Context,default)).Outcome!).Result);
        Check.Equal(8000,poor.Account.Selected!.Gameplay.Progression.LuckPoints);
        foreach(bool isPaid in new[]{false,true})
        {
            var (f,free,paid)=await CardLuckFixture("unknown"+isPaid);var cause=new IOException("card luck unknown COMMIT");
            SessionCommand command=isPaid?Paid():Free();var effect=await LuckExecutor(f,free,paid,new UnknownStore(f.Store,cause)).ExecuteAsync(command,f.Context,default);
            using(var write=effect.Prepared!)
            {try{write.Commit();throw new InvalidDataException("Unknown COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
            Check.Equal(8000,f.Account.Selected!.Gameplay.Progression.LuckPoints);
            var cold=new SqliteStateStore(f.Path);f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);f.Assets=await cold.ReadAssetsAsync(f.Account,default);
            Check.Equal(4800,f.Account.Selected!.Gameplay.Progression.LuckPoints);Check.Equal(1,LocalItemRules.All(f.Assets).Count());
            long revision=f.Account.Selected.Revision;
            var replay=await LuckExecutor(f,free,paid).ExecuteAsync(command,f.Context,default);Check.True(replay.Prepared is null);f.Apply(replay);
            Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(4800,f.Account.Selected.Gameplay.Progression.LuckPoints);
        }
    }
    private static async Task CardLuckPreviewRetry()
    {
        var f=await Seed("card-preview-rollback");await Kill(f,402);await Kill(f,403);await SetCardLuck(f,8000);await Execute(f,Boss());
        var free=new LuckyFree();var paid=new LuckyPaid();var executor=LuckExecutor(f,free,paid);
        Sql(f.Path,"CREATE TRIGGER preview_luck_failure BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'preview luck rollback'); END");
        var effect=await executor.ExecuteAsync(Play(),f.Context,default);Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,((LocalDungeonSettlementOutcome)f.Apply(effect).Outcome!).Result);
        Sql(f.Path,"DROP TRIGGER preview_luck_failure");await SetCardLuck(f,9000);
        effect=await executor.ExecuteAsync(Play(),f.Context,default);var success=(LocalDungeonSettlementOutcome)f.Apply(effect).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.Completed,success.Result);Check.Equal(1,free.Calls);Check.Equal(1,paid.Calls);
        Check.Equal(8000,success.Receipt!.FreeCardReward!.Luck!.Points);Check.Equal(8000,success.Receipt.PaidCardReward!.Luck!.Points);
        Check.Equal(9000,f.Account.Selected!.Gameplay.Progression.LuckPoints);
    }
    private static async Task CardLuckTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));var bootstrap=new SyntheticBootstrapExecutor();
        await using var owner=new GameSession(8,bootstrap);var (f,free,paid)=await CardLuckFixture("tcp",owner.Id);
        bootstrap.Fixture=f;bootstrap.Inner=LuckExecutor(f,free,paid);await owner.SubmitAsync(new SyntheticRetryBootstrapCommand(),deadline.Token);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalDungeonSettlementModule.Routes([]),false),new MemorySink(),NullLogger.Instance,()=>owner);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var registration=deadline.Token.Register(client.Dispose);
        await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        foreach(var (body,seq) in new[]{(new byte[]{0,0},(ushort)1),(new byte[]{1,0},(ushort)2),(new byte[]{0,0},(ushort)3),(new byte[]{1,0},(ushort)4)})
        {
            await LocalEntryTests.Send(client,71,body,seq);await LocalEntryTests.ReadExpected(client,1,71,seq);
            await LocalEntryTests.ReadExpected(client,0,14,seq);if(body[0]==1)await LocalEntryTests.ReadExpected(client,0,13,seq);
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(seq==1?4800:2880,account.Selected!.Gameplay.Progression.LuckPoints);
            Check.Equal(seq==1?1:2,LocalItemRules.All(assets).Count());Check.Equal(seq==1?1100L:1080L,assets.Gold);
        }
        var current=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var cold=new SqliteStateStore(f.Path);var saved=await cold.ReadLocalEntryAsync(current.OwnerGuid,current.Epoch,deadline.Token);
        Check.Equal(2880,saved.Selected!.Gameplay.Progression.LuckPoints);
    }
}
