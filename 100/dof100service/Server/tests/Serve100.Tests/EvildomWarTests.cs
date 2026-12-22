using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EvildomWarTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Evildom clear reward commits once to SQLite and never half grants",RewardStorage);
        yield return("Evildom member joins the leader's war and follows into the same map",Members);
        yield return("Evildom reward table draws each card kind once by weight",RewardTable);
        yield return("Evildom N1659 keeps state, subtype, seconds and complete five-row snapshot",SnapshotVector);
        yield return("Evildom N1661 writes elapsed time, member slots and thirteen-byte reward rows",ResultVector);
        yield return("Evildom N537, C1644 and C1645 keep the native fixed bodies",FixedVectors);
        yield return("Evildom party, start, node entry, clear and final movie follow one frozen route",Flow);
        yield return("Evildom final node stays sealed until key and seal nodes are cleared",FinalSealed);
    }

    private static Task SnapshotVector()
    {
        Check.Bytes(Convert.FromHexString("00000000000000000000"),LocalEvildomWarPackets.Snapshot(0,0,0,[]));
        var body=LocalEvildomWarPackets.Snapshot(2,0,2995,[new(5416,0,4,0),new(5417,0,1,2),new(5418,0,0,1),new(5419,0,3,0),new(5420,0,2,0)]);
        Check.Equal(45,body.Length);
        Check.Bytes(Convert.FromHexString("0200B30B000005000000"+"28150000000400"+"29150000000102"+"2A150000000001"+"2B150000000300"+"2C150000000200"),body);
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.Snapshot(2,0,-1,[]));
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.Snapshot(2,0,0,[new(uint.MaxValue,0,0,0)]));
        return Task.CompletedTask;
    }

    private static Task ResultVector()
    {
        Check.Bytes(Convert.FromHexString("E803000001"+"0000"),LocalEvildomWarPackets.Result(1000,[new(0,[])]));
        var body=LocalEvildomWarPackets.Result(61000,[new(0,[new(1,490014021,3,0),new(0,10310785,1,7)])]);
        Check.Equal(5+2+26,body.Length);
        Check.Bytes(Convert.FromHexString("48EE000001"+"0002"+"01"+"4505351D"+"03000000"+"00000000"+"00"+"81549D00"+"01000000"+"07000000"),body);
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.Result(0,[new(0,[]),new(1,[]),new(2,[]),new(3,[]),new(4,[])]));
        return Task.CompletedTask;
    }

    private static Task FixedVectors()
    {
        Check.Bytes(Convert.FromHexString("341500000101"),LocalEvildomWarPackets.Remaining(5428,1,1));
        LocalEvildomWarPackets.ReadStart([]);
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.ReadStart([0]));
        LocalEvildomWarPackets.ReadMovieClosed([1]);
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.ReadMovieClosed([0]));
        Check.Throws<ProtocolException>(()=>LocalEvildomWarPackets.ReadMovieClosed([1,0]));
        Check.Bytes([1],LocalEvildomWarPackets.Accepted());
        Check.Bytes([0,3,1],LocalEvildomWarPackets.Rejected(259));
        return Task.CompletedTask;
    }

    private static Task RewardTable()
    {
        const string text="[reward group items]\n0 0 1 10 4 5000 0 1 10 5 5000 1 0 20 15 10000 3 0 -1 0 9372 3 1 30 1 500 \n[/reward group items]\n"
            +"[reward group items]\n1 2 1 20 1 100 \n[/reward group items]\n[reward data list]\n6 0 \n[/reward data list]\n[reward data list]\n4 0 1 \n[/reward data list]";
        var table=Serve100.Infrastructure.Resources.LocalEvildomWarCatalog.Rewards(text);
        Check.Equal(1,table[6].Length);Check.Equal(2,table[4].Length);
        // 三种牌型各抽一次：权重边界落在下一行，-1 表示没有。
        var draws=new Queue<uint>([5000,0,9371]);
        Check.Equal("0:10x5 1:20x15",string.Join(' ',LocalEvildomWarRewards.Roll(table[6],draws.Dequeue).Select(r=>$"{r.Kind}:{r.Item}x{r.Count}")));
        draws=new([4999,0,9372,0]);
        Check.Equal("0:10x4 1:20x15 3:30x1 2:20x1",string.Join(' ',LocalEvildomWarRewards.Roll(table[4],draws.Dequeue).Select(r=>$"{r.Kind}:{r.Item}x{r.Count}")));
        return Task.CompletedTask;
    }

    private sealed class RewardTemplates:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)=>template==30?null
            :new(template,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('B',64));
    }
    internal sealed class RewardCharacters:ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)
        {
            var stats=ImmutableDictionary.CreateBuilder<string,long>();
            foreach(string key in new[]{"strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"})stats[key]=0;
            stats["hp_max"]=200;stats["mp_max"]=90;return new(job,new(stats.ToImmutable()),new string('A',64));
        }
    }
    internal sealed record SeedCommand(IModuleState State):SessionCommand;
    internal sealed record SeedOutcome(IModuleState State):IModuleOutcome
    {public string Status=>"Seeded";public ImmutableArray<IModuleState> StateChanges=>[State];}
    internal sealed class Seed(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is SeedCommand seed?ValueTask.FromResult(new CommandEffect("Seed",new SeedOutcome(seed.State))):inner.ExecuteAsync(command,context,token);
    }

    private static async Task RewardStorage()
    {
        var store=new Serve100.Infrastructure.Storage.SqliteStateStore(Path.Combine(Program.Work,"evildom-"+Guid.NewGuid().ToString("N")+".sqlite"));
        await store.InitializeLocalEntryAsync(default);
        var mode=new Fixture().Mode;
        LocalEvildomWarRules Rules(uint third)=>new(ImmutableDictionary<ushort,LocalEvildomWarMode>.Empty.Add(6,mode))
            {Rewards=ImmutableDictionary<ushort,ImmutableArray<ImmutableArray<LocalEvildomWarRewardRow>>>.Empty.Add(6,[[new(0,1,10,5,1),new(1,0,20,15,1),new(3,1,third,1,1)]])};
        foreach(uint third in new uint[]{0,30})
        {
            await using var session=new GameSession(8,new Seed(new LocalEvildomWarExecutor(Rules(third),new LocalEntryExecutor(store,new RewardCharacters()),
                random:()=>0,store:store,templates:new RewardTemplates())));
            await session.SubmitAsync(new LocalLoginCommand());await session.SubmitAsync(new LocalListCommand());
            if(third==0)await session.SubmitAsync(new LocalCreateCommand(0,"魔界验收"));
            foreach(SessionCommand command in new SessionCommand[]{new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()})await session.SubmitAsync(command);
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            await session.SubmitAsync(new SeedCommand(new LocalEvildomWarState(account.OwnerGuid,account.Epoch,account.Selected!.Id,
                session.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0,6,LocalEvildomWarPhase.MovieClosed,[]){Challenge=Guid.NewGuid()}));
            var result=(LocalEvildomWarOutcome)(await session.SubmitAsync(new LocalEvildomWarRewardedCommand())).Outcome!;
            // 无论能否入包，挑战都进入已结算；缺模板时整批不发，不会只发一半。
            Check.Equal("Rewarded",result.Status);Check.Equal(LocalEvildomWarPhase.Rewarded,session.Snapshot.Get<LocalEvildomWarState>()!.Phase);
            Check.Equal(third==0?2:0,result.Rewards.Length);Check.True(third==0==(result.Reason is null));
            var saved=await store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
            Check.Equal("10x5 20x15",string.Join(' ',LocalItemRules.All(saved).Where(i=>i.Template.TemplateId is 10 or 20 or 30).OrderBy(i=>i.Template.TemplateId).Select(i=>$"{i.Template.TemplateId}x{i.Count}")));
            // 重复结算不再发奖。
            Check.Equal("Rejected",((LocalEvildomWarOutcome)(await session.SubmitAsync(new LocalEvildomWarRewardedCommand())).Outcome!).Status);
        }
    }

    private sealed class Fixture
    {
        public readonly Guid Session=Guid.NewGuid();
        public DateTimeOffset Now=new(2026,12,22,12,0,0,TimeSpan.Zero);
        public ImmutableDictionary<Type,IModuleState> Modules;
        public readonly LocalEvildomWarExecutor Executor;
        public LocalAccountSnapshot Account;
        public readonly LocalEvildomWarMode Mode;
        public Fixture()
        {
            var character=new LocalCharacter(1,0,"EVIL",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
            Account=new LocalAccountSnapshot("local",Session,1,LocalEntryPhase.TownReady,[character],character);
            Modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),Account)
                .Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=3});
            LocalDungeonDefinition Node(uint id)
            {
                var room=new LocalDungeonRoom(0,0,900+id,[new(11,95,3)]);
                return new LocalDungeonDefinition(id,95,0,0,0,room){Rooms=[room],ResourceHash=new('A',64),EntryFatigueCost=0,RoomFatigueCost=0};
            }
            var mode=new LocalEvildomWarMode(6,1,95,[Node(100002670),Node(100002671),Node(100002672),Node(100002673),Node(100002674)],Node(100002675));
            Mode=mode;
            uint draw=0x12345678;
            Executor=new LocalEvildomWarExecutor(new(ImmutableDictionary<ushort,LocalEvildomWarMode>.Empty.Add(6,mode)),new Unused(),()=>Now,()=>draw++);
        }
        public LocalEvildomWarState? State=>Modules.GetValueOrDefault(typeof(LocalEvildomWarState)) as LocalEvildomWarState;
        public LocalDungeonState? Run=>Modules.GetValueOrDefault(typeof(LocalDungeonState)) as LocalDungeonState;
        public async Task<LocalEvildomWarOutcome> Submit(SessionCommand command)
        {
            var effect=await Executor.ExecuteAsync(command,new(Session,new SessionSnapshot(true,0,null,Modules)),CancellationToken.None);
            var outcome=(LocalEvildomWarOutcome)effect.Outcome!;
            foreach(var change in outcome.StateChanges)Modules=Modules.SetItem(change.GetType(),change);
            return outcome;
        }
        public void Clear()=>Modules=Modules.SetItem(typeof(LocalDungeonState),Run! with {Phase=LocalDungeonPhase.Ready,DungeonCleared=true});
        public void Exit()=>Modules=Modules.SetItem(typeof(LocalDungeonState),LocalDungeonState.Empty);
    }
    private sealed class Unused:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>throw new InvalidOperationException("Evildom tests must not reach the inner executor");
    }

    private static async Task Members()
    {
        var leader=new Fixture();var member=new Fixture();
        await leader.Submit(new LocalEvildomWarCreateCommand(6,1));await leader.Submit(new LocalEvildomWarStartCommand());
        leader.Now=member.Now=leader.Now.AddSeconds(6);await leader.Submit(new LocalEvildomWarTickCommand());
        Check.Equal("Started",(await member.Submit(new LocalEvildomWarJoinCommand(leader.State!,true))).Status);
        var node=leader.State!.Nodes[1].Dungeon;
        Check.True((await leader.Submit(new LocalEvildomWarEnterCommand(node))).Accepted);
        var followed=await member.Submit(new LocalEvildomWarFollowCommand(leader.State!,new(leader.Run!,2,[1,2])));
        Check.True(followed.Accepted&&followed.Entry is not null);
        Check.Equal((node,leader.Run!.Seed,(byte)2),(member.Run!.Definition!.Id,member.Run.Seed,member.Run.PartyMemberCount));
        // 已经在图里时不会被重复带进去。
        Check.True(!(await member.Submit(new LocalEvildomWarFollowCommand(leader.State!,new(leader.Run!,2,[1,2])))).Accepted);
        foreach(var f in new[]{leader,member}){f.Clear();Check.True((await f.Submit(new LocalEvildomWarClearedCommand())).Accepted);f.Exit();}
        Check.True(member.State!.Nodes.SequenceEqual(leader.State!.Nodes));
    }

    private static async Task Flow()
    {
        var f=new Fixture();
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarCreateCommand(6,4))).Status);
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarCreateCommand(1,4))).Status);
        Check.Equal("Created",(await f.Submit(new LocalEvildomWarCreateCommand(6,1))).Status);
        Check.Bytes(new byte[10],LocalEvildomWarModule.Snapshot(f.State!,f.Now));
        Check.Equal("Started",(await f.Submit(new LocalEvildomWarStartCommand())).Status);
        var state=f.State!;
        Check.Equal(LocalEvildomWarPhase.Countdown,state.Phase);
        Check.Equal(4,state.Nodes[0].Kind);
        Check.Equal("0,1,2,3",string.Join(',',state.Nodes.Skip(1).Select(n=>n.Kind).Order()));
        Check.Equal(5,state.RemainingSeconds(f.Now));
        Check.Equal("StartReplay",(await f.Submit(new LocalEvildomWarStartCommand())).Status);
        // 倒计时内不能选图。
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarSelectCommand(state.Nodes[1].Dungeon))).Status);
        f.Now=f.Now.AddSeconds(6);
        Check.Equal(LocalEvildomWarPhase.Running,(await f.Submit(new LocalEvildomWarTickCommand())).State!.Phase);
        Check.Equal(LocalEvildomWarRules.LimitSeconds-1,f.State!.RemainingSeconds(f.Now));
        foreach(var node in f.State!.Nodes.Skip(1).ToArray())
        {
            Check.Equal("Selected",(await f.Submit(new LocalEvildomWarSelectCommand(node.Dungeon))).Status);
            var entered=await f.Submit(new LocalEvildomWarEnterCommand(node.Dungeon));
            Check.Equal("Entered",entered.Status);
            Check.Equal(LocalEvildomWarRules.Gate,f.Run!.Gate);Check.Equal(node.Dungeon,f.Run.Definition!.Id);
            Check.Equal((ushort)0,f.Run.Definition.EntryFatigueCost);
            var rows=LocalEvildomWarModule.Snapshot(f.State!,f.Now);
            Check.Equal(45,rows.Length);
            // 进行中的节点必须在快照里标成 1，未清除前不能被记成清除。
            Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarClearedCommand())).Status);
            f.Clear();
            var cleared=await f.Submit(new LocalEvildomWarClearedCommand());
            Check.Equal("NodeCleared",cleared.Status);Check.True(!cleared.FinalCleared);
            Check.True(f.State!.Nodes.Single(n=>n.Dungeon==node.Dungeon).Cleared);
            f.Exit();
        }
        Check.True(f.State!.FinalOpen);
        uint final=f.State!.Nodes[0].Dungeon;
        Check.Equal("Entered",(await f.Submit(new LocalEvildomWarEnterCommand(final))).Status);
        f.Now=f.Now.AddSeconds(55);f.Clear();
        var done=await f.Submit(new LocalEvildomWarClearedCommand());
        Check.True(done.FinalCleared);Check.Equal(LocalEvildomWarPhase.FinalCleared,f.State!.Phase);
        Check.Equal(55000U+1000U,f.State!.ClearMilliseconds);
        var finished=LocalEvildomWarModule.Snapshot(f.State!,f.Now);
        Check.Equal((byte)3,finished[0]);Check.Equal((byte)1,finished[1]);
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarRewardedCommand())).Status);
        Check.Equal("MovieClosed",(await f.Submit(new LocalEvildomWarMovieClosedCommand())).Status);
        Check.Equal("MovieReplay",(await f.Submit(new LocalEvildomWarMovieClosedCommand())).Status);
        Check.Equal("Rewarded",(await f.Submit(new LocalEvildomWarRewardedCommand())).Status);
        f.Exit();
        var closed=await f.Submit(new LocalEvildomWarCloseCommand());
        Check.Equal("Closed",closed.Status);Check.Equal(LocalEvildomWarPhase.Recruiting,f.State!.Phase);
        Check.True(f.State!.Nodes.All(n=>!n.Cleared));
    }

    private static async Task FinalSealed()
    {
        var f=new Fixture();
        await f.Submit(new LocalEvildomWarCreateCommand(6,1));await f.Submit(new LocalEvildomWarStartCommand());
        f.Now=f.Now.AddSeconds(6);await f.Submit(new LocalEvildomWarTickCommand());
        uint final=f.State!.Nodes[0].Dungeon;
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarEnterCommand(final))).Status);
        foreach(var node in f.State!.Nodes.Where(n=>n.Kind is 2 or 3).ToArray())
        {
            await f.Submit(new LocalEvildomWarEnterCommand(node.Dungeon));f.Clear();await f.Submit(new LocalEvildomWarClearedCommand());f.Exit();
        }
        Check.True(!f.State!.FinalOpen);
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarSelectCommand(final))).Status);
        // 未知地图与已清除节点同样拒绝。
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarEnterCommand(5416))).Status);
        uint done=f.State!.Nodes.First(n=>n.Cleared).Dungeon;
        Check.Equal("Rejected",(await f.Submit(new LocalEvildomWarEnterCommand(done))).Status);
        // 时间耗尽后挑战失败，节点不再开放。
        f.Now=f.Now.AddSeconds(LocalEvildomWarRules.LimitSeconds+1);
        Check.Equal(LocalEvildomWarPhase.Failed,(await f.Submit(new LocalEvildomWarTickCommand())).State!.Phase);
    }
}
