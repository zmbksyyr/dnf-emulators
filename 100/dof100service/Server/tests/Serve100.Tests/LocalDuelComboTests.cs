using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalDuelComboTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Duel C403 ordinary combinations, mode6 admission, replay, rollback, growth and N671 reconnect",Transaction);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Duel combinations actual practice PVF classes and training-only sheets",Catalog);
    }
    private static Task Catalog()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var rules=LocalDuelComboCatalog.Load(provider);
        Check.Equal(74,rules.Classes.Count);
        Check.True(rules.Classes.Contains(0)&&rules.Classes.Contains(5)&&rules.Classes.Contains(71));
        Check.True(!rules.Classes.Contains(78)&&!rules.Classes.Contains(90)&&rules.Classes.Contains(94));
        return Task.CompletedTask;
    }
    private sealed record Room(LocalChannelState Channel,LocalArcadeState Run):SessionCommand,IModuleOutcome
    {
        public string Status=>"Room";
        public ImmutableArray<IModuleState> StateChanges=>[Channel,Run];
    }
    private sealed class Seed(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Room room?ValueTask.FromResult(new CommandEffect("Room",room)):inner.ExecuteAsync(command,context,token);
    }
    private sealed class Loading:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("LocalEntryDuelLoading"));
    }
    private static async Task Transaction()
    {
        Check.Equal((byte)0,LocalDuelComboPackets.Read([0,0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalDuelComboPackets.Read([1]));
        Check.Throws<ProtocolException>(()=>LocalDuelComboPackets.Read([0,1,0,0]));
        Check.Throws<ProtocolException>(()=>LocalDuelComboPackets.Read([12,0,0,0]));
        Check.Bytes([1,3,2,0,11],LocalDuelComboPackets.History(3,0x801));
        var rules=new LocalDuelComboRules(Enumerable.Range(0,96).Select(i=>(byte)i).ToImmutableHashSet());
        await using var f=await ActivityFixture.New("duel-combo",(store,inner,_)=>new Seed(
            new LocalDuelComboExecutor(store,new(()=>rules),inner,true)));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Level=100},f.Assets,default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        async Task Select(LocalAccountSnapshot account)
        {
            using var save=await f.Store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default);
            save.Commit();await f.Reseed(save.Proposed);
        }
        await Select(f.Account);
        var routes=LocalDuelComboModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),new Loading()),
            new(new(TransportKind.Game,PacketDirection.ClientToServer,1,143),new Loading())]).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        async Task Call(ushort op,byte[] body,byte[] expected)
        {
            f.Frames.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,1,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            await routes[op].HandleAsync(packet,f.Context,default);
            Check.Equal(op==403?(ushort)403:(ushort)671,f.Frames.Single().Opcode);
            Check.Bytes(expected,f.Frames.Single().Body);
        }
        var hero=f.Account.Selected!;
        var lobby=new LocalChannelState(LocalChannelKind.FreeDuel,true,LocalDuelEntryRules.Spawn(LocalChannelKind.FreeDuel));
        var run=LocalArcadeState.Empty with {Owner=f.Session.Id,Epoch=f.Account.Epoch,CharacterId=hero.Id,
            Mode=LocalArcadeState.PracticeMode,RoomId=1,Map=50036,Closed=false};
        var failure=LocalEntryPackets.Failure(1);
        await Call(120,[],[0]);
        await Call(403,[0,0,0,0],failure);
        await f.Session.SubmitAsync(new Room(lobby,run with {TrainingQuestId=2672,TrainingQualified=true,PracticeIndex=12}));
        await Call(403,[1,0,0,0],failure);
        await f.Session.SubmitAsync(new Room(lobby,run with {Mode=LocalArcadeState.ArcadeMode}));
        await Call(403,[1,0,0,0],failure);
        await f.Session.SubmitAsync(new Room(lobby,run));
        var rollback=rules.Register(hero,1);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,rollback,f.Assets,default)){}
        await Call(403,[0,0,0,0],[1,0]);
        long revision=f.Assets.Revision;
        await Call(403,[0,0,0,0],[1,0]);Check.Equal(revision,f.Assets.Revision);
        await Call(403,[11,0,0,0],[1,11]);
        await Call(403,[12,0,0,0],failure);
        var changed=f.Account.Selected!;
        Check.Equal((ushort)0x801,LocalDuelComboRules.Completed(changed));
        Check.True(LocalItemRules.SameProfile(hero.Gameplay,changed.Gameplay with {DuelComboMasks=null}));
        var branch=LocalDuelComboRules.Growth(changed);
        var other=changed with {Gameplay=changed.Gameplay with {Progression=changed.Gameplay.Progression with {GrowType=(byte)(branch^1)}}};
        Check.Equal((ushort)0,LocalDuelComboRules.Completed(other));
        using(var login=await f.Store.PrepareLoginAsync(f.Session.Id,default)){login.Commit();await Select(login.Proposed);}
        await Call(143,[0,36,0,0,0,1],[1,branch,2,0,11]);
        await f.Session.SubmitAsync(new Room(lobby,run));
        await Call(403,[1,0,0,0],failure);
    }
}
