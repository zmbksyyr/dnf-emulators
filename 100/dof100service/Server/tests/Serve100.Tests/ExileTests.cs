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
            var mode=new LocalExileMode(6,1,100,100000381,[Node(100002664),Node(100002665),Node(100002666),Node(100002667),Node(100002668)]);
            uint draw=0x9E3779B9;
            Executor=new LocalExileExecutor(new(ImmutableDictionary<ushort,LocalExileMode>.Empty.Add(6,mode)),new Unused(),()=>Now,()=>draw++);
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
        f.Now=f.Now.AddSeconds(LocalExileRules.LimitSeconds+1);
        Check.Equal(LocalExilePhase.Failed,(await f.Submit(new LocalExileTickCommand())).State!.Phase);
        Check.Equal((byte)5,LocalExileModule.Snapshot(f.State,f.Now)[0]);
        Check.Equal("Rejected",(await f.Submit(new LocalExileEnterCommand(node.Dungeon))).Status);
        Check.Equal("Closed",(await f.Submit(new LocalExileCloseCommand())).Status);
    }
}
