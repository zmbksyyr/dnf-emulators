using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static LocalItemTemplate? PrionMaterial(uint id)
        =>id is 10312876 or 10312874
            ?new LocalItemTemplate(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new('B',64)):null;
    private static void CheckPrionMaterials(uint seed,ImmutableArray<LocalDungeonGroundDrop> drops)
    {
        bool stone=new Random(unchecked((int)seed^412)).Next(10000)<8000;
        Check.Equal(stone?2:1,drops.Length);
        Check.Equal(drops.Length,drops.Select(d=>d.ObjectKey).Distinct().Count());
        Check.True(drops.All(d=>d.Reward.StackCount==1&&d.Reward.Gold==0));
        Check.Equal(1,drops.Count(d=>d.Reward.Template?.TemplateId==10312876));
        Check.Equal(stone?1:0,drops.Count(d=>d.Reward.Template?.TemplateId==10312874));
    }
    private static async Task<Fixture> HiddenStormFixture(string name,Guid? owner=null,ILocalAssetCarryPolicy? carryPolicy=null)
    {
        var f=await StormFixture(name,owner,carryPolicy);
        f.Run=f.Run with {Permissions=LocalStormLaneRules.HiddenIds};
        var enter=new LocalDungeonEnterCommand(100000139,true,0){Difficulty=4};
        Check.Equal(LocalDungeonStatus.EntryStarted,(await StormExecute(f,enter)).Result);
        Check.True(LocalStormLaneRules.Hidden(f.Run.Definition!.Id));
        Guid run=f.Run.RunId;long revision=f.Account.Selected!.Revision;
        Check.Equal(LocalDungeonStatus.EntryReplay,(await StormExecute(f,enter)).Result);
        Check.Equal(run,f.Run.RunId);Check.Equal(revision,f.Account.Selected.Revision);
        await StormExecute(f,new LocalDungeonLoadedCommand());await Kill(f,402);
        await StormExecute(f,new LocalDungeonMoveCommand(1,0));await StormExecute(f,new LocalDungeonLoadedCommand());await Kill(f,403);
        await StormExecute(f,new LocalDungeonMoveCommand(2,0));await StormExecute(f,new LocalDungeonLoadedCommand());
        Check.Equal(LocalDungeonSettlementStatus.ObjectConfirmed,(await Execute(f,Confirmation(405,f.Account.Selected.Id))).Result);
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(405,ushort.MaxValue))).Outcome!).Result);
        await Kill(f,404);
        Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(405,ushort.MaxValue))).Outcome!).Result);
        await StormExecute(f,new LocalDungeonMoveCommand(3,0));await StormExecute(f,new LocalDungeonLoadedCommand());
        Check.Equal(100000218U,f.Run.Room!.MapId);Check.True(!f.Run.DungeonCleared);
        return f;
    }
    internal static async Task StormLaneHiddenTransactions()
    {
        var f=await HiddenStormFixture("storm-hidden-transactions");
        Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Confirmation(412,f.Account.Selected!.Id))).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await StormExecute(f,new LocalDungeonMoveCommand(4,0))).Result);
        CombatRejected(await Combat(f,Death(412,ushort.MaxValue)),"Prion itself cannot consume arrival cleanup");
        long revision=f.Account.Selected.Revision;
        Sql(f.Path,"CREATE TRIGGER abort_prion_arrival BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'Prion arrival rollback'); END");
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(406,ushort.MaxValue))).Outcome!).Result);
        Check.Equal(revision,f.Account.Selected.Revision);Check.True(!f.Run.DeadActors.Contains(406));
        Sql(f.Path,"DROP TRIGGER abort_prion_arrival");
        for(ushort actor=406;actor<412;actor++)
        {
            var removed=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(actor,ushort.MaxValue))).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,removed.Result);Check.Equal(LocalStormLaneRules.ArrivalVersion,removed.ProvenanceVersion);
            Check.Equal(0U,removed.ExperienceAward);Check.True(removed.Drops.IsEmpty);Check.True(!f.Run.DungeonCleared);
            revision=f.Account.Selected.Revision;
            Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(actor,ushort.MaxValue))).Outcome!).Result);
            Check.Equal(revision,f.Account.Selected.Revision);
            CombatRejected(await Combat(f,Death(actor,ushort.MaxValue,1)),"Changed arrival cleanup input");
        }
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Play())).Result);
        string key=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,406);var receipt=f.Assets.Receipts[key];
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
        Check.True(input.StormCleanup!.Arrival);Check.True(input.StormCleanup.Prerequisites.IsEmpty);
        var corrupt=f.Assets with {Receipts=f.Assets.Receipts.SetItem(key,receipt with
            {Input=JsonSerializer.Serialize(input with {StormCleanup=input.StormCleanup with {Arrival=false}})})};
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,corrupt,f.Run,f.Run.Room!,406));
        var combat=new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
            new FoundationExecutor(),true,questItems:PrionMaterial);
        var report=Death(412,f.Account.Selected!.Id);
        var kill=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(report,f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,kill.Result);
        CheckPrionMaterials(f.Run.Seed,kill.Drops);
        var keys=kill.Drops.Select(d=>d.ObjectKey).ToArray();
        revision=f.Account.Selected.Revision;
        var replay=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(report,f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);Check.Equal(revision,f.Account.Selected.Revision);
        Check.True(keys.SequenceEqual(replay.Drops.Select(d=>d.ObjectKey)));
        Check.Equal(keys.Length,f.Run.GroundDrops.Count);
        Check.True(f.Run.DungeonCleared);Check.True(f.Run.ClearedRooms.Contains((3,0)));
        Check.True(!f.Run.Visited.Contains((4,0))&&!f.Run.Visited.Contains((5,0)));
        // The native boss is in room four. Empty tail maps neither gate clear
        // nor reopen a completed run's combat or settlement.
        Check.Equal(LocalDungeonStatus.Rejected,(await StormExecute(f,new LocalDungeonMoveCommand(4,0))).Result);
        var cold=new SqliteStateStore(f.Path);f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        var restored=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,412).Drops;
        CheckPrionMaterials(f.Run.Seed,restored);Check.True(keys.SequenceEqual(restored.Select(d=>d.ObjectKey)));
        for(ushort actor=406;actor<412;actor++)
            Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,actor).ScriptedRemoval);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(412,f.Account.Selected!.Id))).Result);
        var cards=new CardRewards();Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:cards)).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand());await Execute(f,Free());
        long gold=f.Assets.Gold;revision=f.Account.Selected.Revision;
        await Execute(f,Free());Check.Equal(gold,f.Assets.Gold);Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(1,cards.Calls.Count);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2))).Result);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);Check.Equal((ushort)148,f.Account.Selected.Gameplay.Progression.Fatigue);
    }
    internal static Task StormLaneHiddenTcp()=>StormLaneFinishTcp(71);
    internal static async Task StormLaneExitCardTcp()
    {
        await StormLaneFinishTcp(72);
        await StormLaneFinishTcp(42);
    }
    internal static async Task StormLaneFullWalletTimeout()
    {
        var f=await HiddenStormFixture("storm-card-retry-wallet",carryPolicy:new PaidCarryPolicy(100));
        for(ushort actor=406;actor<412;actor++)
            Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(actor,ushort.MaxValue))).Outcome!).Result);
        await Kill(f,412);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(412,f.Account.Selected!.Id))).Result);
        var clock=new CardClock();var cards=EquipmentCardRewards();
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:cards,timeProvider:clock)).Result);
        Check.Equal(LocalDungeonSettlementStatus.Layout,(await Execute(f,new LocalDungeonCardLayoutCommand(),timeProvider:clock)).Result);
        await CheckFullWalletRetries(f,clock,cards);
    }
    internal static async Task StormLaneFullBagTcp()
    {
        await StormLaneFinishTcp(42,fullBag:true);
        await StormLaneFinishTcp(71,fullBag:true);
        await StormLaneFinishTcp(72,fullBag:true,exitOption:0);
        await StormLaneFinishTcp(72,fullBag:true,exitOption:1);
        await StormLaneFinishTcp(72,fullBag:true,exitOption:2);
        await StormLaneFinishTcp(72,fullBag:true,exitOption:3);
    }
    internal static async Task StormLaneBlockedExitTcp()
    {
        await StormLaneFinishTcp(42,fullBag:true,walletFull:true);
        await StormLaneFinishTcp(72,fullBag:true,walletFull:true);
        await StormLaneFinishTcp(72,fullBag:true,exitOption:3,walletFull:true);
    }
    private static async Task StormLaneFinishTcp(ushort claimOpcode,bool fullBag=false,byte exitOption=2,bool walletFull=false)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        var f=await HiddenStormFixture($"storm-hidden-tcp-{claimOpcode}-{fullBag}-{exitOption}-{walletFull}",owner.Id,
            walletFull?new PaidCarryPolicy(100):null);
        if(fullBag)await FillCardEquipmentBag(f);
        if(walletFull)await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:100)));
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests)));
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;
        var cards=fullBag?EquipmentCardRewards():new CardRewards();
        bootstrap.Inner=new LocalMailboxPresentationExecutor(new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalDungeonExecutor(f.Store,new StormTowns(),StormLaneTests.Catalog(),new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),f.Store,f.Quests,true),true,questItems:PrionMaterial)),cards));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);ushort seq=1;
            for(ushort actor=406;actor<412;actor++)
            {
                await LocalEntryTests.Send(client,39,Death(actor,ushort.MaxValue).CompleteBody.ToArray(),seq);
                Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,seq++)).Body);
            }
            await LocalEntryTests.Send(client,120,[],seq);await LocalEntryTests.ReadExpected(client,1,120,seq++);
            Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
            await LocalEntryTests.Send(client,39,Death(412,f.Account.Selected!.Id).CompleteBody.ToArray(),seq);
            var notice=(await LocalEntryTests.ReadExpected(client,0,38,seq)).Body;
            await LocalEntryTests.ReadExpected(client,0,37,seq++);
            var bossRun=owner.Snapshot.Get<LocalDungeonState>()!;
            var materials=bossRun.GroundDrops.Values.ToImmutableArray();
            CheckPrionMaterials(bossRun.Seed,materials);
            Check.Equal((ushort)materials.Length,BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(2)));
            await LocalEntryTests.Send(client,117,Confirmation(412,f.Account.Selected.Id).CompleteBody.ToArray(),seq);
            Check.Bytes([1,1,156,1],(await LocalEntryTests.ReadExpected(client,0,115,seq)).Body);
            Check.Bytes([0],(await LocalEntryTests.ReadExpected(client,0,31,seq++)).Body);
            await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),seq);
            foreach(ushort opcode in new ushort[]{34,37,35,36})await LocalEntryTests.ReadExpected(client,0,opcode,seq);seq++;
            var cleared=owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal(100000218U,cleared.Room!.MapId);
            Check.True(cleared.DungeonCleared&&!cleared.Visited.Contains((4,0))&&!cleared.Visited.Contains((5,0)));
            async Task ReadCardGrant()
            {
                await LocalEntryTests.ReadExpected(client,1,71,seq);
                await LocalEntryTests.ReadExpected(client,0,14,seq);
                if(fullBag)Check.Bytes(LocalMailPackets.AlarmCount(1),(await LocalEntryTests.ReadExpected(client,0,99,seq)).Body);
            }
            if(claimOpcode!=42)
            {
                await LocalEntryTests.Send(client,69,[],seq);await LocalEntryTests.ReadExpected(client,1,69,seq++);
                await LocalEntryTests.Send(client,70,[],seq);await LocalEntryTests.ReadExpected(client,1,70,seq++);
                byte townPreview=exitOption==3?(byte)3:(byte)2;
                await LocalEntryTests.Send(client,72,[2,townPreview,1],seq);
                Check.Bytes([1,2,townPreview],(await LocalEntryTests.ReadExpected(client,1,72,seq++)).Body);
                Check.True(!owner.Snapshot.Get<LocalDungeonSettlementState>()!.EmptyCardRevealed);
            }
            if(walletFull&&claimOpcode==72)
            {
                // Rejected retry must leave an independent way to escape the same result board.
                await LocalEntryTests.Send(client,72,[2,0,1],seq);
                Check.Bytes([0,22,0,0],(await LocalEntryTests.ReadExpected(client,1,72,seq++)).Body);
                Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>() is {ExitOption:null,EmptyCardRevealed:false});
            }
            if(exitOption is 0 or 1)
            {
                await LocalEntryTests.Send(client,72,[2,exitOption,1],seq);
                await ReadCardGrant();
                Check.Bytes([1,2,exitOption],(await LocalEntryTests.ReadExpected(client,1,72,seq++)).Body);
                Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>() is {ExitOption:null,EmptyCardRevealed:true});
            }
            await LocalEntryTests.Send(client,claimOpcode,claimOpcode switch {71=>Free().CompleteBody.ToArray(),72=>[1,exitOption,0],_=>[]},seq);
            if(!walletFull&&exitOption is 2 or 3)await ReadCardGrant();
            if(claimOpcode==71)await LocalEntryTests.Send(client,72,[1,2,0],++seq);
            if(exitOption==0)await LocalEntryTests.ReadExpected(client,0,36,seq);
            if(claimOpcode!=42)Check.Bytes([1,1,exitOption],(await LocalEntryTests.ReadExpected(client,1,72,seq)).Body);
            await LocalEntryTests.ReadExpected(client,0,23,seq);await LocalEntryTests.ReadExpected(client,0,24,seq++);
            Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(exitOption is 2 or 3,owner.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true);
            var cold=new SqliteStateStore(f.Path);var saved=await cold.ReadLocalEntryAsync(owner.Id,account.Epoch,deadline.Token);
            var assets=await cold.ReadAssetsAsync(saved,deadline.Token);
            Check.Equal((ushort)148,saved.Selected!.Gameplay.Progression.Fatigue);
            Check.True(assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(cleared)));
            if(walletFull)
            {
                Check.Equal(100L,assets.Gold);
                Check.True(!assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(cleared)));
                Check.True(!saved.Selected.Gameplay.Mailbox.DeliveryReceipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(cleared)));
                Check.Equal(1,cards.Calls.Count);return;
            }
            Check.True(assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(cleared)));
            Check.Equal(f.Assets.Gold+37,assets.Gold);Check.Equal(1,cards.Calls.Count);
            if(fullBag)CheckCardMail(saved,assets,cleared);
        }
        catch(Exception error)
        {throw new InvalidDataException(string.Join('\n',sink.Traces.Where(t=>t.Outcome is not ("Received" or "Sending" or "Sent" or "SendEnqueued")).Select(t=>t.Outcome+": "+t.Detail)),error);}
        finally{client.Dispose();await server.StopAsync();await server.DisposeAsync();}
    }
}
