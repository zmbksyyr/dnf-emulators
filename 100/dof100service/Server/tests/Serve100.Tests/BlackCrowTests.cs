using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BlackCrowTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in BlackCrowEliteTests.Cases())yield return test;
        yield return("BlackCrow N2002 matches the captured clear and resume frames byte for byte",ProgressVector);
        yield return("BlackCrow N2003/N2004/N2005 and S1853 match the captured bodies",FixedVectors);
        yield return("BlackCrow guide C40 confirms only a committed death before N32 and the board",GuideDeath);
        yield return("BlackCrow active single rejects duplicate creation, start and unrescued APC with 23",ActiveSingleRejections);
        yield return("BlackCrow run parks on leave, resumes the same room and settles after the movie",Flow);
        yield return("BlackCrow party mode follows the leader but keeps each member's own revivals",Members);
        yield return("BlackCrow coin revivals stop at the resource limit and only count committed ones",Coins);
        yield return("BlackCrow warp edges allow only listed jumps",Warps);
        yield return("BlackCrow follow-up APC draw follows the resource weights",Weights);
        yield return("BlackCrow expiry owns the current run only, including parked and loading",Expiry);
        yield return("BlackCrow live APC target, cooldown and Fosha one-shot reset",Helpers);
        yield return("BlackCrow weekly cards and admission commit to independent SQLite receipts",Ledger);
        yield return("BlackCrow C507 actions 282 283 198 consume exact PVF tickets; C44 and foreign actions pass through",Tickets);
        yield return("BlackCrow full inventory mails the frozen grants instead of dropping or duplicating them",Mail);
    }

    // 成品服 20261222-002751 conn3：#3912（Boss 倒下）与 #3140（没打完回等候区后），各取补齐前的 39 字节。
    // 0x6B295800=1797871616 是离开时刻的 Unix 秒（00:46:56）。
    private static Task ProgressVector()
    {
        var clear=LocalBlackCrowPackets.Progress(new(3,1,353,2,2,5,0,353730,1,1797871616));
        Check.Equal(39,clear.Length);
        Check.Bytes(Convert.FromHexString("030100000000610100000200000002000000020000000500000000000000C2650500010058296B"),clear);
        var parked=LocalBlackCrowPackets.Progress(new(2,0,280,2,1,5,0,0,1,1797871616));
        Check.Bytes(Convert.FromHexString("02000000000018010000020000000200000001000000050000000000000000000000010058296B"),parked);
        return Task.CompletedTask;
    }

    private static Task FixedVectors()
    {
        Check.Bytes([1,0,0,0,0],LocalBlackCrowPackets.Flags());
        Check.Bytes(new byte[5],LocalBlackCrowPackets.Flags(true));
        Check.Bytes([0,0,0,0,1,0,0,0,35,0,0,0,23,0,0,0],LocalBlackCrowPackets.Rescuable(0,0,35,23));
        // #283
        Check.Bytes(Convert.FromHexString("010000004DF0F505C74680060100000053F0F505C5468006"),LocalBlackCrowPackets.Rescuable(100003917,109070023,100003923,109070021));
        Check.Bytes(new byte[10],LocalBlackCrowPackets.Rescued(null,[]));
        // #2396：救下 APC 的房间内；#2420：换房后当前项归零。
        LocalBlackCrowApcView apc=new(1,109070021,0,2);
        Check.Bytes(Convert.FromHexString("C54680060100010000000100C54680060000000002000000"),LocalBlackCrowPackets.Rescued(apc,[apc]));
        Check.Bytes(Convert.FromHexString("000000000000010000000100C54680060000000002000000"),LocalBlackCrowPackets.Rescued(null,[apc]));
        Check.Bytes(Convert.FromHexString("0101000000"),LocalBlackCrowPackets.SkillsReset(1));
        Check.Bytes([0,20,0],LocalBlackCrowPackets.Rejected(20));
        return Task.CompletedTask;
    }

    private sealed class DeathResult:ICommandExecutor
    {
        public LocalRevivalStatus Status=LocalRevivalStatus.Dead;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            Check.True(command is LocalPlayerDeathCommand);
            return ValueTask.FromResult(new CommandEffect("LocalRevival",new LocalRevivalOutcome(Status,
                context.Snapshot.Get<LocalAccountSnapshot>()!,null,context.Snapshot.Get<LocalDungeonState>()!)));
        }
    }

    private static async Task GuideDeath()
    {
        var backend=new DeathResult();
        await using var session=new GameSession(8,new EvildomWarTests.Seed(backend));
        var f=new Fixture {Now=DateTimeOffset.UtcNow};
        await f.Started();
        var guide=Rules with {Mode=LocalBlackCrowRules.GuideMode,CoinLimit=5,SelectMap=0,SelectApc=0,FixMap=100003051,
            Dungeon=Rules.Dungeon with {Id=LocalBlackCrowRules.GuideDungeonId}};
        var rules=Rules with {Guide=guide};
        f.Set(f.Run with {Definition=guide.Dungeon});
        f.Set(f.State with {Mode=guide.Mode,FixApc=new(109070022,1,2)});
        foreach(var module in f.Modules.Values)await session.SubmitAsync(new EvildomWarTests.SeedCommand(module));
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){ChannelId=LocalBlackCrowModule.ChannelId};
        var registry=new RouteRegistry(LocalBlackCrowModule.Routes(LocalRevivalModule.Routes([]),()=>rules));
        var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,40,88,Convert.FromHexString("B607F6000000"));
        var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
        Check.True(registry.TryGet(packet.Key,out var handler));
        async Task Report(LocalRevivalStatus status)
        {
            frames.Clear();
            backend.Status=status;
            await handler.HandleAsync(packet,context,default);
        }
        await Report(LocalRevivalStatus.Dead);
        Check.Equal("40,32,2003,2004,2005,2002",string.Join(',',frames.Select(p=>p.Opcode)));
        Check.True(frames[0].Class==1&&frames.Skip(1).All(p=>p.Class==0)&&frames.All(p=>p.Sequence==88));
        Check.Bytes([1],frames[0].Body);
        Check.Bytes(LocalRevivalPackets.State(f.State.CharacterId,false),frames[1].Body);
        Check.Bytes(new byte[5],frames[2].Body);
        Check.Bytes(Convert.FromHexString("0000000001000000EBECF505C6468006"),frames[3].Body);
        Check.Bytes(new byte[10],frames[4].Body);
        Check.Equal(LocalBlackCrowPackets.StateRunning,frames[5].Body[0]);
        foreach(var status in new[]{LocalRevivalStatus.Replay,LocalRevivalStatus.Ignored})
        {
            await Report(status);
            Check.Equal(0,frames.Count);
        }
        await session.SubmitAsync(new EvildomWarTests.SeedCommand(f.State with {Mode=LocalBlackCrowRules.SingleMode}));
        await Report(LocalRevivalStatus.Dead);
        Check.Equal("32",string.Join(',',frames.Select(p=>p.Opcode)));
    }

    private static async Task ActiveSingleRejections()
    {
        var now=DateTimeOffset.UtcNow;
        await using var session=new GameSession(8,new EvildomWarTests.Seed(new LocalBlackCrowExecutor(Rules,new FoundationExecutor(),()=>now)));
        var f=new Fixture {Now=now};
        var account=(LocalAccountSnapshot)f.Modules[typeof(LocalAccountSnapshot)];
        await session.SubmitAsync(new EvildomWarTests.SeedCommand(account with {OwnerGuid=session.Id}));
        await session.SubmitAsync(new EvildomWarTests.SeedCommand(f.Modules[typeof(LocalChannelState)]));
        await session.SubmitAsync(new LocalBlackCrowCreateCommand(LocalBlackCrowRules.SingleMode));
        await session.SubmitAsync(new LocalBlackCrowStartCommand());
        var state=session.Snapshot.Get<LocalBlackCrowState>()!;
        var run=session.Snapshot.Get<LocalDungeonState>()!;
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){ChannelId=LocalBlackCrowModule.ChannelId};
        var route=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,12);
        var registry=new RouteRegistry(LocalBlackCrowModule.Routes([new(route,new Other())],()=>Rules));
        async Task Reject(ushort opcode,byte[] body)
        {
            frames.Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,88,body);
            var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
            Check.True(registry.TryGet(packet.Key,out var handler));
            await handler.HandleAsync(packet,context,default);
            var reply=frames.Single();
            Check.True(reply.Class==1&&reply.Opcode==opcode&&reply.Sequence==88);
            Check.Bytes([0,23,0],reply.Body);
            Check.Equal(state,session.Snapshot.Get<LocalBlackCrowState>()!);
            Check.Equal(run.RunId,session.Snapshot.Get<LocalDungeonState>()!.RunId);
        }
        await Reject(12,Convert.FromHexString("000101000000000500000008060007"));
        await Reject(1851,[]);
        await session.SubmitAsync(new EvildomWarTests.SeedCommand(run with {Phase=LocalDungeonPhase.Ready}));
        await Reject(1852,[]);
    }

    private sealed class Fixture
    {
        public readonly Guid Session=Guid.NewGuid();
        public DateTimeOffset Now=new(2026,12,22,12,0,0,TimeSpan.Zero);
        public ImmutableDictionary<Type,IModuleState> Modules;
        public readonly LocalBlackCrowExecutor Executor;
        public readonly Inner Backend;
        public Fixture(LocalBlackCrowRules? rules=null)
        {
            var character=new LocalCharacter(1,0,"CROW",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
            var account=new LocalAccountSnapshot("local",Session,1,LocalEntryPhase.TownReady,[character],character);
            Modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account)
                .Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=2});
            Backend=new(account);
            Executor=new(rules??Rules,Backend,()=>Now,()=>12);
        }
        public LocalBlackCrowState State=>(LocalBlackCrowState)Modules[typeof(LocalBlackCrowState)];
        public LocalDungeonState Run=>(LocalDungeonState)Modules[typeof(LocalDungeonState)];
        public void Set(IModuleState state)=>Modules=Modules.SetItem(state.GetType(),state);
        public async Task<IModuleOutcome> Submit(SessionCommand command)
        {
            var effect=await Executor.ExecuteAsync(command,new(Session,new SessionSnapshot(true,0,null,Modules)),CancellationToken.None);
            var outcome=effect.Outcome!;
            foreach(var change in outcome.StateChanges)Set(change);
            return outcome;
        }
        public async Task<LocalBlackCrowOutcome> Crow(SessionCommand command)=>(LocalBlackCrowOutcome)await Submit(command);
        public async Task Started()
        {
            Check.Equal("Created",(await Crow(new LocalBlackCrowCreateCommand(6))).Status);
            Check.Equal("Started",(await Crow(new LocalBlackCrowStartCommand())).Status);
            Set(Run with {Phase=LocalDungeonPhase.Ready});
        }
    }
    // 只模拟原执行器的提交结果：复活保留副本，回城清空副本。
    private sealed class Inner(LocalAccountSnapshot account):ICommandExecutor
    {
        public bool Commit=true;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var run=context.Snapshot.Get<LocalDungeonState>()!;
            var status=!Commit?LocalRevivalStatus.Rejected:command is LocalCoinRevivalCommand?LocalRevivalStatus.Revived:LocalRevivalStatus.Returned;
            return ValueTask.FromResult(new CommandEffect("LocalRevival",new LocalRevivalOutcome(status,account,new LocalAssetsSnapshot(context.SessionId,1,1,0,[]),
                status==LocalRevivalStatus.Returned?LocalDungeonState.Empty:run,Apply:Commit)));
        }
    }

    private static LocalDungeonDefinition Dungeon()
    {
        LocalDungeonRoom Room(byte x,byte y,uint map,params uint[] codes)=>new(x,y,map,[..codes.Select((c,i)=>new LocalDungeonMonster(c,100,3))]);
        LocalDungeonRoom[] rooms=[Room(3,0,1,50),Room(4,0,100,50),Room(6,0,2,900,50),Room(8,2,300,50),Room(14,1,3,50)];
        return new(LocalBlackCrowRules.DungeonId,100,2,0,0,rooms[0]){Rooms=[..rooms],ResourceHash=new('A',64),
            Warps=[new(3,0,4,0),new(4,0,6,0)],EntryFatigueCost=0,RoomFatigueCost=0};
    }
    private static readonly LocalBlackCrowRules Rules=new(Dungeon(),2,[100u,300u],[900u],200,109070023,300,
        [new(109070020,10,2),new(109070021,30,2),new(109070023,0,2)]);

    private static async Task Members()
    {
        using var resources=new Serve100.Infrastructure.Resources.PvfResourceProvider(
            Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var actual=Serve100.Infrastructure.Resources.LocalBlackCrowCatalog.Load(resources)!;
        Check.Equal((LocalBlackCrowRules.DungeonId,LocalBlackCrowRules.SingleMode),(actual.Dungeon.Id,actual.Mode));
        Check.Equal((LocalBlackCrowRules.PartyDungeonId,LocalBlackCrowRules.PartyMode),(actual.Party!.Dungeon.Id,actual.Party.Mode));
        Check.True(actual.For(1) is null&&actual.For(0)==actual.Party);
        foreach(var (mode,id,fix) in new (ushort,uint,uint)[]{(2,100000526,100003035),(5,100000527,100003067)})
        {
            var linear=actual.For(mode)??throw new InvalidDataException($"Missing Black Purgatory mode {mode}");
            Check.Equal(1,linear.Alternates.Length);
            for(int index=0;index<2;index++)
            {
                var maze=linear.Maze(index);
                Check.Equal((id,11,0,0,10,0),(maze.Dungeon.Id,maze.Dungeon.Rooms.Length,(int)maze.Dungeon.Start.X,
                    (int)maze.Dungeon.Start.Y,(int)maze.Dungeon.BossX,(int)maze.Dungeon.BossY));
                Check.True(maze.Linear&&maze.Dungeon.Warps.IsEmpty&&maze.DarkMaps.IsEmpty&&maze.SelectApc==0&&maze.SelectMap==0);
                Check.Equal(fix+16u*(uint)index,maze.FixMap);
                Check.Equal(50,maze.FixApcs.Single(a=>a.Code==109070023).Weight);
                Check.Equal(5,maze.Cards[0].Cards.Length);
            }
            var solo=new Fixture(actual);
            Check.Equal("Created",(await solo.Crow(new LocalBlackCrowCreateCommand(mode))).Status);
            Check.Equal("Started",(await solo.Crow(new LocalBlackCrowStartCommand())).Status);
            Check.Equal(id,solo.Run.Definition!.Id);
            var map=linear.Maze(solo.State.MazeIndex);
            var room=map.Dungeon.Rooms.Single(r=>r.MapId==map.FixMap);
            solo.Set(solo.Run with {Phase=LocalDungeonPhase.Ready,Room=room,ClearedRooms=ImmutableHashSet.Create((room.X,room.Y))});
            Check.Equal(solo.State.FixApc!.Code,solo.State.Board(map,solo.Run).Rescued.Single().Code);
            Check.Equal("NoReset",(await solo.Crow(new LocalBlackCrowResetSkillsCommand())).Reason);
        }
        foreach(var mode in new[]{actual,actual.Party!})
        {
            Check.Equal(2,mode.Alternates.Length);
            foreach(var maze in mode.Alternates.Prepend(mode))
            {
                Check.Equal(mode.Mode==6?(3,0):(0,1),((int)maze.Dungeon.Start.X,(int)maze.Dungeon.Start.Y));
                Check.Equal(3,maze.Dungeon.Rooms.SelectMany(r=>r.Monsters).Count(m=>m.Code is 109012125 or 109012126&&!m.BlocksRoom));
                Check.Equal(3,maze.DarkMaps.Count);
                Check.Equal(3,maze.Dungeon.Rooms.Count(r=>maze.DarkMaps.Contains(r.MapId)&&r.Monsters.Any(m=>maze.Knights.Contains(m.Code))));
                Check.Equal(15000,maze.FixApcs.Single(a=>a.Code==109070021).CooldownMs);
                Check.Equal(60000,maze.FixApcs.Single(a=>a.Code==109070023).CooldownMs);
            }
            Check.Equal("5,5,6,6,7",string.Join(',',mode.Cards.Select(deck=>deck.Cards.Length)));
            Check.Equal("137,192,206,220,220",string.Join(',',mode.Cards.Select(deck=>deck.RollCards(()=>0).First().Count)));
            Check.Equal(10320234u,mode.Cards[4].RollCards(()=>9999).Last().Item);
        }

        var leader=new Fixture(actual);var member=new Fixture(actual);
        Check.Equal("Created",(await leader.Crow(new LocalBlackCrowCreateCommand(0))).Status);
        Check.Equal("Started",(await leader.Crow(new LocalBlackCrowStartCommand())).Status);
        Check.Equal(LocalBlackCrowRules.PartyDungeonId,leader.Run.Definition!.Id);
        Check.Equal("Ready",(await member.Crow(new LocalBlackCrowFollowCommand(leader.State,null))).Status);
        member.Modules=member.Modules.Remove(typeof(LocalBlackCrowState));
        Check.Equal("Started",(await member.Crow(new LocalBlackCrowFollowCommand(leader.State,new(leader.Run,2,[1,2])))).Status);
        Check.Equal((leader.Run.Seed,(byte)2),(member.Run.Seed,member.Run.PartyMemberCount));
        Check.Equal(leader.State.StartedAtUnixMilliseconds,member.State.StartedAtUnixMilliseconds);
        Check.True(member.Run.RunId!=leader.Run.RunId&&member.State.ActiveRun==member.Run.RunId);
    }

    private static async Task Flow()
    {
        var f=new Fixture();
        Check.Equal("NoParty",(await f.Crow(new LocalBlackCrowStartCommand())).Reason!);
        Check.Equal("Mode",(await f.Crow(new LocalBlackCrowCreateCommand(0))).Reason!);
        await f.Started();
        Check.Equal(109070021u,f.State.FixApc!.Code);
        Check.Equal((byte)3,f.Run.Room!.X);
        Check.Equal("ChallengeActive",(await f.Crow(new LocalBlackCrowStartCommand())).Reason!);
        Check.Equal("Scene",(await f.Crow(new LocalBlackCrowCreateCommand(6))).Reason!);

        // 清掉暗黑骑士图、追随者图和固定 APC 图，停在 APC 房间。
        var rescue=Rules.Dungeon.Rooms.Single(r=>r.MapId==300);
        f.Set(f.Run with {Room=rescue,ClearedRooms=[((byte)3,(byte)0),((byte)4,(byte)0),((byte)6,(byte)0),((byte)8,(byte)2)]});
        var board=f.State.Board(Rules,f.Run);
        Check.Equal(2,board.DarkKnights);Check.Equal(1,board.Followers);
        Check.Equal(new LocalBlackCrowApcRow(1,109070021,0,2),board.Current!);
        // 行按玩家场景编号存；清过可选图后不被固定图替换，队友可领第二位 APC。
        Check.Equal((ushort)7,(f.State with {CharacterId=7}).Board(Rules,f.Run).Rescued.Single().Uid);
        Check.Equal(109070023u,f.State.Board(Rules with {SelectMap=100},f.Run).Rescued.Single().Code);
        var team=f.Run with {PartyActors=[1,2,3]};
        var second=f.State with {Mode=0,CharacterId=2};
        Check.Equal(109070021u,second.Board(Rules with {SelectMap=100},team).Rescued.Single().Code);
        Check.True((second with {CharacterId=3}).Board(Rules with {SelectMap=100},team).Rescued.IsEmpty);

        // 召唤两次用完，第三次拒绝；用过后不再给“当前项”，否则客户端会把次数重置成满。
        Check.Bytes(Convert.FromHexString("01C54680060100000000"[..18]),LocalBlackCrowPackets.ApcUsed(109070021,1));
        foreach(int used in new[]{1,2})
        {
            Check.Equal("ApcUsed",(await f.Crow(new LocalBlackCrowUseApcCommand())).Status);
            Check.Equal(used,f.State.Board(Rules,f.Run).Rescued.Single().Used);
            Check.True(f.State.Board(Rules,f.Run).Current is null);
        }
        Check.Equal("NoApc",(await f.Crow(new LocalBlackCrowUseApcCommand())).Reason!);

        f.Now=f.Now.AddSeconds(100);
        var before=f.Run;
        Check.True(((LocalRevivalOutcome)await f.Submit(new LocalDungeonReturnCommand())).BlackCrow is not null);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
        Check.Equal((byte)1,f.State.Leaves);Check.Equal((int)f.Now.ToUnixTimeSeconds(),f.State.LeftAtUnixSeconds);
        var parked=LocalBlackCrowModule.Progress(f.State,Rules,f.Run,f.Now);
        Check.Equal((byte)2,parked[0]);Check.Equal((byte)100,parked[6]);Check.Equal((byte)2,parked[10]);
        Check.True(f.State.Board(Rules,f.Run).Current is null);

        Check.Equal("Selected",(await f.Crow(new LocalBlackCrowSelectCommand())).Status);
        Check.Equal("Resumed",(await f.Crow(new LocalBlackCrowResumeCommand())).Status);
        Check.Equal(rescue,f.Run.Room!);Check.Equal(before.Seed,f.Run.Seed);Check.True(before.RunId!=f.Run.RunId);
        Check.Equal(4,f.Run.ClearedRooms.Count);Check.Equal(before.StartedAtTimestamp,f.Run.StartedAtTimestamp);
        Check.Equal("NoRetainedRun",(await f.Crow(new LocalBlackCrowResumeCommand())).Reason!);

        Check.Equal("NotCleared",(await f.Crow(new LocalBlackCrowClearedCommand())).Reason!);
        f.Now=f.Now.AddSeconds(50);
        f.Set(f.Run with {Phase=LocalDungeonPhase.Ready,DungeonCleared=true});
        Check.Equal(150000,(await f.Crow(new LocalBlackCrowClearedCommand())).State!.ClearMilliseconds);
        Check.Equal("Phase",(await f.Crow(new LocalBlackCrowSettledCommand())).Reason!);
        Check.Equal("MovieClosed",(await f.Crow(new LocalBlackCrowMovieClosedCommand())).Status);
        Check.Equal("Settled",(await f.Crow(new LocalBlackCrowSettledCommand())).Status);
        Check.Equal((byte)4,LocalBlackCrowModule.Progress(f.State,Rules,f.Run,f.Now)[0]);
        Check.Equal("Phase",(await f.Crow(new LocalBlackCrowCloseCommand())).Reason!);
        f.Set(LocalDungeonState.Empty);
        Check.Equal("Closed",(await f.Crow(new LocalBlackCrowCloseCommand())).Status);
        Check.True(!f.State.Active);
    }

    private static async Task Coins()
    {
        var f=new Fixture();await f.Started();
        LocalCoinRevivalCommand coin=(LocalCoinRevivalCommand)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(LocalCoinRevivalCommand));
        f.Backend.Commit=false;await f.Submit(coin);Check.Equal(0,f.State.CoinsUsed);
        f.Backend.Commit=true;
        await f.Submit(coin);await f.Submit(coin);Check.Equal(2,f.State.CoinsUsed);
        Check.Equal(LocalRevivalStatus.Rejected,((LocalRevivalOutcome)await f.Submit(coin)).Result);
        Check.Equal(2,f.State.CoinsUsed);
    }

    private static async Task Expiry()
    {
        var f=new Fixture();await f.Started();
        var first=f.Run.RunId;
        f.Now=f.Now.AddMilliseconds(1499999);
        Check.True(!f.State.Expired(f.Now));
        Check.Equal("StaleTimeout",(await f.Crow(new LocalBlackCrowTimeoutCommand(first))).Reason!);
        await f.Submit(new LocalDungeonReturnCommand());
        await f.Crow(new LocalBlackCrowResumeCommand());
        Check.Equal(LocalDungeonPhase.Loading,f.Run.Phase);
        Check.Equal(first,f.State.Challenge);
        f.Now=f.Now.AddMilliseconds(1);
        Check.True(f.State.Expired(f.Now));
        Check.Equal("StaleTimeout",(await f.Crow(new LocalBlackCrowTimeoutCommand(first))).Reason!);
        f.Backend.Commit=false;
        await f.Submit(new LocalBlackCrowTimeoutCommand(f.Run.RunId));Check.True(f.State.Active);
        f.Backend.Commit=true;
        await f.Submit(new LocalBlackCrowTimeoutCommand(f.Run.RunId));
        Check.True(!f.State.Active&&f.State.Parked is null&&f.Run.Phase==LocalDungeonPhase.Idle);
        await f.Started();
        await f.Submit(new LocalDungeonReturnCommand());
        f.Now=f.Now.AddSeconds(1500);
        Check.True(!(await f.Crow(new LocalBlackCrowSelectCommand())).Accepted);
        Check.True(!(await f.Crow(new LocalBlackCrowResumeCommand())).Accepted);
        Check.Equal("Expired",(await f.Crow(new LocalBlackCrowTimeoutCommand(f.State.ActiveRun))).Status);
        Check.True(!f.State.Active&&f.State.Parked is null);
    }

    private static async Task Helpers()
    {
        var f=new Fixture(Rules with {FixApcs=[new(109070021,100,2,15000)]});
        await f.Started();
        Check.Equal("NoReset",(await f.Crow(new LocalBlackCrowResetSkillsCommand())).Reason!);
        var room=new LocalDungeonRoom(10,1,55,[]);
        var early=new Fixture();
        await early.Started();
        early.Set(early.Run with {Room=room with {Monsters=Rules.Dungeon.Start.Monsters}});
        Check.True(early.Run.ClearedRooms.IsEmpty&&!early.Run.Room!.Monsters.IsEmpty);
        Check.Equal("SkillsReset",(await early.Crow(new LocalBlackCrowResetSkillsCommand())).Status);
        early.Set(early.Run with {ClearedRooms=[(10,1)]});
        Check.Equal("NoReset",(await early.Crow(new LocalBlackCrowResetSkillsCommand())).Reason!);
        f.Set(f.Run with {Room=room,ClearedRooms=[(8,2),(10,1)]});
        Check.Equal("SkillsReset",(await f.Crow(new LocalBlackCrowResetSkillsCommand())).Status);
        Check.Equal("NoReset",(await f.Crow(new LocalBlackCrowResetSkillsCommand())).Reason!);
        Check.Equal("ApcUsed",(await f.Crow(new LocalBlackCrowUseApcCommand())).Status);
        f.Now=f.Now.AddMilliseconds(14999);
        Check.Equal("Cooldown",(await f.Crow(new LocalBlackCrowUseApcCommand())).Reason!);
        f.Now=f.Now.AddMilliseconds(1);
        Check.Equal("ApcUsed",(await f.Crow(new LocalBlackCrowUseApcCommand())).Status);
        var g=new Fixture(Rules with {SelectMap=100});
        await g.Started();
        g.Set(g.Run with {ClearedRooms=[(4,0)]});
        Check.Equal("NoTarget",(await g.Crow(new LocalBlackCrowUseApcCommand())).Reason!);
        g.Set(g.Run with {Room=Rules.Dungeon.Rooms.Single(r=>r.MapId==2)});
        Check.Equal("ApcUsed",(await g.Crow(new LocalBlackCrowUseApcCommand())).Status);
        g.Set(g.Run with {DeadActors=[LocalDungeonNavigation.ActorBase(g.Run)]});
        Check.Equal("NoTarget",(await g.Crow(new LocalBlackCrowUseApcCommand())).Reason!);
    }

    private static async Task Ledger()
    {
        using var resources=new Serve100.Infrastructure.Resources.PvfResourceProvider(
            Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var templates=new Serve100.Infrastructure.Resources.LocalPvfItemTemplates(resources);
        var rules=Serve100.Infrastructure.Resources.LocalBlackCrowCatalog.Load(resources,templates)!;
        var store=new Serve100.Infrastructure.Storage.SqliteStateStore(Path.Combine(Program.Work,"crow-"+Guid.NewGuid().ToString("N")+".sqlite"));
        await store.InitializeLocalEntryAsync(default);
        var now=new DateTimeOffset(2026,12,24,12,0,0,TimeSpan.FromHours(8));
        await using var session=new GameSession(8,new EvildomWarTests.Seed(new LocalBlackCrowExecutor(rules,
            new LocalEntryExecutor(store,new EvildomWarTests.RewardCharacters()),()=>now,()=>0,store,templates)));
        await session.SubmitAsync(new LocalLoginCommand());await session.SubmitAsync(new LocalListCommand());
        await session.SubmitAsync(new LocalCreateCommand(0,"黑鸦奖励"));
        foreach(SessionCommand command in new SessionCommand[]{new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()})
            await session.SubmitAsync(command);
        LocalAccountSnapshot Account()=>session.Snapshot.Get<LocalAccountSnapshot>()!;
        async Task Seed(IModuleState state)=>await session.SubmitAsync(new EvildomWarTests.SeedCommand(state));
        async Task<LocalBlackCrowOutcome> Send(SessionCommand command)=>(LocalBlackCrowOutcome)(await session.SubmitAsync(command)).Outcome!;
        async Task<LocalBlackCrowOutcome> Start()
        {
            var a=Account();
            await Seed(LocalDungeonState.Empty);
            await Seed(new LocalBlackCrowState(a.OwnerGuid,a.Epoch,a.Selected!.Id,
                session.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0,LocalBlackCrowPhase.Recruiting));
            return await Send(new LocalBlackCrowStartCommand());
        }
        ushort full=Account().Selected!.Gameplay.Progression.Fatigue;
        var first=await Start();Check.Equal("Started",first.Status);
        Check.Equal(full,Account().Selected!.Gameplay.Progression.Fatigue);
        var run=first.Entry!.Run;
        await Seed(run with {Phase=LocalDungeonPhase.Ready,DungeonCleared=true,ClearedRooms=run.Definition!.Rooms
            .Where(r=>rules.DarkMaps.Contains(r.MapId)).Take(2).Select(r=>(r.X,r.Y)).ToImmutableHashSet()});
        Check.Equal("Cleared",(await Send(new LocalBlackCrowClearedCommand())).Status);
        Check.Equal("MovieClosed",(await Send(new LocalBlackCrowMovieClosedCommand())).Status);
        Check.Equal("Phase",(await Send(new LocalBlackCrowRewardCommand())).Reason!);
        await Seed(new LocalDungeonSettlementState(run.Owner,run.Epoch,run.CharacterId,run.RunId,run.ActorFirst));
        var reward=await Send(new LocalBlackCrowRewardCommand());
        Check.Equal("Rewarded",reward.Status);
        Check.Equal(206u,reward.State!.Rewards[0].Count);
        var again=await Send(new LocalBlackCrowRewardCommand());
        Check.True(again.Assets is null);
        var saved=await store.ReadAssetsAsync(Account(),default);
        Check.Equal(new LocalBlackCrowCounts(0,1,0),LocalBlackCrowCounts.Read(saved,now));
        Check.Equal(206u,saved.Items.Single(i=>i.Template.TemplateId==10319615).Count);
        Check.Equal("DailyLimit",(await Start()).Reason!);
        Check.True(LocalBlackCrowCounts.PlanClear(rules.Cards[0],Account(),saved,first.State!.Challenge,templates,()=>0,now.AddDays(7)) is null);
        now=now.AddDays(1);
        var second=await Start();Check.Equal("Started",second.Status);
        run=second.Entry!.Run;
        await Seed(run with {Phase=LocalDungeonPhase.Ready,DungeonCleared=true,ClearedRooms=run.Definition!.Rooms
            .Where(r=>rules.DarkMaps.Contains(r.MapId)).Take(2).Select(r=>(r.X,r.Y)).ToImmutableHashSet()});
        Check.Equal("Cleared",(await Send(new LocalBlackCrowClearedCommand())).Status);
        Check.Equal("MovieClosed",(await Send(new LocalBlackCrowMovieClosedCommand())).Status);
        await Seed(new LocalDungeonSettlementState(run.Owner,run.Epoch,run.CharacterId,run.RunId,run.ActorFirst));
        Check.Equal("Rewarded",(await Send(new LocalBlackCrowRewardCommand())).Status);
        saved=await store.ReadAssetsAsync(Account(),default);
        Check.Equal(new LocalBlackCrowCounts(0,0,0),LocalBlackCrowCounts.Read(saved,now));
        // PVF 黑鸦周翻牌奖励 1 次：次日第二场只算周入场，不再发第二份翻牌奖励。
        Check.Equal(206u,saved.Items.Single(i=>i.Template.TemplateId==10319615).Count);
        now=now.AddDays(1);
        Check.Equal("WeeklyLimit",(await Start()).Reason!);
        Check.Equal(new LocalBlackCrowCounts(1,2,1),LocalBlackCrowCounts.Read(await store.ReadAssetsAsync(Account(),default),now.AddDays(5)));
    }

    private sealed class Other:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("Other"));
    }
    private sealed class NoDaily:ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>0;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot a,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)=>null;
    }
    private static async Task Tickets()
    {
        using var resources=new Serve100.Infrastructure.Resources.PvfResourceProvider(
            Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var templates=new Serve100.Infrastructure.Resources.LocalPvfItemTemplates(resources);
        var rules=Serve100.Infrastructure.Resources.LocalBlackCrowCatalog.Load(resources,templates)!;
        foreach(var (ticket,action) in new (uint,uint)[]{(10319668,282),(10319669,283),(490709260,198)})
        {
            var f=await QuestCinematicTests.Fixture.Create("crow-ticket");
            var now=DateTimeOffset.UtcNow;
            var counts=new LocalDungeonSpecialRewardCountExecutor(f.Store,new NoDaily(),new FoundationExecutor(),blackCrow:rules);
            await using var owner=new GameSession(8,new EvildomWarTests.Seed(new LocalBlackCrowExecutor(rules,counts,()=>now,store:f.Store)));
            await f.Reconnect(owner.Id);
            var template=templates.Get(ticket)!;Check.True(template.WeeklyDeletionDay==4);
            uint quantity=ticket==490709260?2u:1u;
            var key=Guid.NewGuid();
            var plan=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(template,quantity,now)],new(),
                new(LocalBlackCrowCounts.EntryKey(key,now),"mode=6","admitted"),preferQuickSlots:false);
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,plan,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var slot=f.Assets.Items.Single(i=>i.Template.TemplateId==ticket).Slot;
            var request=new LocalBlackCrowTicketCommand(88,slot,action);
            if(ticket!=10319668)
                Check.Throws<InvalidDataException>(()=>LocalBlackCrowCounts.PlanTicket(f.Account,f.Assets,request,now));
            var card=LocalBlackCrowCounts.PlanClear(rules.Cards[0],f.Account,f.Assets,key,templates,()=>0,now)!.Value;
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,card.Character,card.Next,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            foreach(var module in new IModuleState[]{f.Account,f.Assets,new LocalChannelState(LocalChannelKind.Town)})
                await owner.SubmitAsync(new EvildomWarTests.SeedCommand(module));
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(raw,_)=>{
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){ChannelId=LocalBlackCrowModule.ChannelId};
            var route=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,507);
            var potion=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,44);
            var registry=new RouteRegistry(LocalBlackCrowModule.Routes([new(route,new Other()),new(potion,new Other())],()=>rules));
            Check.True(registry.TryGet(potion,out var ordinary)&&ordinary is Other);
            Check.True(registry.TryGet(route,out var handler));
            async Task<RouteResult> Use(uint tag,ushort position)
            {
                frames.Clear();
                var body=new PacketWriter(19).U16(position).U8(0).U32(0).U32(tag).U32(0).U32(0).Bytes();
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,88,body);
                return await handler.HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default);
            }
            foreach(uint other in new uint[]{196,199,263,264})Check.Equal("Other",(await Use(other,slot)).Outcome);
            Check.Equal("LocalBlackCrowTicketRejected",(await Use(action==282?283u:282u,slot)).Outcome);
            Check.Equal(action==198?"Other":"LocalBlackCrowTicketRejected",(await Use(action,(ushort)(slot+1))).Outcome);
            Check.Equal("LocalBlackCrowTicketRestored",(await Use(action,slot)).Outcome);
            Check.Equal("507,13,537,537,537,537,1734",string.Join(',',frames.Select(p=>p.Opcode)));
            Check.Bytes(LocalQuestTicketPackets.Accepted(new(slot,0,0,action,0,0)),frames[0].Body);
            var saved=await f.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
            Check.Equal(quantity-1,saved.Items.SingleOrDefault(i=>i.Template.TemplateId==ticket)?.Count??0);
            var actual=LocalBlackCrowCounts.Read(saved,now);
            Check.Equal(ticket switch {10319668=>new LocalBlackCrowCounts(1,2,1),10319669=>new(1,2,1),_=>new(0,1,1)},actual);
            Check.Bytes(LocalDungeonSpecialRewardPackets.Remaining(LocalBlackCrowCounts.Dungeons.Select(d=>(d,actual.RewardRemaining)).ToArray()),frames[^1].Body);
            Check.Equal("Replay",(await Use(action,slot)).Detail);
            Check.True(LocalBlackCrowCounts.PlanClear(rules.Cards[0],owner.Snapshot.Get<LocalAccountSnapshot>()!,saved,key,templates,()=>0,now) is null);
        }
    }

    private sealed class NarrowBag:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)=>PotionTests.Template(template) with {FirstBagSlot=121,LastBagSlot=121};
    }
    private static async Task Mail()
    {
        var f=await QuestCinematicTests.Fixture.Create("crow-mail");
        var now=DateTimeOffset.UtcNow;
        var id=Guid.NewGuid();
        var admission=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(),
            new(LocalBlackCrowCounts.EntryKey(id,now),"mode=6","admitted"));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,admission,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var deck=new LocalExileRewards(1,1,0,[new(1,[new(1,[new(10001,1,4)]),new(1,[new(10002,1,2)])])],[],[],PotionTests.Hash);
        var prize=LocalBlackCrowCounts.PlanClear(deck,f.Account,f.Assets,id,new NarrowBag(),()=>0,now)!.Value;
        Check.True(prize.MailId!=0);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,prize.Character,prize.Next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var mail=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==prize.MailId);
        Check.Equal(2,mail.Attachments.Length);
        Check.True(f.Assets.Items.All(i=>i.Template.TemplateId is not (10001 or 10002)));
        Check.Equal(new LocalBlackCrowCounts(0,1,0),LocalBlackCrowCounts.Read(f.Assets,now));
        Check.True(LocalBlackCrowCounts.PlanClear(deck,f.Account,f.Assets,id,new NarrowBag(),()=>0,now) is null);
    }

    private static Task Warps()
    {
        const string text="[warp map condition]\n[source grid pos]\n3 0\n[dest grid pos]\n4 0\n[source grid pos]\n4 0\n[dest grid pos]\n6 0\n[/warp map condition]";
        var warps=Serve100.Infrastructure.Resources.LocalBlackCrowCatalog.Warps(text,Dungeon());
        Check.Equal("3,0>4,0 4,0>6,0",string.Join(' ',warps.Select(w=>$"{w.SourceX},{w.SourceY}>{w.DestinationX},{w.DestinationY}")));
        Check.Throws<InvalidDataException>(()=>Serve100.Infrastructure.Resources.LocalBlackCrowCatalog.Warps(text.Replace("6 0","9 9"),Dungeon()));
        return Task.CompletedTask;
    }

    private static Task Weights()
    {
        Check.Equal(109070020u,Rules.Pick(9).Code);Check.Equal(109070021u,Rules.Pick(10).Code);
        Check.Equal(109070021u,Rules.Pick(39).Code);Check.Equal(109070020u,Rules.Pick(40).Code);
        return Task.CompletedTask;
    }
}
