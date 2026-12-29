using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class BurningFatigueTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("BurningFatigue EV115 open ack state duplicate invalid and reconnect persistence",Run);
        yield return("BurningFatigue EV115 C16 C45 C39 C46 and C72 on reset or free fatigue",LocalDungeonSettlementTests.BurningRoundTrip);
        yield return("PC room EXP and fatigue are independent of EV115 and preserve usage on a tier change",PcRoom);
    }
    private static Task PcRoom()
    {
        const string tierA="""{"PcRoomTier":2,"PcRoomFatigueBonus":50}""";
        var now=DateTimeOffset.UtcNow;
        var premium=LocalAccountPremium.Empty;
        try
        {
            LocalPcRoomRules.Load(tierA);
            var active=LocalPremiumRules.DiamondFatigue(LocalProgressionRules.RefreshFatigue(LocalProgressionState.Empty,now),premium,now);
            Check.Equal((ushort)206,active.FatigueLimit);
            Check.Equal(120u,LocalPremiumRules.DungeonExperience(premium,100,now));
            var both=premium with {BlackDiamondExpiresAt=now.ToUnixTimeSeconds()+500,GrowthExpiresAt=now.ToUnixTimeSeconds()+500};
            var combined=LocalPremiumRules.DiamondFatigue(active,both,now);
            Check.Equal((ushort)238,combined.FatigueLimit);
            Check.Equal(combined,LocalPremiumRules.DiamondFatigue(combined,both,now));
            Check.Equal(145u,LocalPremiumRules.DungeonExperience(both,100,now));
            LocalPcRoomRules.Load("""{"PcRoomTier":3,"PcRoomFatigueBonus":50}""");
            Check.Equal(110u,LocalPremiumRules.DungeonExperience(premium,100,now));
            LocalPcRoomRules.Load(null);
            var diamond=LocalPremiumRules.DiamondFatigue(combined with {Fatigue=234},both,now);
            Check.Equal((ushort)188,diamond.FatigueLimit);
            Check.Equal((ushort)184,diamond.Fatigue);
            Check.Equal(diamond,LocalPremiumRules.DiamondFatigue(diamond with {FatigueLimit=177,Fatigue=173},both,now));
            var expired=LocalPremiumRules.DiamondFatigue(diamond with {Fatigue=5},both,now.AddSeconds(500));
            Check.Equal((ushort)156,expired.FatigueLimit);
            Check.Equal((ushort)0,expired.Fatigue);
            Check.Equal((ushort)27,expired.FatigueUsedAboveLimit);
            Check.Equal((ushort)5,LocalPremiumRules.DiamondFatigue(expired,both with {BlackDiamondExpiresAt=now.ToUnixTimeSeconds()+1000},now.AddSeconds(500)).Fatigue);
            var lowered=LocalPremiumRules.DiamondFatigue(active with {Fatigue=5},premium,now);
            Check.Equal((ushort)0,lowered.Fatigue);
            Check.Equal((ushort)45,lowered.FatigueUsedAboveLimit);
            Check.Equal(100u,LocalPremiumRules.DungeonExperience(premium,100,now));
            LocalPcRoomRules.Load(tierA);
            Check.Equal((ushort)5,LocalPremiumRules.DiamondFatigue(lowered,premium,now).Fatigue);
            var tomorrow=LocalProgressionRules.RefreshFatigue(lowered,now.AddDays(1));
            Check.Equal((ushort)206,LocalPremiumRules.DiamondFatigue(tomorrow,premium,now).Fatigue);
        }
        finally{LocalPcRoomRules.Load(null);}
        return Task.CompletedTask;
    }
    private sealed class CharacterTemplates : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)
        {
            var stats=ImmutableDictionary.CreateBuilder<string,long>();
            foreach(string key in new[]{"strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"})stats[key]=0;
            stats["hp_max"]=200;stats["mp_max"]=90;return new(job,new(stats.ToImmutable()),new string('A',64));
        }
    }
    private static readonly byte[] CapturedOpen=Convert.FromHexString("0100000000000000");
    private static readonly byte[] EnabledState=Convert.FromHexString("00000100000000000000000000000000");
    private static readonly byte[] OffState=new byte[16];

    // The native bootstrap also asks the support-guide and adventure owners for
    // their login projections. This fixture only needs those unrelated commands
    // to be acknowledged; the producers fall back to their documented defaults.
    private sealed class PushStub(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is LocalSupportCommand or LocalAdventureCommand
                ?ValueTask.FromResult(new CommandEffect("BurningFatigueTestPushStub"))
                :inner.ExecuteAsync(command,context,token);
    }
    private static GameSession Create(SqliteStateStore store)=>
        new(8,new LocalBurningFatigueExecutor(store,new LocalAssetsExecutor(store,
            new PushStub(new LocalEntryExecutor(store,new CharacterTemplates())))));
    private static async Task Enter(GameSession session,bool create,string name)
    {
        await session.SubmitAsync(new LocalLoginCommand());
        await session.SubmitAsync(new LocalListCommand());
        if(create)await session.SubmitAsync(new LocalCreateCommand(0,name));
        var selected=await session.SubmitAsync(new LocalSelectCommand(0));
        Check.True(selected.Status=="Selected",selected.Status);
        await session.SubmitAsync(new LocalTownSyncCommand());
        await session.SubmitAsync(new LocalTownSyncCommand());
        var read=await session.SubmitAsync(new LocalAssetsReadCommand());
        Check.Equal("Projected",read.Status);
        Check.Equal(LocalEntryPhase.TownReady,session.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
    }
    private static WirePacket Request(ushort opcode,byte[] body,ushort seq)=>
        PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,seq,body),
            TransportKind.Game,PacketDirection.ClientToServer);
    private static RouteContext Collector(GameSession session,List<WirePacket> frames)=>
        new(session,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);

    private static async Task Run()
    {
        Check.Bytes(CapturedOpen,LocalBurningFatigueModule.Acknowledge());
        Check.Bytes(EnabledState,LocalBurningFatigueModule.State(true));
        Check.Bytes(OffState,LocalBurningFatigueModule.State(false));
        Check.True(LocalBurningFatigueRules.IsOpenRequest(CapturedOpen));
        Check.True(!LocalBurningFatigueRules.IsOpenRequest(new byte[8]));
        Check.True(!LocalBurningFatigueRules.IsOpenRequest(new byte[7]));

        string path=Path.Combine(Program.Work,"burning-fatigue-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        bool previous=NativeGameCodec.Enabled;
        long committedRevision;int receiptCount;
        try
        {
            NativeGameCodec.Enabled=true;
            await using(var session=Create(store))
            {
                await Enter(session,true,"燃烧验收");
                using var module=new LocalEntryModule(store,[],()=>10019);
                var handlers=LocalFestivalModule.Routes(NativeFinishedModule.Routes(module.Routes().Where(r=>r.Key.Opcode==143)))
                    .ToDictionary(r=>r.Key.Opcode,r=>r.Value);
                var frames=new List<WirePacket>();
                var context=Collector(session,frames);
                ushort seq=0;

                // The first town bootstrap projects the persisted off state at the
                // captured position: right after N1863.
                await handlers[143].HandleAsync(Request(143,[0,31,0,0,0,1],++seq),context,default);
                int after1863=frames.FindIndex(p=>p.Opcode==1863);
                Check.True(after1863>=0);
                Check.Equal((ushort)476,frames[after1863+1].Opcode);
                Check.Equal((byte)0,frames[after1863+1].Class);
                Check.Equal(seq,frames[after1863+1].Sequence);
                Check.Bytes(OffState,frames[after1863+1].Body);
                Check.True(!LocalBurningFatigueRules.IsEnabled(session.Snapshot.Get<LocalAssetsSnapshot>()));

                // The GM switch permits new requests but cannot grant a character receipt.
                LocalFestivalCalendar.Load("""{"ActivityOverrides":[{"EventId":115,"Mode":"off"}]}""");
                frames.Clear();
                Check.Equal("LocalFestivalClosed",(await handlers[554].HandleAsync(Request(554,CapturedOpen,++seq),context,default)).Outcome);
                Check.True(!LocalBurningFatigueRules.IsEnabled(session.Snapshot.Get<LocalAssetsSnapshot>()));
                LocalFestivalCalendar.Load("""{"ActivityOverrides":[{"EventId":115,"Mode":"on"}]}""");
                Check.True(LocalFestivalCalendar.Active(115));
                // Malformed and unsupported bodies must not open the toggle or
                // produce the success ACK/state pair.
                foreach(byte[] invalid in new[]{new byte[7],new byte[]{1,0,0,0,0,0,0,0,0},new byte[]{2,0,0,0,0,0,0,0},[]})
                {
                    frames.Clear();
                    var rejected=await handlers[554].HandleAsync(Request(554,invalid,++seq),context,default);
                    Check.Equal("LocalBurningFatigueInvalid",rejected.Outcome);
                    Check.Equal(0,frames.Count);
                    Check.True(!LocalBurningFatigueRules.IsEnabled(session.Snapshot.Get<LocalAssetsSnapshot>()));
                }

                // Captured C1/554 01 00.. -> S1/554 same bytes -> S0/476 byte2=01.
                frames.Clear();
                var changed=await handlers[554].HandleAsync(Request(554,CapturedOpen,++seq),context,default);
                Check.Equal("LocalBurningFatigueChanged",changed.Outcome);
                Check.Equal(2,frames.Count);
                Check.Equal((byte)1,frames[0].Class);Check.Equal((ushort)554,frames[0].Opcode);
                Check.Equal(seq,frames[0].Sequence);Check.Bytes(CapturedOpen,frames[0].Body);
                Check.Equal((byte)0,frames[1].Class);Check.Equal((ushort)476,frames[1].Opcode);
                Check.Equal(seq,frames[1].Sequence);Check.Bytes(EnabledState,frames[1].Body);

                var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
                Check.True(assets.Current(account));
                Check.True(LocalBurningFatigueRules.IsEnabled(assets));
                var receipt=assets.Receipts[LocalBurningFatigueRules.ReceiptKey];
                Check.Equal(LocalBurningFatigueRules.ReceiptInput,receipt.Input);
                Check.Equal(LocalBurningFatigueRules.ReceiptResult,receipt.Result);
                committedRevision=account.Selected!.Revision;
                receiptCount=assets.Receipts.Count;

                // A new sequence repeating the enable request is an idempotent
                // replay: same ACK and state, no new receipt or revision.
                frames.Clear();
                var replay=await handlers[554].HandleAsync(Request(554,CapturedOpen,++seq),context,default);
                Check.Equal("LocalBurningFatigueReplay",replay.Outcome);
                Check.Equal(2,frames.Count);
                Check.Bytes(CapturedOpen,frames[0].Body);Check.Bytes(EnabledState,frames[1].Body);
                Check.Equal(committedRevision,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
                Check.Equal(receiptCount,session.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.Count);

                foreach(byte[] invalid in new[]{new byte[7],new byte[]{1,0,0,0,0,0,0,0,0},new byte[]{0,0,0,0,0,0,0,1},[]})
                {
                    frames.Clear();
                    var rejected=await handlers[554].HandleAsync(Request(554,invalid,++seq),context,default);
                    Check.Equal("LocalBurningFatigueInvalid",rejected.Outcome);
                    Check.Equal(0,frames.Count);
                    Check.True(LocalBurningFatigueRules.IsEnabled(session.Snapshot.Get<LocalAssetsSnapshot>()));
                    Check.Equal(committedRevision,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
                }

                var persisted=await store.ReadAssetsAsync(account,default);
                Check.True(LocalBurningFatigueRules.IsEnabled(persisted));
                Check.Equal(receiptCount,persisted.Receipts.Count);
                var character=account.Selected!;
                var def=new LocalDungeonDefinition(123,1,0,0,0,new(0,0,123,[]));
                Check.True(LocalBurningFatigueRules.Active(character,persisted,def));
                foreach(uint dungeon in Enumerable.Range(100000531,9).Select(id=>(uint)id))
                    Check.True(!LocalBurningFatigueRules.Active(character,persisted,def with {Id=dungeon}));
                Check.True(!LocalBurningFatigueRules.Active(character with {Town=40,Area=8},persisted,def));
                Check.True(!LocalBurningFatigueRules.Active(character,persisted,def with {RoomFatigueCost=0,EntryFatigueCost=0}));
                var run=LocalDungeonState.Empty with {BurningFatigue=true};
                var now=DateTimeOffset.UtcNow;
                var paid=LocalProgressionRules.ChargeFatigue(LocalProgressionState.Empty,now,true,cost:LocalBurningFatigueRules.Cost(run,8));
                Check.Equal((ushort)140,paid.Fatigue);
                Check.Equal((ushort)138,LocalProgressionRules.ChargeFatigue(paid,now,false,cost:LocalBurningFatigueRules.Cost(run,1)).Fatigue);
                Check.Equal(0u,LocalBurningFatigueRules.Experience(run,0));
                Check.Equal(uint.MaxValue,LocalBurningFatigueRules.Experience(run,uint.MaxValue));
                Check.Equal(100u,LocalDungeonClearExperienceRules.Award([LocalBurningFatigueRules.Experience(run,100),0,0,0],
                    new(new string('A',64),0.5m),0));
                LocalFestivalCalendar.Load("""{"ActivityOverrides":[{"EventId":115,"Mode":"off"}]}""");
                Check.True(!LocalBurningFatigueRules.Active(character,persisted,def));
                LocalFestivalCalendar.Load("""{"ActivityOverrides":[{"EventId":115,"Mode":"on"}]}""");
            }

            // Reopen the same SQLite file in a brand new store and session. The
            // receipt survives and the next native bootstrap projects N476 on.
            var reopened=new SqliteStateStore(path);await reopened.InitializeLocalEntryAsync(default);
            await using(var restored=Create(reopened))
            {
                await Enter(restored,false,"");
                var account=restored.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets=restored.Snapshot.Get<LocalAssetsSnapshot>()!;
                Check.True(assets.Current(account));
                Check.True(LocalBurningFatigueRules.IsEnabled(assets));
                Check.True(assets.Receipts.ContainsKey(LocalBurningFatigueRules.ReceiptKey));
                Check.Equal(receiptCount,assets.Receipts.Count);
                Check.True(account.Selected!.Revision>=committedRevision);
                using var module=new LocalEntryModule(reopened,[],()=>10019);
                var handlers=NativeFinishedModule.Routes(module.Routes().Where(r=>r.Key.Opcode==143))
                    .ToDictionary(r=>r.Key.Opcode,r=>r.Value);
                var frames=new List<WirePacket>();
                var context=Collector(restored,frames);
                ushort seq=1;
                await handlers[143].HandleAsync(Request(143,[0,31,0,0,0,1],seq),context,default);
                int after1863=frames.FindIndex(p=>p.Opcode==1863);
                Check.True(after1863>=0);
                Check.Equal((ushort)476,frames[after1863+1].Opcode);
                Check.Bytes(EnabledState,frames[after1863+1].Body);
                foreach(var (body,status,enabled) in new[]{(new byte[8],"Changed",false),(new byte[8],"Replay",false),(CapturedOpen,"Changed",true)})
                {
                    frames.Clear();
                    var result=await handlers[554].HandleAsync(Request(554,body,++seq),context,default);
                    Check.Equal("LocalBurningFatigue"+status,result.Outcome);
                    Check.Equal(2,frames.Count);
                    Check.Bytes(CapturedOpen,frames[0].Body);
                    Check.Bytes(enabled?EnabledState:OffState,frames[1].Body);
                    var saved=await reopened.ReadAssetsAsync(restored.Snapshot.Get<LocalAccountSnapshot>()!,default);
                    Check.Equal(enabled,LocalBurningFatigueRules.IsEnabled(saved));
                }
            }
        }
        finally{LocalFestivalCalendar.Load(null);NativeGameCodec.Enabled=previous;}
    }
}

// Reuse the settlement fixture so entry, scene movement, death receipts,
// result and exit all run through the SQLite owners used in the game.
internal static partial class LocalDungeonSettlementTests
{
    internal static async Task BurningRoundTrip()
    {
        var prior=LocalPlayPolicy.Current;
        try
        {
            foreach(bool free in new[]{false,true})
            {
                LocalPlayPolicy.Current=LocalPlayPolicy.Original;
                var f=await Seed("burning-retry");
                var owner=f.Account.Selected!;
                var now=DateTimeOffset.UtcNow;
                var progress=LocalProgressionRules.RefreshFatigue(owner.Gameplay.Progression,now) with {Fatigue=4};
                var initial=owner with {Gameplay=owner.Gameplay with {Progression=progress}};
                using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,initial,f.Assets,default))
                {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
                var start=new LocalDungeonRoom(0,0,901,[new(11,1,0)]);
                var boss=new LocalDungeonRoom(1,0,902,[new(12,1,3)]);
                var def=f.Run.Definition! with {Start=start,BossX=1,Rooms=[start,boss]};
                f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,owner.Id,LocalDungeonPhase.Selecting,2,[def.Id]);
                var toggle=new LocalBurningFatigueExecutor(f.Store,new FoundationExecutor());
                var effect=f.Apply(await toggle.ExecuteAsync(new LocalBurningFatigueCommand([1,0,0,0,0,0,0,0]),f.Context,default));
                Check.True(effect.Outcome is LocalBurningFatigueOutcome {Enabled:true});
                var executor=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(def),new FoundationExecutor(),f.Store,f.Quests,true);
                async Task Step(SessionCommand command,LocalDungeonStatus status)
                {
                    var outcome=(LocalDungeonOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
                    Check.True(outcome.Result==status,outcome.Reason??outcome.Status);
                }
                var enter=new LocalDungeonEnterCommand(def.Id,true,0);
                await Step(enter,LocalDungeonStatus.EntryStarted);
                await Step(enter,LocalDungeonStatus.EntryReplay);
                Check.True(f.Run.BurningFatigue);
                Check.Equal((ushort)2,f.Account.Selected!.Gameplay.Progression.Fatigue);
                await Step(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
                await Kill(f,402);
                Check.Equal(40UL,f.Account.Selected!.Gameplay.Progression.Experience);
                Check.True((await Combat(f,Death(402,owner.Id))).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Replay});
                var move=new LocalDungeonMoveCommand(1,0);
                await Step(move,LocalDungeonStatus.RoomStarted);
                await Step(move,LocalDungeonStatus.RoomReplay);
                Check.Equal((ushort)0,f.Account.Selected!.Gameplay.Progression.Fatigue);
                await Step(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
                await Kill(f,403);
                Check.Equal(200UL,f.Account.Selected!.Gameplay.Progression.Experience);
                Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss(owner:owner.Id))).Result);
                var play=await ClearPlay(f,ClearExecutor(f,rate:0.5m));
                Check.True(play.Receipt is {ClearExperienceAward:100},play.Reason??play.Status);
                Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await ClearPlay(f)).Result);
                Check.Equal(300UL,f.Account.Selected!.Gameplay.Progression.Experience);
                var retry=new LocalDungeonSettlementExitCommand(1,0,[1,0,1]);
                var clock=new ActivityFixture.Clock {Now=now};
                Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,retry,timeProvider:clock)).Result);
                if(free)LocalPlayPolicy.Current=prior with {Fatigue=0};
                else clock.Now=now.AddDays(1);
                var exit=await Execute(f,retry,timeProvider:clock);
                Check.True(exit.Result==LocalDungeonSettlementStatus.Exited,exit.Reason??exit.Status);
                Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await Execute(f,retry,timeProvider:clock)).Result);
                Check.Equal(300UL,f.Account.Selected!.Gameplay.Progression.Experience);
                Check.True(LocalBurningFatigueRules.IsEnabled(f.Assets));
            }
        }
        finally{LocalPlayPolicy.Current=prior;}
    }
}
