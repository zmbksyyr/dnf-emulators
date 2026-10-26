using System.Buffers.Binary;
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
    private static LocalDungeonCardRewardPlan CombinedFree(uint gold=37)=>new(
        gold==0?LocalDungeonSettlementRules.ZeroGoldFreePolicy:"PVFFreeCard/v2",new('C',64),gold)
        {Items=[PaidItem()]};

    private static async Task SpecialCombinedClaims()
    {
        foreach(uint dungeon in new[]{LocalDungeonSpecialRewardRules.Ghent,MemoryDaily})
        foreach(var plan in new[]{CombinedFree(),CombinedFree(0),ArtifactCardPlan()})
        {
            var clock=new SpecialClock();var cards=new CardRewards(frozen:plan);var special=new SpecialCards{Dungeon=dungeon};
            var f=await Seed("special-combined");await StartSpecialRound(f,0,cards,special,clock);
            long day=LocalProgressionRules.DayKey(clock.Now);
            Sql(f.Path,"CREATE TRIGGER combined_claim_abort BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'combined rollback'); END");
            Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Free(),rewards:cards,specialRewards:special,timeProvider:clock)).Result);
            Check.Equal((byte)0,LocalDungeonSpecialRewardRules.Used(f.Assets,day,dungeon));
            Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(f.Run)));
            Sql(f.Path,"DROP TRIGGER combined_claim_abort");
            await Execute(f,Free(),rewards:cards,specialRewards:special,timeProvider:clock);
            Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(f.Assets,day,dungeon));
            Check.Equal((long)plan.Gold,f.Assets.Gold);
            string freeKey=LocalDungeonSettlementRules.FreeCardKey(f.Run);
            var free=f.Assets.Receipts[freeKey];Check.Equal(plan.Artifact is null?3:2,free.Grants.Length);
            long revision=f.Assets.Revision;string saved=JsonSerializer.Serialize(f.Assets.Receipts);
            await Execute(f,Free(true),rewards:cards,specialRewards:special,timeProvider:clock);
            Check.Equal(revision,f.Assets.Revision);Check.Equal(saved,JsonSerializer.Serialize(f.Assets.Receipts));
            var cold=new SqliteStateStore(f.Path);f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            f.Assets=await cold.ReadAssetsAsync(f.Account,default);
            Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(f.Assets,day,dungeon));
            Check.Equal((byte)((dungeon==MemoryDaily?3:6)-1),(await SpecialCount(f,special,clock)).Rows.Single(row=>row.Dungeon==dungeon).Remaining);
            string counterKey=LocalDungeonSpecialRewardRules.Key(day,1,dungeon);
            var corrupt=free with {Grants=free.Grants.RemoveAt(0)};
            var broken=f.Assets with {Receipts=f.Assets.Receipts.SetItem(freeKey,corrupt).SetItem(counterKey,corrupt with {Key=counterKey})};
            Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(broken,day,dungeon));
            if(plan.Artifact is not null)
            {
                corrupt=free with {SpecialGrants=[]};
                broken=f.Assets with {Receipts=f.Assets.Receipts.SetItem(freeKey,corrupt).SetItem(counterKey,corrupt with {Key=counterKey})};
                Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(broken,day,dungeon));
            }
        }
    }

    private static async Task SpecialCombinedAutomaticTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        var f=await Seed("special-combined-tcp",owner:owner.Id,token:deadline.Token);
        var clock=new SpecialClock();var cards=new CardRewards(frozen:CombinedFree());var special=new SpecialCards();
        await StartSpecialRound(f,0,cards,special,clock);
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(
            LocalDungeonSpecialRewardsModule.Routes(LocalDungeonSettlementModule.Routes(entry.Routes())),false),
            new MemorySink(),NullLogger.Instance,()=>owner,new LocalDeathLifecycle(new CardTestLifecycle()));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSpecialRewardCountExecutor(f.Store,special,
                new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalEntryExecutor(f.Store,
                    new CommerceIntegrationTests.Characters()),cards,null,special,clock),clock);
            await owner.SubmitAsync(new SyntheticRetryBootstrapCommand(),deadline.Token);
            Check.Bytes(EmptyCardVector(true,false),(await LocalEntryTests.ReadExpected(client,1,71,0)).Body);
            var bag=(await LocalEntryTests.ReadExpected(client,0,14,0)).Body;
            Check.Equal(37U,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(9)));
            await LocalEntryTests.ReadExpected(client,0,13,0);
            Check.Bytes([1,2,225,245,5,5],(await LocalEntryTests.ReadExpected(client,0,1734,0)).Body);
            await LocalEntryTests.ReadExpected(client,0,12,0);
            await LocalEntryTests.Send(client,120,[],1);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,1)).Body);
            var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(assets,LocalProgressionRules.DayKey(clock.Now)));
            Check.Equal(1U,LocalItemRules.All(assets).Single(item=>item.Template.TemplateId==811).Count);
        }
        finally{await server.StopAsync();await server.DisposeAsync();}
    }
}
