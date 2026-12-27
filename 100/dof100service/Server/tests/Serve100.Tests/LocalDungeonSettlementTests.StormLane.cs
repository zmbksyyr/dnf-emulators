using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class StormTowns:ILocalTownRoutes
    {
        public bool IsRoom(ushort t,ushort a)=>false;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint a,LocalTownPoint b,byte l)=>true;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
        public int? DungeonGate(ushort t,ushort a)=>182;
    }
    private static async Task<Fixture> StormFixture(string name,Guid? owner=null,ILocalAssetCarryPolicy? carryPolicy=null)
    {
        var f=await Seed(name,owner:owner,carryPolicy:carryPolicy);
        var character=f.Account.Selected! with {Level=100,Gameplay=f.Account.Selected!.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12172,1)},
                Progression=f.Account.Selected.Gameplay.Progression with {Fatigue=156,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)}}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Selecting,182,LocalStormLaneRules.NormalIds);
        return f;
    }
    private static LocalDungeonExecutor StormEntry(Fixture f,ILocalAssetsStore? store=null)=>new(f.Store,new StormTowns(),StormLaneTests.Catalog(),
        new FoundationExecutor(),store??f.Store,f.Quests,true);
    private static async Task<LocalDungeonOutcome> StormExecute(Fixture f,SessionCommand command)
        =>(LocalDungeonOutcome)f.Apply(await StormEntry(f).ExecuteAsync(command,f.Context,default)).Outcome!;
    internal static async Task StormLaneTransactions()
    {
        var f=await StormFixture("storm-transactions");var catalog=StormLaneTests.Catalog();var character=f.Account.Selected!;
        Check.Equal(144,catalog.AvailableForCharacter(182,character).Length);
        Check.True(catalog.AvailableForCharacter(182,character with {Level=95}).IsEmpty);
        Check.True(catalog.AvailableForCharacter(183,character).IsEmpty);
        Check.True(catalog.AvailableForCharacter(182,character with {Gameplay=character.Gameplay with {Quests=LocalQuestState.Empty}}).IsEmpty);
        Check.True(catalog.GetForCharacter(182,100000003,character,0,[],4,0) is not null);
        Check.True(catalog.GetForCharacter(182,100000003,character,0,[],0,0) is null);
        Check.True(catalog.GetForCharacter(183,100000003,character,0,[],4,0) is null);
        Check.True(catalog.GetForCharacter(182,100000139,character,0,[],4,0) is not null);
        var enter=new LocalDungeonEnterCommand(100000003,true,0){Difficulty=4};
        Check.Equal(LocalDungeonStatus.Rejected,(await StormExecute(f,enter with {Difficulty=0})).Result);
        long revision=f.Account.Selected!.Revision;
        Sql(f.Path,"CREATE TRIGGER abort_storm_entry BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'storm admission rollback'); END");
        try{Check.Equal(LocalDungeonStatus.Rejected,(await StormExecute(f,enter)).Result);}catch(LocalEntryPersistenceException){}
        Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(0,LocalStormLaneRules.Recent(f.Assets).Length);
        Check.Equal(LocalDungeonPhase.Selecting,f.Run.Phase);Sql(f.Path,"DROP TRIGGER abort_storm_entry");
        Check.Equal(LocalDungeonStatus.EntryStarted,(await StormExecute(f,enter)).Result);
        Check.Equal((ushort)148,f.Account.Selected.Gameplay.Progression.Fatigue);LocalStormLaneRules.RequireEntry(f.Assets,f.Run);
        uint selected=f.Run.Definition!.Id;Guid runId=f.Run.RunId;revision=f.Account.Selected.Revision;
        Check.Equal(LocalDungeonStatus.EntryReplay,(await StormExecute(f,enter)).Result);
        Check.Equal(selected,f.Run.Definition.Id);Check.Equal(runId,f.Run.RunId);Check.Equal(revision,f.Account.Selected.Revision);
        Check.Equal(LocalDungeonStatus.Loaded,(await StormExecute(f,new LocalDungeonLoadedCommand())).Result);
        await Kill(f,402);
        Check.Equal(LocalDungeonStatus.RoomStarted,(await StormExecute(f,new LocalDungeonMoveCommand(1,0))).Result);
        Check.Equal((ushort)148,f.Account.Selected.Gameplay.Progression.Fatigue);
        await StormExecute(f,new LocalDungeonLoadedCommand());
        revision=f.Account.Selected.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ObjectConfirmed,(await Execute(f,Confirmation(404,character.Id))).Result);
        Check.Equal(revision,f.Account.Selected.Revision);Check.True(f.Pending.Confirmations.IsEmpty);
        var cleanup=Death(404,ushort.MaxValue);var early=f.Apply(await Combat(f,cleanup));
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)early.Outcome!).Result);
        Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,404)));
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(404,character.Id))).Outcome!).Result);
        await Kill(f,403);Check.True(!f.Run.ClearedRooms.Contains((1,0)));
        Sql(f.Path,"CREATE TRIGGER abort_storm_cleanup BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'storm cleanup rollback'); END");
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,cleanup)).Outcome!).Result);
        Check.True(!f.Run.DeadActors.Contains(404));Sql(f.Path,"DROP TRIGGER abort_storm_cleanup");
        var removed=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,cleanup)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,removed.Result);Check.Equal(LocalStormLaneRules.CleanupVersion,removed.ProvenanceVersion);
        Check.Equal(0U,removed.ExperienceAward);Check.True(removed.Drops.IsEmpty);Check.True(!f.Run.DungeonCleared);
        Check.True(f.Run.ClearedRooms.Contains((1,0)));revision=f.Account.Selected.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,cleanup)).Outcome!).Result);
        Check.Equal(revision,f.Account.Selected.Revision);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(404,ushort.MaxValue,1))).Outcome!).Result);
        var death=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,404);Check.True(death.ScriptedRemoval);
        Check.Equal(LocalDungeonSettlementStatus.ObjectConfirmed,(await Execute(f,Confirmation(404,character.Id))).Result);
        Check.Equal(revision,f.Account.Selected.Revision);
        string key=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,404);var receipt=f.Assets.Receipts[key];
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
        var corrupt=f.Assets with {Receipts=f.Assets.Receipts.SetItem(key,receipt with {Input=JsonSerializer.Serialize(input with {StormCleanup=input.StormCleanup! with {Hash=new('F',64)}})})};
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,corrupt,f.Run,f.Run.Room!,404));
        await StormExecute(f,new LocalDungeonMoveCommand(2,0));await StormExecute(f,new LocalDungeonLoadedCommand());
        Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Confirmation(405,character.Id))).Result);
        Check.True(!f.Run.DungeonCleared);
        await Kill(f,405);Check.True(f.Run.DungeonCleared);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(405,character.Id))).Result);
        var cards=new CardRewards();Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:cards)).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand());Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free())).Result);
        long gold=f.Assets.Gold;revision=f.Account.Selected.Revision;await Execute(f,Free());
        Check.Equal(gold,f.Assets.Gold);Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(1,cards.Calls.Count);
        var coldStore=new SqliteStateStore(f.Path);var coldAccount=await coldStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var coldAssets=await coldStore.ReadAssetsAsync(coldAccount,default);Check.Equal(gold,coldAssets.Gold);
        Check.Equal(selected,LocalStormLaneRules.Recent(coldAssets).Single());LocalStormLaneRules.RequireEntry(coldAssets,f.Run);
        var history=coldAssets.Receipts;
        for(int i=0;i<8;i++)
        {
            Guid id=Guid.NewGuid();uint dungeon=LocalStormLaneRules.NormalIds[i];
            var row=new LocalStormLaneEntryInput(i%2==0?LocalStormLaneRules.LegacyPolicy:LocalStormLaneRules.Policy,f.Run.CharacterId,id,100000003,dungeon,0,new('A',64));
            history=history.Add(LocalStormLaneRules.EntryKey(id),new(LocalStormLaneRules.EntryKey(id),JsonSerializer.Serialize(row),"admitted",coldAssets.Revision+i+1));
        }
        var recentAssets=coldAssets with {Receipts=history,Revision=coldAssets.Revision+8};
        var recent=LocalStormLaneRules.Recent(recentAssets);Check.Equal(7,recent.Length);Check.True(!recent.Contains(LocalStormLaneRules.NormalIds[0]));
        byte rate=catalog.GetForCharacter(182,100000003,character,0,[],4)!.StormHiddenRate;
        for(uint seed=0;seed<132;seed++)Check.True(!recent.Contains(LocalStormLaneRules.Choose(LocalStormLaneRules.NormalIds,recentAssets,seed,rate)));
        foreach(int expected in new[]{0,10,37,100})
        {
            var changed=StormLaneTests.Catalog(StormLaneTests.Routes.Replace("\n10\n",$"\n{expected}\n",StringComparison.Ordinal));
            byte changedRate=changed.GetForCharacter(182,100000003,character,0,[],4)!.StormHiddenRate;
            int hidden=0;
            for(uint seed=0;seed<100;seed++)
            {
                uint route=LocalStormLaneRules.Choose(LocalStormLaneRules.AllIds,recentAssets,seed,changedRate);
                Check.True(!recent.Contains(route));if(LocalStormLaneRules.Hidden(route))hidden++;
            }
            Check.Equal(expected,hidden);
        }
    }
    private static LocalDungeonDeathCommand StormAttributedDeath(uint actor,ushort player)
    {
        // Synthetic 88-byte vector shaped like the observed native player C39.
        byte[] body=Death(actor,player,rows:1).CompleteBody.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(31),0x0111);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33),player);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(35),100);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(43),1);
        return new(actor,player,body.ToImmutableArray());
    }
    private static LocalDungeonDeathCommand StormMixedDeath(ushort actor,ushort player)
    {
        byte[] body=Death(actor,player,rows:2).CompleteBody.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(31),0x0211);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33),actor);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(35),3);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(43),1);
        StormAttributedDeath(actor,player).CompleteBody.AsSpan(31,14).CopyTo(body.AsSpan(45));
        return new(actor,player,body.ToImmutableArray());
    }
    internal static async Task StormLaneAssistedOre()
    {
        var f=await StormFixture("storm-assisted-ore");
        // 用真实矿怪与地图编号替换合成首房，保留选路、入场和击杀回执。
        var catalog=LocalDungeonCatalog.ParseStormLaneResources(StormLaneTests.World,StormLaneTests.Routes,
            id=>StormLaneTests.ReadDungeon(id).Replace("`map` 0 0 1 ","`map` 0 0 100000092 ",StringComparison.Ordinal),
            id=>id==100000092?StormLaneTests.Map(1).Replace("1 1 -1","50001 1 -1",StringComparison.Ordinal):StormLaneTests.ReadMap(id),
            _=>true,_=>StormLaneTests.Cleanup,StormLaneTests.StormText);
        var entry=new LocalDungeonExecutor(f.Store,new StormTowns(),catalog,new FoundationExecutor(),f.Store,f.Quests,true);
        f.Apply(await entry.ExecuteAsync(new LocalDungeonEnterCommand(100000003,true,0){Difficulty=4},f.Context,default));
        f.Apply(await entry.ExecuteAsync(new LocalDungeonLoadedCommand(),f.Context,default));
        var room=f.Run.Room!;Check.Equal(100000092U,room.MapId);
        var drops=new ConfirmationDrops();
        var combat=new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
            new FoundationExecutor(),true,drops,questItems:id=>id==LocalAmalgamation.Iolite
                ?new LocalItemTemplate(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new('B',64)):null);
        var hit=Report(402,ushort.MaxValue,0,(0x0111,f.Account.Selected!.Id,180,24,0));
        Check.True(LocalDungeonCombatRules.PlayerAssistedKill(hit,room.Monsters[0],f.Run.CharacterId));
        var accepted=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(hit,f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,accepted.Result);
        var rewards=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,402).Drops;
        Check.Equal(2,rewards.Length);Check.Equal(37U,rewards[0].Reward.Gold);
        Check.Equal(LocalAmalgamation.Iolite,rewards[1].Reward.Template!.TemplateId);Check.Equal(1U,rewards[1].Reward.StackCount);
        var revision=f.Assets.Revision;
        var replay=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(hit,f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);Check.Equal(revision,f.Assets.Revision);
        Check.True(rewards.Select(r=>r.ObjectKey).SequenceEqual(replay.Drops.Select(r=>r.ObjectKey)));
        Check.Equal(1,drops.Actors.Count);
    }
    internal static async Task StormLaneAttributedCleanup()
    {
        var f=await StormFixture("storm-attributed-cleanup");
        await StormExecute(f,new LocalDungeonEnterCommand(100000003,true,0){Difficulty=4});
        await StormExecute(f,new LocalDungeonLoadedCommand());await Kill(f,402);
        await StormExecute(f,new LocalDungeonMoveCommand(1,0));
        ushort player=f.Account.Selected!.Id;var report=StormAttributedDeath(404,player);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        await StormExecute(f,new LocalDungeonLoadedCommand());
        var mixed=StormMixedDeath(404,player);
        Check.True(LocalStormLaneRules.MatchesCleanup(mixed,player));
        foreach(int offset in new[]{31,33,35,43,45,47,49,57,96})
        {
            byte[] bad=mixed.CompleteBody.ToArray();bad[offset]^=1;
            if(offset is 35 or 49)bad[offset]=0;
            Check.True(!LocalStormLaneRules.MatchesCleanup(mixed with {CompleteBody=bad.ToImmutableArray()},player));
        }
        var selfOnly=report.CompleteBody.ToArray();
        mixed.CompleteBody.AsSpan(31,14).CopyTo(selfOnly.AsSpan(31));
        Check.True(!LocalStormLaneRules.MatchesCleanup(report with {CompleteBody=selfOnly.ToImmutableArray()},player));
        foreach(var invalid in new[]{Death(404,player),StormAttributedDeath(404,checked((ushort)(player+1))),
            report with {ReportedOwnerKey=ushort.MaxValue}})
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,invalid)).Outcome!).Result);
        foreach(int offset in new[]{31,33,35,43,82})
        {
            byte[] bad=report.CompleteBody.ToArray();bad[offset]=offset==82?(byte)1:(byte)0;
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report with {CompleteBody=bad.ToImmutableArray()})).Outcome!).Result);
        }
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        await Kill(f,403);var assets=f.Assets;var character=f.Account.Selected;
        Sql(f.Path,"CREATE TRIGGER abort_storm_attributed BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'attributed cleanup rollback'); END");
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        Check.True(!f.Run.DeadActors.Contains(404));Sql(f.Path,"DROP TRIGGER abort_storm_attributed");
        var removed=(LocalDungeonCombatOutcome)f.Apply(await new LocalDungeonCombatExecutor(f.Store,f.Quests,
            new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),new FoundationExecutor(),true)
            .ExecuteAsync(new LocalDungeonDrainCleanupCommand(f.Run.RunId,404),f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,removed.Result);Check.Equal(LocalStormLaneRules.AttributedCleanupVersion,removed.ProvenanceVersion);
        Check.Equal(0U,removed.ExperienceAward);Check.True(removed.Drops.IsEmpty);Check.True(!removed.QuestChanged);
        Check.Equal(assets.Gold,f.Assets.Gold);Check.True(f.Assets.Items.SequenceEqual(assets.Items));
        Check.Equal(character!.Gameplay.Progression.Experience,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.True(f.Run.ClearedRooms.Contains((1,0)));Check.True(!f.Run.DungeonCleared);Check.True(!f.Run.PendingBossCleanup.ContainsKey(404));
        Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,404).ScriptedRemoval);
        long revision=f.Account.Selected.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        Check.Equal(revision,f.Account.Selected.Revision);
        byte[] changed=report.CompleteBody.ToArray();changed[^1]=1;
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report with {CompleteBody=changed.ToImmutableArray()})).Outcome!).Result);
        string key=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,404);var receipt=f.Assets.Receipts[key];
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
        var corrupt=f.Assets with {Receipts=f.Assets.Receipts.SetItem(key,receipt with {Input=JsonSerializer.Serialize(input with
            {StormCleanup=input.StormCleanup! with {PlayerAttributed=false}})})};
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,corrupt,f.Run,f.Run.Room!,404));
        Check.Equal(LocalDungeonStatus.RoomStarted,(await StormExecute(f,new LocalDungeonMoveCommand(2,0))).Result);
        await StormExecute(f,new LocalDungeonLoadedCommand());
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        await Kill(f,405);Check.True(f.Run.DungeonCleared);
    }
    internal static async Task StormLaneTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        var f=await StormFixture("storm-tcp",owner.Id);
        await StormExecute(f,new LocalDungeonEnterCommand(100000003,true,0){Difficulty=4});await StormExecute(f,new LocalDungeonLoadedCommand());
        await Kill(f,402);await StormExecute(f,new LocalDungeonMoveCommand(1,0));await StormExecute(f,new LocalDungeonLoadedCommand());
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests));
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalDungeonExecutor(f.Store,new StormTowns(),StormLaneTests.Catalog(),new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),f.Store,f.Quests,true),true)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);ushort sequence=1;
            await LocalEntryTests.Send(client,117,Confirmation(404,f.Account.Selected!.Id).CompleteBody.ToArray(),sequence);
            Check.Bytes([1,0,148,1],(await LocalEntryTests.ReadExpected(client,0,115,sequence++)).Body);
            await LocalEntryTests.Send(client,120,[],sequence);await LocalEntryTests.ReadExpected(client,1,120,sequence++);
            Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>() is null);
            await LocalEntryTests.Send(client,39,StormMixedDeath(404,f.Account.Selected!.Id).CompleteBody.ToArray(),sequence);
            await LocalEntryTests.Send(client,120,[],++sequence);await LocalEntryTests.ReadExpected(client,1,120,sequence++);
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.PendingBossCleanup.ContainsKey(404));
            await LocalEntryTests.Send(client,39,Death(403,f.Account.Selected!.Id).CompleteBody.ToArray(),sequence);
            Check.Bytes([147,1,0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,sequence)).Body);
            await LocalEntryTests.ReadExpected(client,0,37,sequence);
            Check.Bytes([148,1,0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,sequence++)).Body);
            await LocalEntryTests.Send(client,120,[],sequence);await LocalEntryTests.ReadExpected(client,1,120,sequence++);
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((1,0)));
            var move=new byte[100];move[0]=2;await LocalEntryTests.Send(client,45,move,sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,45,sequence)).Body);
            var start=await LocalEntryTests.ReadExpected(client,0,29,sequence);Check.Equal((byte)2,start.Body[0]);
            await LocalEntryTests.ReadExpected(client,0,36,sequence++);
            await LocalEntryTests.Send(client,37,new byte[8],sequence);
            await LocalEntryTests.ReadExpected(client,1,37,sequence);await LocalEntryTests.ReadExpected(client,0,37,sequence);
            foreach(ushort opcode in new ushort[]{30,120,36,3})await LocalEntryTests.ReadExpected(client,0,opcode,sequence);sequence++;
            await LocalEntryTests.Send(client,39,Death(405,f.Account.Selected.Id).CompleteBody.ToArray(),sequence);
            await LocalEntryTests.ReadExpected(client,0,38,sequence);await LocalEntryTests.ReadExpected(client,0,37,sequence++);
            await LocalEntryTests.Send(client,117,Confirmation(405,f.Account.Selected.Id).CompleteBody.ToArray(),sequence);
            Check.Bytes([1,1,149,1],(await LocalEntryTests.ReadExpected(client,0,115,sequence)).Body);
            await LocalEntryTests.ReadExpected(client,0,31,sequence++);
            Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>()!.Current(owner.Snapshot.Get<LocalAccountSnapshot>()!,owner.Snapshot.Get<LocalDungeonState>()!));
            Check.Equal((ushort)148,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        }
        catch(Exception error)
        {throw new InvalidDataException(string.Join('\n',sink.Traces.Where(t=>t.Outcome is not ("Received" or "Sending" or "Sent" or "SendEnqueued")).Select(t=>t.Outcome+": "+t.Detail)),error);}
        finally{client.Dispose();await server.StopAsync();await server.DisposeAsync();}
    }
}
