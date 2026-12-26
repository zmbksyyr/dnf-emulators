using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;
namespace Serve100.Tests;

internal static class TutorialTests
{
    private sealed class Catalog:ILocalTutorialCatalog,ILocalDungeonCatalog
    {
        public LocalTutorialDefinition Definition=new(0,new(777,1,0,0,0,new(0,0,778,[]))
            {Rooms=[new(0,0,778,[])],ResourceHash=new('A',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,DisableClearReward=true,EntryFatigueCost=4,RoomFatigueCost=0},new(38,0,1677,222,5),new('B',64));
        public LocalTutorialDefinition? Get(byte job)=>job==0?Definition:null;
        public ImmutableArray<uint> Available(int gate,byte level)=>[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>null;
        public ImmutableArray<uint> AvailableForCharacter(int gate,LocalCharacter c)=>gate==LocalTutorialRules.Gate&&LocalTutorialRules.Match(c,this) is {} d?[d.Dungeon.Id]:[];
        public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter c,uint hint,ImmutableArray<ushort> eligible)
            =>gate==LocalTutorialRules.Gate&&LocalTutorialRules.Match(c,this) is {} d&&d.Dungeon.Id==id?d.Dungeon:null;
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==38&&area<2&&x<3000&&y<1000;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public LocalTownPoint? RoomEntry(ushort town,byte level)=>new(38,1,450,234,5);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Tutorial native select independent flag count key vectors retain legacy layout",Vectors);
        yield return("Tutorial new creation pending admission entry replay rollback completion and cold restoration",Lifecycle);
        yield return("Tutorial native direct skip after C120 completes town synchronization without movement",()=>NativeSkip(false));
        yield return("Tutorial native direct skip before C120 flushes the first scene before the next request",()=>NativeSkip(true));
        yield return("Tutorial native C42 restores town before movement and unlocks interactions on stage31 and C120",()=>NativeTownRecovery(false));
        yield return("Tutorial native terminal Type0 kill opens one cardless result and C42 completes the return",()=>NativeTerminalClear(false));
        yield return("Tutorial native 7118 movie5210 destroys only the terminal actor and accepts C46 C42",()=>NativeTerminalClear(true));
        yield return("Tutorial native C35 before stage31 confirms the same return without a second scene",()=>NativeTownRecovery(true));
        yield return("Tutorial real TCP first143 and120 automatically enter without client15 or16 and duplicates preserve fatigue assets and completion",async()=>{await Tcp(143);await Tcp(120);});
        yield return("Tutorial uncertain COMMIT before and after retires owner and restores saved progress",UnknownCommit);
        yield return("Tutorial terminal clear without type3 boss automatically returns town after durable completion and retries rollback",()=>Tcp(143,true));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF sixteen tutorial job definitions maps return points and isolated new character templates",Actual);}
    private static Task Vectors()
    {
        var c=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"Opening",0,1,1,0,c.Stats,38,1,450,234,5,3,c.SourceHash);
        var view=LocalEntryModule.View(character);
        var legacy=LocalEntryPackets.Select(view);Check.Equal(234,legacy.Length);
        var done=LocalEntryPackets.Select(view,nativeOpening:true);Check.Equal(218,done.Length);
        Check.Bytes(Convert.FromHexString("0000011F0000000000000000"),done[206..]);
        var pending=LocalEntryPackets.Select(view with {TutorialDone=false},nativeOpening:true);Check.Equal(217,pending.Length);
        Check.Bytes(new byte[11],pending[206..]);Check.Bytes(legacy[..206],done[..206]);
        Check.True(LocalEntryPackets.ReadBootstrapRequest(Convert.FromHexString("001F00000001")).CompletesOpening);
        Check.True(!LocalEntryPackets.ReadBootstrapRequest(Convert.FromHexString("002400000001")).CompletesOpening);
        var weapon=new LocalBagItemView(12,1001,1,10,new byte[119],Equipment:true);
        var coat=weapon with {Slot=14,TemplateId=1002};
        Check.Bytes([3,2,0,..LocalAssetsPackets.OrdinaryWornUpdate(12,weapon)[3..],..LocalAssetsPackets.OrdinaryWornUpdate(14,coat)[3..]],
            LocalAssetsPackets.EquippedItems([coat,weapon]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.EquippedItems([weapon,weapon]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.EquippedItems([weapon with {Slot=0}]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.EquippedItems([weapon with {Equipment=false}]));
        return Task.CompletedTask;
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"TutorialBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is ObserveFrameCommand {Name:"TutorialBoot"}
        ?ValueTask.FromResult(new CommandEffect("TutorialBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);}
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create(bool pending=true,bool combat=false,bool empire=false)
    {
        var catalog=new Catalog();var d=catalog.Definition;
        if(combat)
        {
            var start=new LocalDungeonRoom(0,0,778,[new(101,1,0)]);var last=new LocalDungeonRoom(1,0,779,[new(102,1,0)]);
            catalog.Definition=d=d with {Dungeon=d.Dungeon with {Id=empire?7118u:777u,Start=start,Rooms=[start,last],BossX=1,DisableDrops=true}};
        }
        var file=Path.Combine(Program.Work,"tutorial-"+Guid.NewGuid().ToString("N")+".db");var store=new SqliteStateStore(file);
        await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)
            {Tutorial=pending?new(d.Dungeon.Id,d.Hash,d.ReturnPoint):null}};
        using(var write=await store.PrepareCreateAsync(account,"Opening",template,1,default)){write.Commit();account=write.Proposed;}
        Check.Equal(pending?(ushort)0:(ushort)1,account.Characters.Single().Area);
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        return(new(){Store=store,File=file,Account=account,Assets=await store.ReadAssetsAsync(account,default)},catalog);
    }
    private static ICommandExecutor Executor(QuestCinematicTests.Fixture f,Catalog catalog,ILocalAssetsStore? store=null)=>
        new LocalTutorialExecutor(f.Store,store??f.Store,catalog,new Towns(),new LocalAssetsExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),
                new LocalDungeonExecutor(f.Store,new Towns(),catalog,new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates(),new Towns()),f.Store),true)));
    private sealed class Experience:ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;}
    private static async Task Lifecycle()
    {
        var(f,c)=await Create();var pending=f.Account.Selected!.Gameplay.Tutorial;string facts=f.Facts();
        var forged=f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with {Tutorial=pending! with {Completed=true}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,forged,f.Assets,default);});
        var plan=LocalTutorialRules.Complete(f.Account,f.Assets,c);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareTutorialCompletionAsync(f.Account,f.Assets,plan with {Assets=f.Assets with {Cera=1}},default);});
        using(var write=await f.Store.PrepareTutorialCompletionAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(facts,f.Facts());
        f.Sql("CREATE TRIGGER tutorial_failure BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'tutorial failure'); END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareTutorialCompletionAsync(f.Account,f.Assets,plan,default);});}
        finally{f.Sql("DROP TRIGGER tutorial_failure");}
        Check.Equal(facts,f.Facts());
        var old=c.Definition;c.Definition=old with {Hash=new('C',64)};
        Check.Throws<InvalidDataException>(()=>LocalTutorialRules.Complete(f.Account,f.Assets,c));c.Definition=old;
        await using var owner=new GameSession(8,new Bootstrap(f,Executor(f,c)));
        await f.Reconnect(owner.Id);
        // Exercise admission before the normal second town synchronization.
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default)){write.Commit();f.Account=write.Proposed;}
        await owner.SubmitAsync(new ObserveFrameCommand("TutorialBoot"));
        var selected=(LocalEntryOutcome)(await owner.SubmitAsync(new LocalSelectCommand(0))).Outcome!;
        Check.Equal(LocalEntryStatus.Selected,selected.Status);Check.Equal((ushort)0,selected.State.Selected!.Area);
        Check.True(LocalTutorialRules.Pending(selected.State.Selected));
        var denied=(LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(778))).Outcome!;
        Check.Equal(LocalDungeonStatus.Rejected,denied.Result);Check.Equal(LocalEntryPhase.Selected,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        var admission=(LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(777))).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,admission.Result);Check.Equal(LocalEntryPhase.TownReady,admission.Account.Phase);
        foreach(var invalid in new[]{new LocalTutorialAutoEntryCommand(admission.Account.Epoch+1,admission.Account.Selected!.Id,c.Definition.Hash),
            new(admission.Account.Epoch,ushort.MaxValue,c.Definition.Hash),new(admission.Account.Epoch,admission.Account.Selected!.Id,new('F',64))})
            Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)(await owner.SubmitAsync(invalid)).Outcome!).Result);
        var automatic=new LocalTutorialAutoEntryCommand(admission.Account.Epoch,admission.Account.Selected!.Id,c.Definition.Hash);
        f.Sql("CREATE TRIGGER tutorial_entry_failure BEFORE UPDATE ON local_entry_characters WHEN NEW.gameplay_json<>OLD.gameplay_json BEGIN SELECT RAISE(ABORT,'tutorial entry failure'); END");
        try{Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)(await owner.SubmitAsync(automatic)).Outcome!).Result);}
        finally{f.Sql("DROP TRIGGER tutorial_entry_failure");}
        Check.Equal((ushort)156,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        var enter=new LocalDungeonEnterCommand(777,true,0);var started=(LocalDungeonOutcome)(await owner.SubmitAsync(automatic)).Outcome!;
        Check.Equal(LocalDungeonStatus.EntryStarted,started.Result);Check.Equal((ushort)152,started.Account.Selected!.Gameplay.Progression.Fatigue);
        long revision=started.Account.Selected.Revision;
        Check.Equal(LocalDungeonStatus.EntryReplay,((LocalDungeonOutcome)(await owner.SubmitAsync(enter)).Outcome!).Result);
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        var result=(LocalTutorialOutcome)(await owner.SubmitAsync(new LocalTutorialCompleteCommand())).Outcome!;
        Check.True(result.Completed);Check.True(result.Account.Selected!.Gameplay.Tutorial!.Completed);Check.Equal(c.Definition.ReturnPoint,LocalTownRules.Point(result.Account.Selected));
        Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(owner.Snapshot.Get<LocalTownRecovery>()?.Current(result.Account)!=true);
        Check.Equal(f.Assets.Cera,result.Assets!.Cera);Check.Equal(f.Assets.Gold,result.Assets.Gold);Check.Equal(f.Assets.Coin,result.Assets.Coin);Check.Equal(f.Assets.Items.Length,result.Assets.Items.Length);
        f.Account=result.Account;f.Assets=result.Assets;await f.Reconnect(Guid.NewGuid());Check.True(f.Account.Selected!.Gameplay.Tutorial!.Completed);
        Check.Throws<InvalidDataException>(()=>LocalTutorialRules.Complete(f.Account,f.Assets,c));
        var(legacy,_)=await Create(false);Check.True(legacy.Account.Selected!.Gameplay.Tutorial is null);
        await legacy.Reconnect(Guid.NewGuid());Check.True(legacy.Account.Selected!.Gameplay.Tutorial is null);
    }
    private static async Task NativeSkip(bool stageFirst)
    {
        var(f,c)=await Create();
        var executor=new LocalSupportExecutor(f.Store,f.Store,new CommerceIntegrationTests.Items(),
            new LocalAdventureExecutor(f.Store,null,new LocalRevivalExecutor(f.Store,Executor(f,c))));
        await using var owner=new GameSession(8,new Bootstrap(f,executor));
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await f.Reconnect(owner.Id);
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {write.Commit();f.Account=write.Proposed;}
        await owner.SubmitAsync(new ObserveFrameCommand("TutorialBoot"));
        Check.Equal("Selected",(await owner.SubmitAsync(new LocalSelectCommand(0))).Status);
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){NativePartyNotices=true};
        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            using var entry=new LocalEntryModule(f.Store,[],()=>0);
            var routes=new RouteRegistry(NativeFinishedModule.Routes(LocalTutorialModule.Routes(
                LocalRevivalModule.Routes(entry.Routes(),new LocalGameplayRulesTests.QuestCatalog()))));
            async Task<string> Sync(bool stage,ushort sequence)
            {
                ushort op=stage?(ushort)143:(ushort)120;
                var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,op,sequence,false,stage?[0,31,0,0,0,1]:[],[]);
                Check.True(routes.TryGet(packet.Key,out var handler));
                var result=await handler.HandleAsync(packet,context,deadline.Token);
                Check.Equal(1,frames.Count(p=>p.Sequence==sequence&&p.Class==1&&p.Opcode==op));
                return result.Outcome;
            }
            Check.Equal("LocalEntryTownLoading",await Sync(stageFirst,1));
            Check.Equal(stageFirst?(byte)1:(byte)0,frames.Single(p=>p.Opcode==2&&p.Body[0]==1).Body[24]);
            if(stageFirst)Check.True(frames.FindIndex(p=>p.Opcode==124)<frames.FindIndex(p=>p.Opcode==24));
            Check.Equal(1,frames.Count(p=>p is {Class:0,Opcode:24}));
            Check.Equal(1,frames.Count(p=>p is {Class:0,Opcode:120}));
            Check.Equal("LocalEntryTownReady",await Sync(!stageFirst,2));
            Check.Equal((byte)1,frames.Last(p=>p.Opcode==2&&p.Body[0]==1).Body[24]);
            Check.Equal(1,frames.Count(p=>p is {Class:0,Opcode:24}));
            Check.True(frames.All(p=>p.Opcode!=42));
            var current=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(c.Definition.ReturnPoint,LocalTownRules.Point(current.Selected!));
            Check.Equal("LocalEntryAlreadyTownReady",await Sync(true,3));
            Check.Equal(current.Selected!.Revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            await TutorialInteractionChecks.Verify(owner,context,frames,f.Store);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static async Task NativeTerminalClear(bool empire)
    {
        var(f,c)=await Create(combat:true,empire:empire);
        var dungeon=c.Definition.Dungeon;
        var last=empire?dungeon.Rooms[1] with {MapId=91210,Monsters=[new(107000122,1,0,false),new(107000122,1,0,false),
            new(107000122,1,0,false),new(107000122,1,0,false),new(107000125,1,3),new(107000123,1,0,false)]}
            :dungeon.Rooms[1] with {Monsters=[new(102,1,0),new(103,1,0)]};
        c.Definition=c.Definition with {Dungeon=dungeon with {Rooms=[dungeon.Start,last]}};
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalRevivalExecutor(f.Store,Executor(f,c))));
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token=deadline.Token;
        await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("TutorialBoot"),token);
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){NativePartyNotices=true};
        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            using var entry=new LocalEntryModule(f.Store,[],()=>0);
            var quests=new LocalGameplayRulesTests.QuestCatalog();
            var combat=LocalDungeonCombatModule.Routes(LocalAssetsModule.Routes(entry.Routes()),quests);
            var routes=new RouteRegistry(NativeFinishedModule.Routes(LocalTutorialModule.Routes(
                LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(combat),quests))));
            ushort sequence=0;
            async Task Dispatch(ushort op,byte[] body)
            {
                frames.Clear();
                var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,op,++sequence,false,body,[]);
                Check.True(routes.TryGet(packet.Key,out var handler));
                await handler.HandleAsync(packet,context,token);
            }
            async Task Kill(ushort actor,bool movie=false)
            {
                var body=new byte[74];
                BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),movie?ushort.MaxValue:f.Account.Selected!.Id);
                if(movie)body[68]=7;
                await Dispatch(39,body);
                Check.True(frames[0] is {Class:1,Opcode:39});
                Check.Bytes([1,0,0,0,0,0,0,0],frames[0].Body);
            }
            await Dispatch(15,BitConverter.GetBytes(dungeon.Id));
            await Dispatch(16,[..BitConverter.GetBytes(dungeon.Id),..new byte[17]]);
            await Dispatch(37,new byte[16]);
            await Kill(402);
            Check.True(frames.All(p=>p.Opcode is not (115 or 31)));
            await Dispatch(45,[1,..new byte[99]]);
            await Dispatch(37,new byte[16]);
            if(!empire)await Kill(404);
            Check.True(frames.All(p=>p.Opcode is not (115 or 31)));
            var play=new byte[52];play[10]=23;
            await Dispatch(46,play);
            Check.Equal(0,frames.Count);
            ushort terminal=empire?(ushort)407:(ushort)403;
            await Kill(terminal,empire);
            Check.True(frames.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,39),(0,38),(0,115),(0,31)}));
            Check.Bytes([1,1,(byte)(terminal&255),1],frames[2].Body);
            Check.Bytes([0],frames[3].Body);
            await Kill(terminal,empire);
            Check.True(frames.All(p=>p.Opcode is not (115 or 31)));
            Check.Equal(empire?2:3,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.Count);
            await Dispatch(46,play);
            Check.True(frames.All(p=>p.Class==0)&&frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{34,37,35,36}));
            Check.Bytes(LocalDungeonSettlementPackets.ClearResultWithoutCards(),frames[2].Body);
            await Dispatch(46,play);
            Check.Equal(0,frames.Count);
            Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Tutorial is {Completed:false});
            await Dispatch(42,[]);
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.True(frames[0] is {Class:1,Opcode:42}&&frames[0].Body[0]==1&&frames.Any(p=>p is {Class:0,Opcode:24}));
            Check.True(account.Selected!.Gameplay.Tutorial is {Completed:true});
            Check.Equal(c.Definition.ReturnPoint,LocalTownRules.Point(account.Selected));
            Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static async Task NativeTownRecovery(bool positionFirst)
    {
        var(f,c)=await Create();
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalRevivalExecutor(f.Store,Executor(f,c))));
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token=deadline.Token;
        await f.Reconnect(owner.Id);
        // An existing account creates another character on the same connection.
        // Do not let the sample's hard-coded actor 1 satisfy the notification checks.
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=f.Account.Selected!.Gameplay};
        using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,token))
        {list.Commit();f.Account=list.Proposed;}
        using(var add=await f.Store.PrepareCreateAsync(f.Account,"Second",template,2,token))
        {add.Commit();f.Account=add.Proposed;}
        var next=f.Account.Characters.Single(row=>row.Name=="Second");
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected,Selected=next},false,token))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,token);
        if(!positionFirst)
        {
            var items=new CommerceIntegrationTests.Items();
            var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[
                new(items.Get(10)!,5,new(0,0)),new(items.Get(20)!,1,new(123,10))],new(Gold:500));
            using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,token);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        Check.True(next.Id>1);
        await owner.SubmitAsync(new ObserveFrameCommand("TutorialBoot"),token);
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){NativePartyNotices=true};
        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            using var entry=new LocalEntryModule(f.Store,[],()=>0);
            var quests=new LocalGameplayRulesTests.QuestCatalog();
            var loading=LocalAssetsModule.Routes(entry.Routes()).Select(LocalClassChangeModule.WithReplacementState);
            var routes=new RouteRegistry(NativeFinishedModule.Routes(LocalTutorialModule.Routes(
                LocalRevivalModule.Routes(LocalDungeonCombatModule.Routes(loading,quests),quests))));
            async Task<string> Dispatch(ushort op,ushort sequence,byte[] body)
            {
                var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,op,sequence,false,body,[]);
                Check.True(routes.TryGet(packet.Key,out var handler));
                return (await handler.HandleAsync(packet,context,token)).Outcome;
            }
            byte[] townState=[1,(byte)next.Id,(byte)(next.Id>>8),0];
            byte[] status=[..townState,..new byte[12]];
            Check.Equal("LocalEntryTownLoading",await Dispatch(120,6,[]));
            var pendingMode=frames.Single(p=>p is {Class:0,Opcode:2}&&p.Body[0]==1).Body;
            Check.Equal((byte)0,pendingMode[24]);
            Check.Equal(next.Id,BinaryPrimitives.ReadUInt16LittleEndian(pendingMode.AsSpan(26)));
            if(NativeFinishedModule.FirstLoginMode)
            {
                Check.True(frames[0] is {Class:1,Opcode:120});
                Check.True(frames.TakeLast(9).All(p=>p.Class==0));
                Check.True(frames.TakeLast(9).Select(p=>p.Opcode).SequenceEqual(new ushort[]{120,22,23,53,24,124,1141,36,1330}));
                Check.Equal(1,frames.Count(p=>p.Opcode==124));
                Check.Bytes([next.Gameplay.ClassReplacementCount,0,0,0,0,0],frames.Single(p=>p.Opcode==1141).Body);
                Check.Bytes(status,frames.Single(p=>p is {Class:0,Opcode:1330}).Body);
            }
            var initialBag=frames.Single(p=>p is {Class:0,Opcode:13}&&p.Body[0]==0).Body;
            int rows=positionFirst?2:4;
            Check.Equal(5+rows*ItemCore.Native,initialBag.Length);
            Check.Equal((ushort)rows,BinaryPrimitives.ReadUInt16LittleEndian(initialBag.AsSpan(3)));
            Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(initialBag.AsSpan(5)));
            Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(initialBag.AsSpan(5+ItemCore.Native)));
            frames.Clear();
            Check.Equal("LocalDungeonSelectorAcknowledged",await Dispatch(15,7,BitConverter.GetBytes(777u)));
            frames.Clear();
            Check.Equal("LocalDungeonEntryStarted",await Dispatch(16,8,[..BitConverter.GetBytes(777u),..new byte[17]]));
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{16,5,2,2,28,29,36,120,14,13,1330}));
            Check.Bytes(pendingMode,frames[3].Body);
            Check.Bytes([3,0,0],frames[^3].Body);
            // No inventory change occurred on admission. An empty replacement
            // would leave the client without its bag through C42 and C120.
            Check.Bytes(initialBag,frames[^2].Body);
            Check.Bytes(status,frames[^1].Body);
            frames.Clear();
            await Dispatch(191,10,[0,1]);
            Check.Equal(0,frames.Count);
            Check.Equal(LocalDungeonPhase.Loading,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.Equal("LocalDungeonLoaded",await Dispatch(37,11,new byte[16]));
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{37,37,30,120,36,3,1330}));
            Check.Bytes([1,townState[1],townState[2],1],frames[^2].Body);
            Check.Bytes(status,frames[^1].Body);
            frames.Clear();
            var run=owner.Snapshot.Get<LocalDungeonState>()!;
            var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var facts=f.Facts();
            var selected=before.Selected!;
            foreach(var (state,sequence) in new (byte,ushort)[]{(0,11),(1,12),(1,13)})
            {
                await Dispatch(191,sequence,[state,1]);
                var notice=frames.Single();
                Check.Equal(new RouteKey(TransportKind.Game,PacketDirection.ServerToClient,0,170),notice.Key);
                Check.Equal(sequence,notice.Sequence);
                Check.Bytes([(byte)selected.Id,(byte)(selected.Id>>8),state,1],notice.Body);
                frames.Clear();
            }
            await Dispatch(191,14,[2,1]);
            await Dispatch(191,15,[0,2]);
            Check.Equal(0,frames.Count);
            var tutorial=selected.Gameplay.Tutorial!;
            var executor=new LocalDungeonExecutor(f.Store,new Towns(),c,new FoundationExecutor());
            foreach(var progress in new[]{tutorial with {Completed=true},tutorial with {Dungeon=778}})
            {
                var other=selected with {Gameplay=selected.Gameplay with {Tutorial=progress}};
                var snapshot=owner.Snapshot;
                var mismatch=snapshot with {Modules=snapshot.Modules!.SetItem(typeof(LocalAccountSnapshot),before with {Selected=other})};
                var rejected=await executor.ExecuteAsync(new LocalDungeonSceneControlCommand(0,1),new(owner.Id,mismatch),token);
                Check.True(rejected is {Prepared:null,Outcome:LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected,Apply:false}});
            }
            Check.Equal(run,owner.Snapshot.Get<LocalDungeonState>());
            Check.Equal(before,owner.Snapshot.Get<LocalAccountSnapshot>());
            Check.Equal(facts,f.Facts());
            await Dispatch(143,15,[0,30,0,0,0,1]);
            Check.True(frames.Single() is {Class:1,Opcode:143});
            frames.Clear();
            var wrongRun=await owner.SubmitAsync(new LocalTutorialCompleteCommand(Guid.NewGuid()),token);
            Check.True(wrongRun.Outcome is LocalTutorialOutcome {Completed:false});
            Check.Equal(before,owner.Snapshot.Get<LocalAccountSnapshot>());
            if(positionFirst)
            {
                f.Sql("CREATE TRIGGER opening_failure BEFORE UPDATE ON local_entry_characters WHEN NEW.gameplay_json<>OLD.gameplay_json BEGIN SELECT RAISE(ABORT,'opening failure'); END");
                try{await Check.ThrowsAsync<ProtocolException>(async()=>{await Dispatch(42,1,[]);});}
                finally{f.Sql("DROP TRIGGER opening_failure");}
                Check.Equal(0,frames.Count);
                Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Tutorial is {Completed:false});
            }
            await Dispatch(42,1,[]);
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.True(account.Selected!.Gameplay.Tutorial!.Completed);
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{42,2,23,24,3,2,19,376,14,120,36,1330}));
            Check.True(frames[0].Class==1&&frames.Skip(1).All(frame=>frame.Class==0)&&frames.All(frame=>frame.Sequence==1));
            byte[] accepted=[1,..new byte[15]];
            Check.Bytes(accepted,frames[0].Body);
            Check.Equal((byte)0,frames[1].Body[0]);Check.Equal((byte)1,frames[5].Body[0]);
            var town=LocalEntryModule.View(account.Selected);
            Check.Bytes(LocalEntryPackets.Area(town,login:true),frames[2].Body);
            Check.Bytes(LocalEntryPackets.Town(town,login:true),frames[3].Body);
            Check.Equal((byte)5,town.Direction);
            if(NativeFinishedModule.FirstLoginMode)
            {
                Check.Equal((byte)0,frames[2].Body[11]);
                Check.Equal((byte)0,frames[3].Body[13]);
            }
            var returnedMode=pendingMode.ToArray();
            returnedMode[24]=1;
            Check.Bytes(returnedMode,frames[5].Body);
            Check.Bytes(townState,frames[4].Body);
            Check.Bytes(LocalSkillsModule.SkillsBody(account.Selected),frames[6].Body);
            Check.Bytes(LocalSkillsModule.CommandLocksBody(account.Selected),frames[7].Body);
            Check.Bytes([3,0,0],frames[8].Body);
            Check.Bytes(LocalEntryPackets.Fatigue(town),frames[10].Body);
            Check.Bytes(status,frames[11].Body);
            var recovery=owner.Snapshot.Get<LocalTownRecovery>();
            Check.True(recovery is {SelectorOnly:false,TutorialReturn:true} && recovery.RunId==run.RunId && recovery.Current(account),
                "Tutorial completion lost the returning run before town position confirmation");

            // The native C36 follows C42 immediately. An identical return point is not another trip.
            frames.Clear();
            byte[] echo=Convert.FromHexString("26000000008D06DE00052600000000000000000000");
            var saved=f.Facts();
            await Dispatch(42,2,[]);
            Check.True(frames.Single() is {Class:1,Opcode:42});
            Check.Bytes(accepted,frames.Single().Body);
            frames.Clear();
            foreach(ushort sequence in new ushort[]{16,17})
            {
                Check.Equal("LocalEntryTutorialReturnEcho",await Dispatch(36,sequence,echo));
                Check.True(frames.Select(f=>f.Opcode).SequenceEqual(sequence==16?new ushort[]{36,183,1896,108}:new ushort[]{36}));
                var ack=frames[0];
                Check.True(ack is {Class:1,Opcode:36}&&ack.Sequence==sequence);
                Check.Bytes(Convert.FromHexString("0000002600000000"),ack.Body);
                Check.Equal(recovery,owner.Snapshot.Get<LocalTownRecovery>());
                frames.Clear();
            }
            // The old opening room can emit multiple despawn reports between
            // the return echo and stage 31. Each rejection belongs to its own entity.
            byte[] cleanup=[0x92,1,0,0,255,255,..new byte[68]];
            foreach(byte actor in new byte[]{0x92,0x96,0x92})
            {
                cleanup[0]=actor;
                Check.Equal("LocalTutorialCleanupRejected",await Dispatch(39,20,cleanup));
                Check.True(frames.Single() is {Class:1,Opcode:39,Sequence:20});
                Check.Bytes([0,4,0,actor,1,0,0,0],frames.Single().Body);
                frames.Clear();
            }
            Check.Equal(recovery,owner.Snapshot.Get<LocalTownRecovery>());
            foreach(int index in new[]{5,9,14,15,16,20})
            {
                var other=echo.ToArray();
                other[index]=(byte)(index==20?5:other[index]+1);
                Check.Equal("LocalEntryRejected",await Dispatch(36,18,other));
                Check.True(frames.Single() is {Class:1,Opcode:36});
                Check.Bytes(LocalEntryPackets.TownChangeRejected(38,0),frames.Single().Body);
                frames.Clear();
            }
            Check.Equal(account,owner.Snapshot.Get<LocalAccountSnapshot>());
            Check.Equal(saved,f.Facts());

            // Neither the wrong tutorial stage, an unpaired C120, nor a stale run can finish the transition.
            await Dispatch(143,24,[0,38,0,0,0,1]);
            await Dispatch(120,25,[]);
            Check.Equal(recovery,owner.Snapshot.Get<LocalTownRecovery>());
            var stale=await owner.SubmitAsync(new LocalTownRecoveryConfirmedCommand(LocalTownRecoverySignal.OpeningStage31,Guid.NewGuid()));
            Check.Equal("Ignored",stale.Status);
            Check.Equal(recovery,owner.Snapshot.Get<LocalTownRecovery>());
            frames.Clear();
            byte[] position=Convert.FromHexString("8D06DE00056800");
            if(positionFirst)
            {
                await Dispatch(35,3,position);
                Check.Equal(0,frames.Count);
                Check.Equal(LocalTownRecovery.Empty,owner.Snapshot.Get<LocalTownRecovery>());
            }
            await Dispatch(143,4,[0,31,0,0,0,1]);
            if(!positionFirst)Check.True(owner.Snapshot.Get<LocalTownRecovery>() is {TutorialStageConfirmed:true});
            await Dispatch(120,5,[]);
            Check.Equal(LocalTownRecovery.Empty,owner.Snapshot.Get<LocalTownRecovery>());
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{143,120})&&frames.All(f=>f.Class==1));
            frames.Clear();
            Check.Equal("LocalDungeonCombatAccepted",await Dispatch(39,21,cleanup));
            Check.Bytes([1,0,0,0,0,0,0,0],frames.Single().Body);
            frames.Clear();
            if(!positionFirst)await TutorialInteractionChecks.Verify(owner,context,frames,f.Store);
            await Dispatch(35,4,position);
            Check.Equal(0,frames.Count);
            await Dispatch(35,5,position);
            Check.Equal(0,frames.Count);
            Check.Equal("LocalEntryRejected",await Dispatch(36,19,echo));
            Check.True(frames.Single() is {Class:1,Opcode:36});
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static async Task Tcp(ushort firstSync,bool finish=false)
    {
        var(f,c)=await Create(combat:finish);await using var owner=new GameSession(8,new Bootstrap(f,Executor(f,c)));await f.Reconnect(owner.Id);
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default)){write.Commit();f.Account=write.Proposed;}
        await owner.SubmitAsync(new ObserveFrameCommand("TutorialBoot"));using var module=new LocalEntryModule(f.Store,[],()=>0);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalTutorialModule.Routes(LocalDungeonCombatModule.Routes(LocalAssetsModule.Routes(module.Routes()),new LocalGameplayRulesTests.QuestCatalog()))),new MemorySink(),NullLogger.Instance,()=>owner,nativePartyNotices:true);
        await server.StartAsync();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,4,[0,0],10);
        var select=await LocalEntryTests.ReadExpected(socket,1,4,10);Check.Equal(217,select.Body.Length);Check.Bytes(new byte[11],select.Body[206..]);
        await LocalEntryTests.ReadExpected(socket,0,1378,10);
        await LocalEntryTests.Send(socket,firstSync,firstSync==143?Convert.FromHexString("002400000001"):[],11);await LocalEntryTests.ReadExpected(socket,1,firstSync,11);
        foreach(ushort opcode in new ushort[]{376,2,2,124,53})await LocalEntryTests.ReadExpected(socket,0,opcode,11);
        // Independent initial asset projections, then an unsolicited native loader;
        // no town N23/N24 and no invented ACK15/ACK16 may precede it.
        foreach(ushort opcode in new ushort[]{13,14,53,13})await LocalEntryTests.ReadExpected(socket,0,opcode,11);
        foreach(ushort opcode in new ushort[]{27,5,2,2,28,29,36,2,120})await LocalEntryTests.ReadExpected(socket,0,opcode,11);
        Check.Equal((ushort)0,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Area);
        await LocalEntryTests.Send(socket,15,Convert.FromHexString("09030000"),12);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,12)).Body);
        await LocalEntryTests.Send(socket,16,Convert.FromHexString("090300000000000000FFFF00000000000000000000"),13);
        await LocalEntryTests.ReadExpected(socket,1,16,13);
        Check.Equal(777u,owner.Snapshot.Get<LocalDungeonState>()!.Definition!.Id);
        Check.Equal((ushort)152,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        if(finish)
        {
            async Task Load(ushort seq)
            {
                await LocalEntryTests.Send(socket,37,new byte[8],seq);await LocalEntryTests.ReadExpected(socket,1,37,seq);
                foreach(ushort op in new ushort[]{37,30,120,36,3})await LocalEntryTests.ReadExpected(socket,0,op,seq);
            }
            async Task Kill(ushort actor,ushort seq)
            {
                var death=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(death,actor);
                BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id);
                await LocalEntryTests.Send(socket,39,death,seq);
                Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(socket,0,38,seq)).Body);
            }
            Guid runId=owner.Snapshot.Get<LocalDungeonState>()!.RunId;
            Check.True(!((LocalTutorialOutcome)(await owner.SubmitAsync(new LocalTutorialFinishRunCommand(runId))).Outcome!).Completed);
            await Load(14);await Kill(402,15);
            Check.True(!((LocalTutorialOutcome)(await owner.SubmitAsync(new LocalTutorialFinishRunCommand(runId))).Outcome!).Completed);
            var move=new byte[100];move[0]=1;await LocalEntryTests.Send(socket,45,move,16);
            foreach(var (cls,op) in new (byte,ushort)[]{(1,45),(0,29),(0,36)})await LocalEntryTests.ReadExpected(socket,cls,op,16);
            await Load(17);
            f.Sql("CREATE TRIGGER tutorial_finish_failure BEFORE UPDATE ON local_entry_characters WHEN NEW.gameplay_json LIKE '%\"Completed\":true%' BEGIN SELECT RAISE(ABORT,'tutorial finish rollback'); END");
            try
            {
                await Kill(403,18);await LocalEntryTests.Send(socket,120,[],19);await LocalEntryTests.ReadExpected(socket,1,120,19);
                Check.True(LocalTutorialRules.Pending(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!));
                Check.True(owner.Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((1,0)));
                Check.True(!((LocalTutorialOutcome)(await owner.SubmitAsync(new LocalTutorialFinishRunCommand(Guid.NewGuid()))).Outcome!).Completed);
                var pendingAccount=owner.Snapshot.Get<LocalAccountSnapshot>()!;var pendingAssets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
                var cleared=owner.Snapshot.Get<LocalDungeonState>()!;
                Check.Throws<InvalidDataException>(()=>LocalTutorialRules.RequireClearedOpening(pendingAccount,pendingAssets with {Receipts=pendingAssets.Receipts.Clear()},c.Definition,cleared,runId));
                Check.Throws<InvalidDataException>(()=>LocalTutorialRules.RequireClearedOpening(pendingAccount with {Epoch=pendingAccount.Epoch+1},pendingAssets,c.Definition,cleared,runId));
            }
            finally{f.Sql("DROP TRIGGER tutorial_finish_failure");}
            await Kill(403,20);
            foreach(ushort op in new ushort[]{2,23,24})await LocalEntryTests.ReadExpected(socket,0,op,20);
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;Check.True(account.Selected!.Gameplay.Tutorial!.Completed);
            Check.Equal(c.Definition.ReturnPoint,LocalTownRules.Point(account.Selected));Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.Equal(2,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.Count);string finishedFacts=f.Facts();
            await LocalEntryTests.Send(socket,143,Convert.FromHexString("001F00000001"),21);await LocalEntryTests.ReadExpected(socket,1,143,21);
            Check.Equal(finishedFacts,f.Facts());f.Account=account;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            await f.Reconnect(Guid.NewGuid());Check.True(f.Account.Selected!.Gameplay.Tutorial!.Completed);return;
        }
        await LocalEntryTests.Send(socket,143,Convert.FromHexString("002400000001"),1);
        Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(socket,1,143,1)).Body);Check.True(LocalTutorialRules.Pending(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!));
        await LocalEntryTests.Send(socket,143,Convert.FromHexString("001F00000001"),2);
        Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(socket,1,143,2)).Body);
        await LocalEntryTests.ReadExpected(socket,0,2,2);await LocalEntryTests.ReadExpected(socket,0,23,2);await LocalEntryTests.ReadExpected(socket,0,24,2);
        Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Tutorial!.Completed);string saved=f.Facts();
        await LocalEntryTests.Send(socket,143,Convert.FromHexString("001F00000001"),3);
        Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(socket,1,143,3)).Body);Check.Equal(saved,f.Facts());
    }
    private sealed class FaultStore(SqliteStateStore actual,bool after):ILocalAssetsStore
    {
        public IOException Cause=new("Synthetic tutorial uncertain COMMIT");public int Calls;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareTutorialCompletionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalTutorialCompletionPlan plan,CancellationToken token)
            =>new Write(this,await actual.PrepareTutorialCompletionAsync(expected,before,plan,token),after);
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,bool after):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){owner.Calls++;if(after)actual.Commit();throw owner.Cause;}
            public void Dispose()=>actual.Dispose();
        }
    }
    private static async Task UnknownCommit()
    {
        foreach(bool after in new[]{false,true})
        {
            var(f,c)=await Create();var store=new FaultStore(f.Store,after);await using var owner=new GameSession(8,new Bootstrap(f,Executor(f,c,store)));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("TutorialBoot"));Exception? error=null;
            try{await owner.SubmitAsync(new LocalTutorialCompleteCommand());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(error,store.Cause));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!owner.Snapshot.Active);Check.Equal(1,store.Calls);
            Check.True(LocalTutorialRules.Pending(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!));
            await f.Reconnect(Guid.NewGuid());Check.Equal(after,f.Account.Selected!.Gameplay.Tutorial!.Completed);
        }
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalTutorialCatalog(resources);Check.Equal(16,catalog.Prepare());var towns=new LocalTownRoutes(resources);towns.Prepare();
        var templates=new LocalCharacterTemplates(resources);templates.Prepare();var skills=new LocalSkillCatalog(resources);var progression=new LocalProgressionCatalog(resources);
        byte[] jobs=Enumerable.Range(0,16).Select(i=>(byte)i).ToArray();skills.Prepare(jobs);progression.Prepare(jobs);
        var initialized=new LocalGameplayCharacterTemplates(templates,skills,progression,tutorials:catalog);
        foreach(byte job in jobs)
        {
            var d=catalog.Get(job)!;Check.Equal(job,d.Job);Check.True(d.Dungeon.Rooms.Contains(d.Dungeon.Start));Check.True(d.Dungeon.Rooms.All(r=>r.MapId!=0));
            Check.True(!d.Dungeon.UsesOrdinaryRewards);Check.True(d.Dungeon.DisableClearReward);Check.Equal((ushort)0,d.Dungeon.RoomFatigueCost);
            Check.True(d.Dungeon.DisableDrops);Check.True(!d.Dungeon.AllowsOrdinaryMonsterDrops);
            var run=LocalDungeonState.Empty with {Definition=d.Dungeon};
            Check.True(d.Dungeon.Rooms.SelectMany(r=>r.Monsters).All(m=>!LocalAwakeningMaterialDropRules.Eligible(run,m)));
            var template=initialized.Get(job)!;Check.Equal(d.Dungeon.Id,template.Gameplay.Tutorial!.Dungeon);
            Check.True(towns.AllowsPosition(d.ReturnPoint.Town,d.ReturnPoint.Area,1,d.ReturnPoint.X,d.ReturnPoint.Y));
        }
        // 地图自带的敌方 APC 是房间的一部分，漏发会让对应职业的开场无法推进；队友 APC 不计入清房。
        LocalDungeonRoom Room(byte job,uint map)=>catalog.Get(job)!.Dungeon.Rooms.Single(r=>r.MapId==map);
        var empire=Room(11,91210);
        Check.Equal(6,empire.Monsters.Length);
        Check.True(empire.Monsters[4] is {Code:107000125,BlocksRoom:true}&&empire.Monsters.Count(m=>m.BlocksRoom)==1);
        foreach(var (job,map,code,type) in new (byte,uint,uint,byte)[]{(2,53120,10443,0),(2,53121,10445,3),(4,76025,22005,0),(4,76026,22006,0),(13,61032,65004,0)})
            Check.True(Room(job,map).Monsters.Single(m=>m.AiScriptIndex is not null) is {BlocksRoom:true} apc&&apc.Code==code&&apc.Type==type);
        Check.Equal("22002,22005,22005",string.Join(",",Room(4,76025).Companions.Select(c=>c.Code)));
        Check.Equal("316,317",string.Join(",",Room(0,53129).Companions.Select(c=>c.Code)));
        Check.Equal(23,jobs.Sum(job=>catalog.Get(job)!.Dungeon.Rooms.Count(r=>r.Companions.Length>0||r.Monsters.Any(m=>m.AiScriptIndex is not null))));
        return Task.CompletedTask;
    }
}
