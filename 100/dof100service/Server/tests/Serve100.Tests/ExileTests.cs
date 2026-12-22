using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ExileTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Exile N1948 keeps state, subtype, seconds, result and five kind/role/state rows",SnapshotVector);
        yield return("Exile N1947 and C1816 keep the native fixed bodies",FixedVectors);
        yield return("Exile gate role opens kind1, kind1 opens the final, final waits for the movie",Flow);
        yield return("Exile entry rules come from the matching mode block",EntryRules);
        yield return("Exile start charges fatigue and one entry in a single commit and stops at the daily, weekly and fatigue limits",Admission);
        yield return("Exile member joins the leader's run and follows into the same map with an own run",Members);
        yield return("Exile node left without a clear is released and can be selected again",Released);
    }

    private static Task SnapshotVector()
    {
        Check.Bytes(new byte[14],LocalExilePackets.Snapshot(0,0,0,0,[]));
        var body=LocalExilePackets.Snapshot(2,0,2995,0,[new(100000377,0,1,2),new(100000490,0,0,1),new(100000379,0,2,0),new(100000380,1,0,0),new(100000381,2,0,0)]);
        Check.Equal(49,body.Length);
        Check.Bytes(Convert.FromHexString("0200B30B0000"+"00000000"+"05000000"+"79E2F505000102"+"EAE2F505000001"+"7BE2F505000200"+"7CE2F505010000"+"7DE2F505020000"),body);
        Check.Throws<ProtocolException>(()=>LocalExilePackets.Snapshot(2,0,-1,0,[]));
        return Task.CompletedTask;
    }

    private static Task FixedVectors()
    {
        Check.Bytes([0,0,0],LocalExilePackets.Counts(0,0));
        Check.Bytes([1,2,0],LocalExilePackets.Counts(1,2));
        LocalExilePackets.ReadStart([]);
        Check.Throws<ProtocolException>(()=>LocalExilePackets.ReadStart([1]));
        Check.Bytes([1],LocalExilePackets.Accepted());
        Check.Bytes([0,0,0],LocalExilePackets.Rejected());
        return Task.CompletedTask;
    }

    private sealed class Fixture
    {
        public readonly Guid Session=Guid.NewGuid();
        public DateTimeOffset Now=new(2026,12,22,12,0,0,TimeSpan.Zero);
        public ImmutableDictionary<Type,IModuleState> Modules;
        public readonly LocalExileExecutor Executor;
        public readonly LocalExileRules Rules;
        public Fixture()
        {
            var character=new LocalCharacter(1,0,"EXILE",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
            var account=new LocalAccountSnapshot("local",Session,1,LocalEntryPhase.TownReady,[character],character);
            Modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account)
                .Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=2});
            LocalDungeonDefinition Node(uint id)
            {
                var room=new LocalDungeonRoom(0,0,900,[new(11,100,3)]);
                return new LocalDungeonDefinition(id,100,0,0,0,room){Rooms=[room],ResourceHash=new('A',64),EntryFatigueCost=0,RoomFatigueCost=0};
            }
            var mode=new LocalExileMode(6,1,100,100000381,[Node(100002664),Node(100002665),Node(100002666),Node(100002667),Node(100002668)],new(3600,30,1,2));
            uint draw=0x9E3779B9;
            Rules=new(ImmutableDictionary<ushort,LocalExileMode>.Empty.Add(6,mode));
            Executor=new LocalExileExecutor(Rules,new Unused(),()=>Now,()=>draw++);
        }
        public LocalExileState State=>(LocalExileState)Modules[typeof(LocalExileState)];
        public LocalDungeonState? Run=>Modules.GetValueOrDefault(typeof(LocalDungeonState)) as LocalDungeonState;
        public async Task<LocalExileOutcome> Submit(SessionCommand command)
        {
            var effect=await Executor.ExecuteAsync(command,new(Session,new SessionSnapshot(true,0,null,Modules)),CancellationToken.None);
            var outcome=(LocalExileOutcome)effect.Outcome!;
            foreach(var change in outcome.StateChanges)Modules=Modules.SetItem(change.GetType(),change);
            return outcome;
        }
        public async Task Running()
        {
            Check.Equal("Created",(await Submit(new LocalExileCreateCommand(6,1))).Status);
            Check.Equal("Started",(await Submit(new LocalExileStartCommand())).Status);
            Now=Now.AddSeconds(LocalExileRules.CountdownSeconds+1);
            Check.Equal(LocalExilePhase.Running,(await Submit(new LocalExileTickCommand())).State!.Phase);
        }
        public async Task ClearNode(uint dungeon,bool final=false)
        {
            Check.Equal("Entered",(await Submit(new LocalExileEnterCommand(dungeon))).Status);
            Modules=Modules.SetItem(typeof(LocalDungeonState),Run! with {Phase=LocalDungeonPhase.Ready,DungeonCleared=true});
            var cleared=await Submit(new LocalExileClearedCommand());
            Check.Equal("NodeCleared",cleared.Status);Check.Equal(final,cleared.FinalCleared);
            Modules=Modules.SetItem(typeof(LocalDungeonState),LocalDungeonState.Empty);
        }
    }
    private const string Cos="[movie time] 67\n[dungeon table]\n\t[dungeon]\n\t\t[type] 0\n\t\t[play time] 1800\n\t\t[need fatigue] 20\n"
        +"\t\t[limit daily enter count] 3\n\t\t[limit weekly enter count] 4\n\t[/dungeon]\n\t[dungeon]\n\t\t[type] 6\t\n\t\t[play time] 3600\t\n"
        +"\t\t[need fatigue] 30\n\t\t[limit daily enter count] 1\n\t\t[limit weekly enter count] 2\n\t[/dungeon]\n[/dungeon table]\n";
    private static Task EntryRules()
    {
        Check.Equal(new LocalExileEntryRule(1800,20,3,4),Serve100.Infrastructure.Resources.LocalExileCatalog.ParseEntry(Cos,0));
        Check.Equal(new LocalExileEntryRule(3600,30,1,2),Serve100.Infrastructure.Resources.LocalExileCatalog.ParseEntry(Cos,6));
        Check.Throws<InvalidDataException>(()=>Serve100.Infrastructure.Resources.LocalExileCatalog.ParseEntry(Cos,2));
        return Task.CompletedTask;
    }

    private static async Task Admission()
    {
        var store=new Serve100.Infrastructure.Storage.SqliteStateStore(Path.Combine(Program.Work,"exile-"+Guid.NewGuid().ToString("N")+".sqlite"));
        await store.InitializeLocalEntryAsync(default);
        // 2026-12-24 是周四（新一周第一天）：连用两天后再跨到下周四。
        var now=new DateTimeOffset(2026,12,24,12,0,0,TimeSpan.FromHours(8));
        var rules=new Fixture().Rules;
        await using var session=new GameSession(8,new EvildomWarTests.Seed(new LocalExileExecutor(rules,
            new LocalEntryExecutor(store,new ReadyCharacters()),()=>now,()=>0x9E3779B9,store)));
        await session.SubmitAsync(new LocalLoginCommand());await session.SubmitAsync(new LocalListCommand());
        await session.SubmitAsync(new LocalCreateCommand(0,"流放验收"));
        foreach(SessionCommand command in new SessionCommand[]{new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()})await session.SubmitAsync(command);
        LocalAccountSnapshot Account()=>session.Snapshot.Get<LocalAccountSnapshot>()!;
        ushort Fatigue()=>Account().Selected!.Gameplay.Progression.Fatigue;
        async Task<LocalExileOutcome> Start(ushort fatigue)
        {
            var before=Account();
            await session.SubmitAsync(new EvildomWarTests.SeedCommand(new LocalExileState(before.OwnerGuid,before.Epoch,before.Selected!.Id,
                session.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0,6,LocalExilePhase.Recruiting,
                rules.Modes[6].Nodes.Select((n,i)=>new LocalExileNode(n.Id,LocalExileRules.Kinds[i],0)).ToImmutableArray())
                {Rule=new(3600,fatigue,1,2)}));
            return (LocalExileOutcome)(await session.SubmitAsync(new LocalExileStartCommand())).Outcome!;
        }
        ushort full=Fatigue();
        // 疲劳不够：不开始、不扣疲劳、不记次数。
        var poor=await Start((ushort)(full+1));
        Check.Equal("Rejected/Fatigue",poor.Status+"/"+poor.Reason);Check.Equal(full,Fatigue());
        var first=await Start(30);
        Check.Equal("Started",first.Status);Check.Equal((ushort)(full-30),Fatigue());
        Check.Equal(new LocalExileCounts(1,1),first.State!.Counts);
        Check.Equal(3600,(first.State with {Phase=LocalExilePhase.Running}).RemainingSeconds(now.AddSeconds(LocalExileRules.CountdownSeconds)));
        // 已在倒计时里重复开始不再扣。
        Check.Equal("StartReplay",((LocalExileOutcome)(await session.SubmitAsync(new LocalExileStartCommand())).Outcome!).Status);
        Check.Equal((ushort)(full-30),Fatigue());
        var again=await Start(30);
        Check.Equal("Rejected/DailyLimit",again.Status+"/"+again.Reason);Check.Equal((ushort)(full-30),Fatigue());
        // 次数写进了存档，不是会话内计数。
        Check.Equal(new LocalExileCounts(1,1),LocalExileCounts.Read(await store.ReadAssetsAsync(Account(),default),now));
        now=now.AddDays(1);
        Check.Equal(new LocalExileCounts(1,2),(await Start(30)).State!.Counts);
        now=now.AddDays(1);
        Check.Equal("WeeklyLimit",(await Start(30)).Reason);
        now=now.AddDays(5);
        Check.Equal(new LocalExileCounts(1,1),(await Start(30)).State!.Counts);
    }

    private sealed class ReadyCharacters:ILocalCharacterTemplates
    {
        private readonly EvildomWarTests.RewardCharacters _inner=new();
        public LocalCharacterTemplate? Get(byte job)=>_inner.Get(job)! with {Gameplay=LocalGameplayProfile.Empty with
            {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
    }

    private sealed class Unused:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>throw new InvalidOperationException("Exile tests must not reach the inner executor");
    }

    private static async Task Flow()
    {
        var f=new Fixture();
        Check.Equal("Rejected",(await f.Submit(new LocalExileCreateCommand(0,4))).Status);
        Check.Equal("Rejected",(await f.Submit(new LocalExileCreateCommand(6,4))).Status);
        Check.Equal("Created",(await f.Submit(new LocalExileCreateCommand(6,1))).Status);
        Check.Equal(14,LocalExileModule.Snapshot(f.State,f.Now).Length);
        Check.Equal("Started",(await f.Submit(new LocalExileStartCommand())).Status);
        Check.Equal("0,0,0,1,2",string.Join(',',f.State.Nodes.Select(n=>n.Kind)));
        Check.Equal("0,1,2",string.Join(',',f.State.Nodes.Take(3).Select(n=>n.Role).Order()));
        var countdown=LocalExileModule.Snapshot(f.State,f.Now);
        Check.Equal(49,countdown.Length);Check.Equal((byte)1,countdown[0]);Check.Equal((byte)3,countdown[2]);
        Check.Equal("Rejected",(await f.Submit(new LocalExileSelectCommand(f.State.Nodes[0].Dungeon))).Status);
        f.Now=f.Now.AddSeconds(4);
        Check.Equal(LocalExilePhase.Running,(await f.Submit(new LocalExileTickCommand())).State!.Phase);
        var gate=f.State.Nodes.Single(n=>n.Kind==0&&n.Role==0);
        var second=f.State.Nodes.Single(n=>n.Kind==1);var final=f.State.Nodes.Single(n=>n.Kind==2);
        // 先打增益图不开放类别1。
        foreach(var buff in f.State.Nodes.Where(n=>n.Kind==0&&n.Role!=0).ToArray())await f.ClearNode(buff.Dungeon);
        Check.True(!f.State.Selectable(second.Dungeon));
        Check.Equal("Rejected",(await f.Submit(new LocalExileEnterCommand(second.Dungeon))).Status);
        await f.ClearNode(gate.Dungeon);
        Check.True(f.State.Selectable(second.Dungeon));Check.True(!f.State.Selectable(final.Dungeon));
        await f.ClearNode(second.Dungeon);
        Check.Equal("Selected",(await f.Submit(new LocalExileSelectCommand(final.Dungeon))).Status);
        await f.ClearNode(final.Dungeon,final:true);
        Check.Equal(LocalExilePhase.FinalCleared,f.State.Phase);
        var done=LocalExileModule.Snapshot(f.State,f.Now);
        Check.Equal((byte)3,done[0]);Check.Equal((byte)1,done[1]);
        for(int i=0;i<5;i++)Check.Equal((byte)2,done[14+7*i+6]);
        Check.Equal("Rejected",(await f.Submit(new LocalExileCreateCommand(6,1))).Status);
        Check.Equal("MovieClosed",(await f.Submit(new LocalExileMovieClosedCommand())).Status);
        Check.Equal("MovieReplay",(await f.Submit(new LocalExileMovieClosedCommand())).Status);
        Check.Equal("Closed",(await f.Submit(new LocalExileCloseCommand())).Status);
        Check.Equal(LocalExilePhase.Recruiting,f.State.Phase);Check.True(f.State.Nodes.All(n=>!n.Cleared&&n.Role==0));
    }

    private static async Task Members()
    {
        var leader=new Fixture();var member=new Fixture();await leader.Running();
        // 预检不改队员状态；还没加入时不能跟随。
        Check.Equal("Ready",(await member.Submit(new LocalExileJoinCommand(leader.State with {Phase=LocalExilePhase.Recruiting},false))).Status);
        member.Modules=member.Modules.Remove(typeof(LocalExileState));
        var node=leader.State.Nodes[0].Dungeon;
        Check.Equal("Entered",(await leader.Submit(new LocalExileEnterCommand(node))).Status);
        var party=new LocalPartyEntry(leader.Run!,2,[1,2]);
        Check.Equal("Rejected",(await member.Submit(new LocalExileFollowCommand(leader.State,party))).Status);
        Check.Equal("Started",(await member.Submit(new LocalExileJoinCommand(leader.State,true))).Status);
        Check.Equal(leader.State.Challenge,member.State.Challenge);Check.Equal(Guid.Empty,member.State.ActiveRun);
        Check.Equal("StartReplay",(await member.Submit(new LocalExileJoinCommand(leader.State,true))).Status);
        Check.Equal("Entered",(await member.Submit(new LocalExileFollowCommand(leader.State,party))).Status);
        Check.Equal((node,leader.Run!.Seed,(byte)2),(member.Run!.Definition!.Id,member.Run.Seed,member.Run.PartyMemberCount));
        Check.Equal(member.Session,member.Run.Owner);Check.Equal(member.Run.RunId,member.State.ActiveRun);
        // 各自结算，再打下一张时以队长进度为准。
        foreach(var f in new[]{leader,member})
        {
            f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),f.Run! with {Phase=LocalDungeonPhase.Ready,DungeonCleared=true});
            Check.Equal("NodeCleared",(await f.Submit(new LocalExileClearedCommand())).Status);
            f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),LocalDungeonState.Empty);
        }
        Check.True(member.State.Nodes.SequenceEqual(leader.State.Nodes));
    }

    private static async Task Released()
    {
        var f=new Fixture();await f.Running();
        var node=f.State.Nodes[0];
        Check.Equal("Entered",(await f.Submit(new LocalExileEnterCommand(node.Dungeon))).Status);
        Check.Equal(node.Dungeon,f.State.ActiveDungeon);
        Check.Equal((byte)1,LocalExileModule.Snapshot(f.State,f.Now)[14+6]);
        // 撤退回等候区：副本状态清空但没有清除。
        f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),LocalDungeonState.Empty);
        Check.Equal("Rejected",(await f.Submit(new LocalExileClearedCommand())).Status);
        Check.Equal("Selected",(await f.Submit(new LocalExileSelectCommand(node.Dungeon))).Status);
        Check.Equal(0U,f.State.ActiveDungeon);Check.True(!f.State.Nodes[0].Cleared);
        // 超时：没有进行中的节点时判失败，失败后可关闭重新招募。
        f.Now=f.Now.AddSeconds(3600+1);
        Check.Equal(LocalExilePhase.Failed,(await f.Submit(new LocalExileTickCommand())).State!.Phase);
        Check.Equal((byte)5,LocalExileModule.Snapshot(f.State,f.Now)[0]);
        Check.Equal("Rejected",(await f.Submit(new LocalExileEnterCommand(node.Dungeon))).Status);
        Check.Equal("Closed",(await f.Submit(new LocalExileCloseCommand())).Status);
    }
}
