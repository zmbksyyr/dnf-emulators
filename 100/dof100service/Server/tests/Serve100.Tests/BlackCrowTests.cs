using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BlackCrowTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("BlackCrow N2002 matches the captured clear and resume frames byte for byte",ProgressVector);
        yield return("BlackCrow N2003/N2004/N2005 and S1853 match the captured bodies",FixedVectors);
        yield return("BlackCrow run parks on leave, resumes the same room and settles after the movie",Flow);
        yield return("BlackCrow party mode follows the leader but keeps each member's own revivals",Members);
        yield return("BlackCrow coin revivals stop at the resource limit and only count committed ones",Coins);
        yield return("BlackCrow warp edges allow only listed jumps",Warps);
        yield return("BlackCrow follow-up APC draw follows the resource weights",Weights);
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
        // 行按玩家场景编号存；清过可选图后换成可选 APC，仍只有一行。
        Check.Equal((ushort)7,(f.State with {CharacterId=7}).Board(Rules,f.Run).Rescued.Single().Uid);
        Check.Equal(109070023u,f.State.Board(Rules with {SelectMap=100},f.Run).Rescued.Single().Code);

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
