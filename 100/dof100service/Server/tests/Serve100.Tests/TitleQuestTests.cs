using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Infrastructure.Resources;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;
using Fixture=Serve100.Tests.QuestCinematicTests.Fixture;

namespace Serve100.Tests;

internal static partial class TitleQuestTests
{
    private const uint Quest=6533;
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("C560 title animation verifies ownership, clears, rolls back and survives native actor projection",CloneTitle);
        yield return("Title quest C409 commits once per sequence, survives login and stays on its character",Progress);
        yield return("Title quest C409 rejects invalid reports and inactive combat without changing SQLite",Rejected);
        yield return("Title quest C409 completes once and registers one category 1 title",Complete);
        yield return("Title book refreshes the new character once when reselect skips 143",Reselect);
        yield return("A21 completed title refresh keeps the stored item and does not create local progress",Imported);
        yield return("Title pickup amounts, party requirement, SP return and scoped consumables",DungeonEvents);
        yield return("Title C33 counter reads live Fiend bosses and rejects duplicate, dead or unpaid attacks",FiendCounter);
        yield return("Title C33 explosion requires the live PVF actor and counts once per sequence",ExplosionEvent);
        yield return("Title dimension coin limit requires solo paid revivals in the same run",DimensionCoinLimit);
        yield return("Title six postal sections require a new final slot and survive SQLite replay",PostalSections);
        if(Program.ExternalFixtures.Length!=0)
        {
            yield return("Title storage C404 C405 double click, earned wear and physical return across SQLite login",Storage);
            yield return("Title quest PVF and local TCP replay nine back attacks from 405 to 396",NativeProgress);
            yield return("Title entry inventory review and five-hour clock survive SQLite reconnect",Review);
            yield return("Title first bootstrap includes qualifying inventory before S143",FirstBootstrap);
            yield return("Siroco completed titles refresh over local TCP without advancing unfinished objectives",CompletedRefresh);
        }
    }

    // 用测试角色、单条称号规则和已加载的战斗房间，实际经过路由、会话和 SQLite 事务。
    private sealed record SetScene(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run)
        :SessionCommand,IModuleOutcome
    {
        public string Status=>"TestScene";
        public LocalRaidState? Raid {get;init;}
        public ImmutableArray<IModuleState> StateChanges=>Raid is {} raid?[Account,Assets,Run,raid]:[Account,Assets,Run];
    }
    private sealed class Executor:ICommandExecutor
    {
        public ICommandExecutor Inner {get;set;}=new FoundationExecutor();
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is SetScene scene?ValueTask.FromResult(new CommandEffect("TestScene",scene)):Inner.ExecuteAsync(command,context,token);
    }
    private sealed class Client(Fixture f,GameSession session,LocalTitleQuestModule? titles=null)
    {
        private readonly IFrameHandler _handler=LocalNativeGapModule.Routes([],f.Store,titles??new LocalTitleQuestModule(
            ()=>[new LocalTitleRule(Quest,1,1,26649,500,10,"get score",[5,1],false)])).Single(r=>r.Key.Opcode==409).Value;
        public Task Enter(LocalDungeonState run)=>session.SubmitAsync(new SetScene(f.Account,f.Assets,run));
        public async Task<WirePacket[]> Report(ushort sequence,uint id=Quest,uint count=1)
        {
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(bytes,_)=>{
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            var body=new PacketWriter().U32(id).U32(count).Bytes();
            var request=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,409,sequence,body);
            await _handler.HandleAsync(PacketCodec.Decode(request,TransportKind.Game,PacketDirection.ClientToServer),context,default);
            f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            f.Assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
            return [..frames];
        }
    }
    private static LocalDungeonState Battle(LocalAccountSnapshot account)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(200,20,3)]);
        var dungeon=new LocalDungeonDefinition(10,1,0,0,0,room){ResourceHash=new('A',64)};
        return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,0,[],dungeon)
            {RunId=Guid.NewGuid(),Room=room,RewardLevel=22,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
    }
    private static byte[] Login(LocalAccountSnapshot account)
        =>NativeFinishedModule.PushBody(NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==345),account);
    private static void CheckList(byte[] body,ushort remaining)
    {
        Check.Equal(Quest,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(304)));
        Check.Equal(remaining,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(308)));
    }
    private static void Success(WirePacket[] frames,ushort remaining)
    {
        Check.True(frames.Select(p=>((int)p.Class,(int)p.Opcode)).SequenceEqual([(1,409),(0,344),(0,345)]));
        Check.Bytes(new PacketWriter().U8(1).U32(Quest).U16(remaining).U16(0).U16(0).Bytes(),frames[0].Body);
        var category=new PacketWriter().U8(0).U16(0).I32(1).I32(remaining==0?1:0);
        if(remaining==0)category.U16(1).U32(26649).U32(50000).Raw(new byte[16]).I32(-1);
        Check.Bytes(category.Bytes(),frames[1].Body);
        CheckList(frames[2].Body,remaining);
    }
    private static void Failure(WirePacket[] frames,uint id=Quest)
    {
        var reply=frames.Single();
        Check.True(reply is {Class:1,Opcode:409});
        Check.Bytes(new PacketWriter().U8(0).U16(7).U32(id).Bytes(),reply.Body);
    }
    private static async Task Progress()
    {
        var executor=new Executor();await using var session=new GameSession(8,executor);
        var f=await Fixture.Create("title-progress",session.Id);
        executor.Inner=new LocalTitleQuestExecutor(f.Store,new FoundationExecutor());
        var client=new Client(f,session);await client.Enter(Battle(f.Account));
        CheckList(Login(f.Account),500);
        Success(await client.Report(10),499);
        string saved=f.Facts();
        Success(await client.Report(10),499);Check.Equal(saved,f.Facts());
        Success(await client.Report(11),498);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal((ushort)498,f.Account.Selected!.Gameplay.TitleQuestRemaining![Quest]);
        CheckList(Login(f.Account),498);

        var first=f.Account.Selected!;
        using(var back=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
        {back.Commit();f.Account=back.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=first.Gameplay with {TitleQuestRemaining=null}};
        using(var create=await f.Store.PrepareCreateAsync(f.Account,"Second",template,2,default))
        {create.Commit();f.Account=create.Proposed;}
        var second=f.Account.Characters.Single(c=>c.Id!=first.Id);
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=second,Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        await f.Save(f.Account.Selected! with {Level=22});
        CheckList(Login(f.Account),500);
        Check.Equal((ushort)498,f.Account.Characters.Single(c=>c.Id==first.Id).Gameplay.TitleQuestRemaining![Quest]);
    }
    private sealed class EntryReply:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult(packet.Opcode==4?"LocalEntrySelected":"LocalEntryTownReady"));
    }
    private static async Task Reselect()
    {
        var executor=new Executor();await using var session=new GameSession(8,executor);
        var f=await Fixture.Create("title-reselect",session.Id);
        var hero=f.Account.Selected!;
        var titles=new LocalTitleQuestModule(()=>[new LocalTitleRule(Quest,1,1,26649,500,10,"get score",[5,1],false)]);
        var previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var entry=new EntryReply();
            var routes=NativeFinishedModule.Routes([
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,4),entry),
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),entry)],titles:titles)
                .ToDictionary(k=>k.Key.Opcode,v=>v.Value);
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>{
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            async Task Send(ushort op)
            {
                frames.Clear();
                await routes[op].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,op,1,false,[],[]),context,default);
            }
            await session.SubmitAsync(new SetScene(f.Account,f.Assets,LocalDungeonState.Empty));
            await Send(4);
            foreach(ushort n in new ushort[]{0,405})
            {
                await f.Save(hero with {Revision=f.Account.Selected!.Revision,Gameplay=hero.Gameplay with
                    {TitleQuestRemaining=ImmutableDictionary<uint,ushort>.Empty.Add(Quest,n),
                        CloneTitle=n==0?new(26649,257,Guid.Empty):null}});
                await session.SubmitAsync(new SetScene(f.Account,f.Assets,LocalDungeonState.Empty));
                await Send(4);await Send(120);
                Check.True(frames.Select(p=>p.Opcode).SequenceEqual(n==0
                    ?new ushort[]{344,344,344,344,344,345,560}:new ushort[]{344,344,344,344,344,345}));
                if(n==0)Check.Bytes(LocalTitleQuestPackets.CloneResult(26649),frames[^1].Body);
                Check.Equal(n==0?1:0,BitConverter.ToInt32(frames[1].Body,7));
                CheckList(frames[5].Body,n);
                await Send(120);Check.Equal(0,frames.Count);
            }
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private sealed class Clock:TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Milliseconds;
    }
    private sealed class Transition(Func<Task> act):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await act();return new("Test");
        }
    }
    private static async Task FirstBootstrap()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);
        var catalog=new LocalTitleBookCatalog(pvf);
        var f=await Fixture.Create("title-bootstrap");
        var material=new LocalItemTemplate(3243,LocalItemKind.Stackable,121,176,ushort.MaxValue,9999,0,1,ushort.MaxValue,new('A',64));
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(material,200,new(0,0))],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
            write.Commit();
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var executor=new LocalSupportExecutor(f.Store,f.Store,new CommerceIntegrationTests.Items(),
            new LocalAdventureExecutor(f.Store,AdventureStoreTests.Rules,new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates())));
        await using var session=new GameSession(8,new LocalTitleQuestExecutor(f.Store,
            new LocalAssetsExecutor(f.Store,executor),()=>catalog.Rules,catalog.Inventory.Apply));
        await session.SubmitAsync(new LocalLoginCommand());
        await session.SubmitAsync(new LocalSelectCommand(0));
        var previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            using var module=new LocalEntryModule(f.Store,[],()=>10019);
            var titles=new LocalTitleQuestModule(()=>catalog.Rules);
            var handlers=NativeFinishedModule.Routes(titles.Observe(module.Routes().Where(r=>r.Key.Opcode is 120 or 143 or 1715)),titles:titles)
                .ToDictionary(r=>r.Key.Opcode,r=>r.Value);
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>{
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            async Task Send(ushort op,byte[] body)
            {
                frames.Clear();
                await handlers[op].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,op,7,false,body,[]),context,default);
            }
            await Send(120,[]);
            Check.Equal(LocalEntryPhase.TownLoading,session.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
            await Send(143,[0,36,0,0,0,1]);
            Check.Equal(LocalEntryPhase.TownReady,session.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
            Check.True(frames.Where(p=>p.Opcode is 344 or 345 or 143).Select(p=>p.Opcode)
                .SequenceEqual(new ushort[]{344,344,344,344,344,345,143}));
            var list=frames.Single(p=>p.Opcode==345).Body;
            int offset=Enumerable.Range(0,BitConverter.ToInt32(list)).Select(i=>4+10*i).Single(i=>BitConverter.ToUInt32(list,i)==6586);
            Check.Equal((ushort)0,BitConverter.ToUInt16(list,offset+4));
            var page=frames.Single(p=>p.Opcode==344&&BitConverter.ToInt32(p.Body,3)==1).Body;
            Check.True(Enumerable.Range(0,BitConverter.ToInt32(page,7)).Any(i=>BitConverter.ToUInt32(page,13+30*i)==26694));
            await Send(1715,new byte[17]);
            Check.True(!frames.Any(p=>p.Opcode is 344 or 345));
            f.Sync(session);
            await f.Reconnect(Guid.NewGuid());
            Check.Equal((ushort)0,f.Account.Selected!.Gameplay.TitleQuestRemaining![6586]);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static async Task Review()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);
        var catalog=new LocalTitleBookCatalog(pvf);
        var executor=new Executor();await using var session=new GameSession(8,executor);
        var f=await Fixture.Create("title-review",session.Id);
        await f.Save(f.Account.Selected! with {Level=100});
        executor.Inner=new LocalTitleQuestExecutor(f.Store,new FoundationExecutor(),()=>catalog.Rules,catalog.Inventory.Apply);
        var time=new Clock();
        var titles=new LocalTitleQuestModule(()=>catalog.Rules,time);
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        async Task Act(ushort op,Func<Task> action)
        {
            frames.Clear();
            var route=titles.Observe([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Transition(action))]).Single();
            await route.Value.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,op,7,false,[],[]),context,default);
            f.Sync(session);
        }
        Task Tick()=>Act(1715,()=>Task.CompletedTask);
        Task State(LocalDungeonState run)=>session.SubmitAsync(new SetScene(f.Account,f.Assets,run));
        await Act(120,()=>State(LocalDungeonState.Empty));
        Check.Equal(0,frames.Count);
        var material=new LocalItemTemplate(3243,LocalItemKind.Stackable,121,176,ushort.MaxValue,9999,0,1,ushort.MaxValue,new('A',64));
        await Act(19,async ()=>{
            var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(material,200,new(0,0))],new());
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            await State(LocalDungeonState.Empty);
        });
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{344,345}));
        Check.Equal((ushort)0,f.Account.Selected!.Gameplay.TitleQuestRemaining![6586]);
        time.Milliseconds=17999999;await Tick();Check.Equal(0,frames.Count);
        await Act(16,()=>State(Battle(f.Account)));
        time.Milliseconds+=100;await Act(36,()=>State(LocalDungeonState.Empty));
        time.Milliseconds+=17999999;await Tick();Check.Equal(0,frames.Count);
        time.Milliseconds++;await Tick();
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{344,345}));
        Check.Equal(2,BitConverter.ToInt32(frames[0].Body,7));
        Check.Equal((ushort)0,f.Account.Selected!.Gameplay.TitleQuestRemaining![6595]);
        long revision=f.Assets.Revision;
        await Tick();Check.Equal(0,frames.Count);Check.Equal(revision,f.Assets.Revision);
        // 另一个队员触发结算，当前会话没有发起这个动作。下一次心跳只刷新一次。
        var hero=f.Account.Selected!;
        await f.Save(hero with {Gameplay=hero.Gameplay with
            {TitleQuestRemaining=hero.Gameplay.TitleQuestRemaining!.SetItem(7030,29)}});
        await State(LocalDungeonState.Empty);
        await Tick();Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{344,345}));
        await Tick();Check.Equal(0,frames.Count);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal((ushort)0,f.Account.Selected!.Gameplay.TitleQuestRemaining![6595]);
        Check.Equal((ushort)0,f.Account.Selected!.Gameplay.TitleQuestRemaining![6586]);
    }

    private static async Task DungeonEvents()
    {
        var f=await Fixture.Create("title-conditions");
        LocalTitleRule Rule(uint id,ushort goal)=>new(id,1,1,1,goal,10,"custom quest",[],false);
        using var scope=LocalTitleQuestRules.UseCatalog([Rule(6539,1),Rule(6541,10),Rule(6542,100),
            Rule(6548,1) with {Type="condition under clear",SubType=13,Data=[11000,-1,-1,-1]},
            Rule(6557,10) with {Type="condition under clear",SubType=13,DungeonLimits=[62,63,64,65,66,67]}]);
        var hero=f.Account.Selected!;
        Check.Equal(hero,LocalTitleQuestRules.ReturnToTown(hero));
        hero=hero with {Level=70,Gameplay=hero.Gameplay with {Progression=hero.Gameplay.Progression with {Sp=0}}};
        hero=LocalTitleQuestRules.ReturnToTown(hero);
        Check.Equal((ushort)0,hero.Gameplay.TitleQuestRemaining![6539]);
        foreach(uint amount in new uint[]{7,77,777,1777,177,7777})
            hero=LocalTitleQuestRules.Pickup(hero,new(amount),1,null);
        Check.Equal((ushort)6,hero.Gameplay.TitleQuestRemaining![6541]);
        var drop=new LocalDungeonDropReward(0,new(1,LocalItemKind.Weapon,9,64,12,1,5,1,ushort.MaxValue,new('A',64)));
        Check.Equal(hero,LocalTitleQuestRules.Pickup(hero,drop,1,_=>true));
        Check.Equal(hero,LocalTitleQuestRules.Pickup(hero,drop,2,_=>false));
        hero=LocalTitleQuestRules.Pickup(hero,drop,2,_=>true);
        Check.Equal((ushort)99,hero.Gameplay.TitleQuestRemaining![6542]);
        var room=Battle(f.Account);
        var run=room with {Definition=room.Definition! with {Id=62},DungeonCleared=true};
        var spent=LocalTitleConsumable.Used(run,f.Assets,1);
        Check.Equal(run.RunId,spent!.Run);
        Check.Equal(hero,LocalTitleDungeon.Cleared(hero,run,f.Assets,true));
        Check.Equal((ushort)9,LocalTitleDungeon.Cleared(hero,run,f.Assets).Gameplay.TitleQuestRemaining![6557]);
        var tower=run with {Definition=room.Definition! with {Id=11000}};
        Check.Equal(hero,LocalTitleDungeon.Cleared(hero,tower,f.Assets,true));
        Check.Equal((ushort)0,LocalTitleDungeon.Cleared(hero,tower,f.Assets).Gameplay.TitleQuestRemaining![6548]);
    }

    private static async Task NativeProgress()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);
        var rules=LocalTitleBookCatalog.Load(pvf);
        Check.Equal(263,rules.Length);
        var initial=NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==345).Body;
        var byId=rules.ToDictionary(r=>r.Quest);
        for(int i=0;i<rules.Length;i++)
        {
            int offset=4+i*10;
            var rule=byId[BinaryPrimitives.ReadUInt32LittleEndian(initial.AsSpan(offset))];
            Check.Equal(rule.Goal,BinaryPrimitives.ReadUInt16LittleEndian(initial.AsSpan(offset+4)));
        }
        Check.True(byId[6533] is {Category:1,Slot:1,Item:26649,MinimumLevel:10,Goal:500,Type:"get score",Disabled:false});
        Check.True(byId[6741].Disabled);
        Check.True(byId[6566].Tags is ["weapon","coat","shoulder","pants","shoes","waist","amulet","wrist","ring","support","magic stone"]);
        Check.True(byId[6557] is {SubType:13,DungeonLimits:[62,63,64,65,66,67]});
        Check.True(byId[6595].Data is [1,-1,18000000,-1]);
        Check.Equal(29,rules.Count(r=>r.MinimumLevel>100));
        Check.Equal(6,rules.Count(r=>r.Disabled));
        var executor=new Executor();await using var session=new GameSession(8,executor);
        var f=await Fixture.Create("title-tcp",session.Id);
        var hero=f.Account.Selected!;
        await f.Save(hero with {Gameplay=hero.Gameplay with {TitleQuestRemaining=ImmutableDictionary<uint,ushort>.Empty.Add(Quest,405)}});
        executor.Inner=new LocalTitleQuestExecutor(f.Store,new FoundationExecutor());
        await session.SubmitAsync(new SetScene(f.Account,f.Assets,Battle(f.Account)));
        var module=new LocalTitleQuestModule(()=>rules);
        var route=LocalNativeGapModule.Routes([],f.Store,module).Where(r=>r.Key.Opcode==409);
        await using(var server=new TcpServer(new(){Address="127.0.0.1",ChannelPort=0,GamePort=0},
            new RouteRegistry(route),new MemorySink(),NullLogger.Instance,()=>session))
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await server.StartAsync(deadline.Token);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var cancellation=deadline.Token.Register(socket.Dispose);
            await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            var prior=module.Project(session,f.Account.Selected!);
            CheckList(prior,405);
            for(ushort sequence=1;sequence<=9;sequence++)
            {
                await LocalEntryTests.Send(socket,409,new PacketWriter().U32(Quest).U32(1).Bytes(),sequence);
                var ack=await LocalEntryTests.ReadExpected(socket,1,409,sequence);
                var book=await LocalEntryTests.ReadExpected(socket,0,344,sequence);
                var list=await LocalEntryTests.ReadExpected(socket,0,345,sequence);
                ushort left=(ushort)(405-sequence);
                Check.Bytes(new PacketWriter().U8(1).U32(Quest).U16(left).U16(0).U16(0).Bytes(),ack.Body);
                Check.Equal(1,BinaryPrimitives.ReadInt32LittleEndian(book.Body.AsSpan(3)));
                BinaryPrimitives.WriteUInt16LittleEndian(prior.AsSpan(308),left);
                Check.Bytes(prior,list.Body);
            }
            await LocalEntryTests.Send(socket,409,new PacketWriter().U32(6532).U32(5).Bytes(),10);
            Failure([await LocalEntryTests.ReadExpected(socket,1,409,10)],6532);
            // 分数型任务一次达标，要求五个目标的任务在本房间不成立。
            await LocalEntryTests.Send(socket,409,new PacketWriter().U32(6536).U32(1).Bytes(),11);
            Failure([await LocalEntryTests.ReadExpected(socket,1,409,11)],6536);
            await LocalEntryTests.Send(socket,409,new PacketWriter().U32(6534).U32(1).Bytes(),12);
            Check.Bytes(LocalTitleQuestPackets.Result(6534,0),(await LocalEntryTests.ReadExpected(socket,1,409,12)).Body);
            var completed=await LocalEntryTests.ReadExpected(socket,0,344,12);
            Check.Equal(26650u,BitConverter.ToUInt32(completed.Body,13));
            CheckList((await LocalEntryTests.ReadExpected(socket,0,345,12)).Body,396);
        }
        await f.Reconnect(Guid.NewGuid());CheckList(Login(f.Account),396);
        Check.Equal((ushort)0,f.Account.Selected!.Gameplay.TitleQuestRemaining![6534]);
    }

    private static async Task Rejected()
    {
        var executor=new Executor();await using var session=new GameSession(8,executor);
        var f=await Fixture.Create("title-reject",session.Id);
        executor.Inner=new LocalTitleQuestExecutor(f.Store,new FoundationExecutor());
        var client=new Client(f,session);var run=Battle(f.Account);string saved=f.Facts();
        await client.Enter(LocalDungeonState.Empty);Failure(await client.Report(20));
        await client.Enter(run with {InCinematicLayer=true});Failure(await client.Report(21));
        await client.Enter(run with {DeadActors=ImmutableHashSet.Create(run.ActorFirst)});Failure(await client.Report(22));
        await client.Enter(run);Failure(await client.Report(23,count:0));
        Failure(await client.Report(24,count:uint.MaxValue));
        Failure(await client.Report(25,id:999999),999999);
        Check.Equal(saved,f.Facts());CheckList(Login(f.Account),500);
        f.Sql("CREATE TRIGGER title_stop BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'rollback'); END");
        try{Failure(await client.Report(26));Check.Equal(saved,f.Facts());}
        finally{f.Sql("DROP TRIGGER title_stop");}
        Success(await client.Report(26),499);
    }
    private static async Task Imported()
    {
        var executor=new Executor();await using var session=new GameSession(8,executor);
        var f=await Fixture.Create("title-import",session.Id);
        executor.Inner=new LocalTitleQuestExecutor(f.Store,new FoundationExecutor());
        byte[] blob=new byte[170];
        var row=LocalTitleQuestPackets.Entry(1,26649);
        row[10]=7;
        row.CopyTo(blob,85);
        f.Sql("CREATE TABLE character_titlebook(character_id INTEGER PRIMARY KEY,general BLOB,specific BLOB,pvp BLOB,despair BLOB,event BLOB);"
            +$"INSERT INTO character_titlebook(character_id,specific) VALUES({f.Account.Selected!.Id},X'{Convert.ToHexString(blob)}')");
        var previous=LocalTitleBookPackets.DatabasePath;
        try
        {
            LocalTitleBookPackets.DatabasePath=f.File;
            string saved=f.Facts();
            var client=new Client(f,session);await client.Enter(Battle(f.Account));
            var frames=await client.Report(60);
            Check.Equal(3,frames.Length);Check.Bytes(LocalTitleQuestPackets.Result(Quest,0),frames[0].Body);
            Check.Equal(1,BitConverter.ToInt32(frames[1].Body,7));Check.Bytes(row,frames[1].Body.AsSpan(11,22).ToArray());
            CheckList(frames[2].Body,0);Check.Equal(saved,f.Facts());
            await client.Enter(LocalDungeonState.Empty);Failure(await client.Report(61));
        }
        finally{LocalTitleBookPackets.DatabasePath=previous;}
    }

    private static async Task CompletedRefresh()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);
        var rules=LocalTitleBookCatalog.Load(pvf);
        var executor=new Executor();await using var session=new GameSession(8,executor);
        var f=await Fixture.Create("title-refresh",session.Id);
        var hero=f.Account.Selected!;
        // 进城时的十条登记中，两个觉醒称号来自职业阶段，其余来自角色存档。
        uint[] done=[6533,6535,6565,6566,6567,6568,6595,6761,6762,8733];
        var saved=new Dictionary<uint,ushort>{{6532,9797},{6577,2},{6597,495},{8728,29},{8729,14},{8730,14},{8732,9}};
        foreach(uint id in done.Except(new uint[]{6761,6762}))saved.Add(id,0);
        await f.Save(hero with {Level=100,Gameplay=hero.Gameplay with {TitleQuestRemaining=saved.ToImmutableDictionary(),
            Progression=hero.Gameplay.Progression with {GrowType=0x21}}});
        var player=f.Account.Selected!;
        var scene=Battle(f.Account);
        var room=scene.Scene! with {Monsters=[..Enumerable.Repeat(new LocalDungeonMonster(200,20,3),5)]};
        var run=scene with {Gate=LocalSirocoRun.Gate,Definition=scene.Definition! with {Id=100000231,Start=room},Room=room};
        executor.Inner=new LocalTitleQuestExecutor(f.Store,new FoundationExecutor(),()=>rules);
        await session.SubmitAsync(new SetScene(f.Account,f.Assets,run));
        var module=new LocalTitleQuestModule(()=>rules);
        var page=module.Project(session,player,1);var list=module.Project(session,player);
        Check.Equal(10,BitConverter.ToInt32(page,7));Check.Equal(311,page.Length);
        var expected=new PacketWriter().U8(0).U16(0).I32(1).I32(10);
        foreach(var (slot,item) in new (ushort,uint)[]{(1,26649),(3,26651),(40,26673),(41,26674),(42,26675),(43,26676),
            (110,26704),(120,100331608),(121,100331607),(165,100331927)})
            expected.U16(slot).U32(item).U32(50000).Raw(new byte[16]).I32(-1);
        Check.Bytes(expected.Bytes(),page);
        Check.Bytes(LocalTitleQuestPackets.Progress(id=>done.Contains(id)?(ushort)0:saved.TryGetValue(id,out var value)?value:null),list);
        string facts=f.Facts();
        var route=LocalNativeGapModule.Routes([],f.Store,module).Where(r=>r.Key.Opcode==409);
        await using(var server=new TcpServer(new(){Address="127.0.0.1",ChannelPort=0,GamePort=0},
            new RouteRegistry(route),new MemorySink(),NullLogger.Instance,()=>session))
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await server.StartAsync(deadline.Token);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var cancellation=deadline.Token.Register(socket.Dispose);
            await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            ushort seq=0;
            async Task Verify(uint id,uint count,bool success)
            {
                seq++;
                await LocalEntryTests.Send(socket,409,new PacketWriter().U32(id).U32(count).Bytes(),seq);
                var ack=await LocalEntryTests.ReadExpected(socket,1,409,seq);
                if(!success){Failure([ack],id);return;}
                Check.Bytes(new PacketWriter().U8(1).U32(id).U16(0).U16(0).U16(0).Bytes(),ack.Body);
                Check.Bytes(page,(await LocalEntryTests.ReadExpected(socket,0,344,seq)).Body);
                Check.Bytes(list,(await LocalEntryTests.ReadExpected(socket,0,345,seq)).Body);
            }
            foreach(uint id in done)await Verify(id,1,true);
            await Verify(6533,0,false);await Verify(6533,2,false);await Verify(6533,1,true);
            foreach(uint id in new uint[]{6534,6536,6597,6577,8728})await Verify(id,1,false);
            await session.SubmitAsync(new SetScene(f.Account,f.Assets,LocalDungeonState.Empty));
            await Verify(6533,1,false);
            Check.Equal(facts,f.Facts());
            Check.Equal(player.Revision,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        }
        await f.Reconnect(Guid.NewGuid());
        Check.Bytes(list,module.Project(session,f.Account.Selected!));
    }

    private static async Task Complete()
    {
        var executor=new Executor();await using var session=new GameSession(8,executor);
        var f=await Fixture.Create("title-complete",session.Id);
        var character=f.Account.Selected!;
        await f.Save(character with {Gameplay=character.Gameplay with {TitleQuestRemaining=ImmutableDictionary<uint,ushort>.Empty.Add(Quest,2)}});
        executor.Inner=new LocalTitleQuestExecutor(f.Store,new FoundationExecutor());
        var client=new Client(f,session);await client.Enter(Battle(f.Account));
        Success(await client.Report(30),1);Success(await client.Report(31),0);
        string saved=f.Facts();
        Success(await client.Report(31),0);Success(await client.Report(32),0);
        Failure(await client.Report(33,count:0));Failure(await client.Report(34,count:2));
        await client.Enter(LocalDungeonState.Empty);Failure(await client.Report(35));
        Check.Equal(saved,f.Facts());
        await f.Reconnect(Guid.NewGuid());
        Check.Equal((ushort)0,f.Account.Selected!.Gameplay.TitleQuestRemaining![Quest]);
        CheckList(Login(f.Account),0);
    }
}
