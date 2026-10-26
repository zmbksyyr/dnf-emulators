using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;
internal static partial class LocalDungeonSettlementTests
{
    private static async Task PaidArtifactTcp(bool freeFirst)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        var f=await Seed("paid-artifact-tcp",owner:owner.Id,token:deadline.Token);
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:100,Coin:2,Cera:3)));
        var cards=new PaidRewards(PaidArtifactPlan());var free=new CardRewards();var quests=new LocalGameplayRulesTests.QuestCatalog();
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),quests)),quests);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),new MemorySink(),NullLogger.Instance,()=>owner);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,
                new LocalRevivalExecutor(f.Store,new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                    new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),true)),free,cards);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);ushort seq=1;
            foreach(ushort actor in new ushort[]{402,403})
            {
                await LocalEntryTests.Send(client,39,Death(actor,f.Account.Selected!.Id).CompleteBody.ToArray(),seq);
                await LocalEntryTests.ReadExpected(client,0,38,seq);await LocalEntryTests.ReadExpected(client,0,37,seq);seq++;
            }
            await LocalEntryTests.Send(client,117,Boss().CompleteBody.ToArray(),seq);
            await LocalEntryTests.ReadExpected(client,0,115,seq);await LocalEntryTests.ReadExpected(client,0,31,seq);seq++;
            await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),seq);
            await LocalEntryTests.ReadExpected(client,0,34,seq);await LocalEntryTests.ReadExpected(client,0,37,seq);
            var reward=(await LocalEntryTests.ReadExpected(client,0,35,seq)).Body;
            Check.Equal(20U,BinaryPrimitives.ReadUInt32LittleEndian(reward.AsSpan(175)));
            await LocalEntryTests.ReadExpected(client,0,36,seq);seq++;
            await LocalEntryTests.Send(client,70,[],seq);await LocalEntryTests.ReadExpected(client,1,70,seq);seq++;
            if(freeFirst)
            {
                await LocalEntryTests.Send(client,71,[0,0],seq);
                Check.Bytes(EmptyCardVector(true,false),(await LocalEntryTests.ReadExpected(client,1,71,seq)).Body);
                Check.Bytes(PaidBagUpdateVector(137,false),(await LocalEntryTests.ReadExpected(client,0,14,seq)).Body);seq++;
            }
            uint balance=freeFirst?117U:80U;byte[] vector=PaidCardVector(freeFirst,0);
            BinaryPrimitives.WriteUInt32LittleEndian(vector.AsSpan(12),64501);
            await LocalEntryTests.Send(client,71,[1,0],seq);Check.Bytes(vector,(await LocalEntryTests.ReadExpected(client,1,71,seq)).Body);
            Check.Bytes(PaidBagUpdateVector(balance,false),(await LocalEntryTests.ReadExpected(client,0,14,seq)).Body);
            var pet=(await LocalEntryTests.ReadExpected(client,0,13,seq)).Body;
            Check.Equal((byte)7,pet[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(pet.AsSpan(1)));
            Check.Equal((ushort)160,BinaryPrimitives.ReadUInt16LittleEndian(pet.AsSpan(3)));
            Check.Equal(64501U,BinaryPrimitives.ReadUInt32LittleEndian(pet.AsSpan(5)));
            Check.Bytes(PaidFullBagVector(balance,f.Assets.BagExpansion,false),(await LocalEntryTests.ReadExpected(client,0,13,seq)).Body);seq++;
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;long revision=account.Selected!.Revision;
            var item=account.Selected.Gameplay.SpecialAssets.Items.Single();Check.True(item.InstanceId!=Guid.Empty&&item.Artifact!.DetailId!=Guid.Empty);
            await LocalEntryTests.Send(client,71,[1,0],seq);Check.Bytes(vector,(await LocalEntryTests.ReadExpected(client,1,71,seq)).Body);
            Check.Bytes(PaidBagUpdateVector(balance,false),(await LocalEntryTests.ReadExpected(client,0,14,seq)).Body);
            Check.Bytes(pet,(await LocalEntryTests.ReadExpected(client,0,13,seq)).Body);
            Check.Bytes(PaidFullBagVector(balance,f.Assets.BagExpansion,false),(await LocalEntryTests.ReadExpected(client,0,13,seq)).Body);seq++;
            Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            if(!freeFirst)
            {
                vector[1]=0;await LocalEntryTests.Send(client,71,[0,0],seq);
                Check.Bytes(vector,(await LocalEntryTests.ReadExpected(client,1,71,seq)).Body);
                Check.Bytes(PaidBagUpdateVector(117,false),(await LocalEntryTests.ReadExpected(client,0,14,seq)).Body);seq++;
            }
            await LocalEntryTests.Send(client,120,[],seq);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,seq)).Body);
            Check.Equal(117L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);Check.Equal(1,cards.Calls.Count);Check.Equal(1,free.Calls.Count);
            Check.True(owner.Snapshot.Active);var actual=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,deadline.Token);
            Check.True(LocalSpecialAssetsRules.Same(item,actual.Selected!.Gameplay.SpecialAssets.Items.Single()));
            var saved=await f.Store.ReadAssetsAsync(actual,deadline.Token);Check.Equal(117L,saved.Gold);Check.Equal(2L,saved.Coin);Check.Equal(3L,saved.Cera);
        }
        finally
        {
            int channel=server.ChannelPort,game=server.GamePort;client.Dispose();await server.DisposeAsync();await owner.DisposeAsync();
            Check.Equal(0,server.ActiveConnections);Check.True(owner.Completion.IsCompleted);
            foreach(int port in new[]{channel,game}.Where(port=>port>0))
            {using var released=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);released.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            using var file=new FileStream(f.Path,FileMode.Open,FileAccess.Read,FileShare.None);Check.True(file.Length>0);
        }
    }
}
