using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class DungeonPassiveCombatTests
{
    private static LocalQuestDefinition Standalone=>Passive with {Id=3205,Parent=0,Grade="epic",Data=[25,-1,80458,3,1],DestinationDungeons=[25]};
    private static async Task StandaloneWide()
    {
        var f=await Fixture.Create(standalone:true);var report=Report(Body(80458));long revision=f.Account.Selected!.Revision;
        Check.Bytes([0x4a,0x3a,1,0,255,255],report.CompleteBody[..6].ToArray());
        foreach(uint invalid in new uint[]{0,14922,65535,80457,80459,uint.MaxValue})Rejected(await f.Execute(Report(Body(invalid))));
        foreach(var run in new[]{f.Run with {Phase=LocalDungeonPhase.Loading},f.Run with {Owner=Guid.NewGuid()},
            f.Run with {Definition=f.Run.Definition! with {QuestConnections=[]}},f.Run with {Room=f.Run.Room! with {MapId=53494}},
            f.Run with {Room=f.Run.Room! with {PassiveObjectCodes=[80458,80458]}}})
            Rejected(await f.Executor().ExecuteAsync(report,f.Context(run:run),default));
        Sql(f.File,"CREATE TRIGGER wide_passive_rollback BEFORE UPDATE OF receipts_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'wide passive rollback'); END");
        Rejected(await f.Execute(report));
        Sql(f.File,"DROP TRIGGER wide_passive_rollback");
        var saved=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(revision,saved.Selected!.Revision);Check.Equal(1U,saved.Selected.Gameplay.Quests.Active[3205].Remaining[0]);
        Check.True((await f.Store.ReadAssetsAsync(saved,default)).Receipts.IsEmpty);
        var effect=await f.Execute(report);Check.True(effect.Prepared is not null);
        using(effect.Prepared!)
        {Check.True(effect.Prepared!.Commit() is null);f.Adopt(Outcome(effect.Prepared.Success));}
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[3205].Remaining[0]);
        Check.Equal(0UL,f.Account.Selected.Gameplay.Progression.Experience);Check.Equal(revision+1,f.Account.Selected.Revision);
        Check.True(f.Run.DeadActors.IsEmpty&&f.Run.ClearedRooms.IsEmpty&&!f.Run.DungeonCleared);
        Check.True(f.Run.DeadPassiveObjects.Contains((0,0,80458)));
        string key=LocalDungeonCombatRules.PassiveKey(f.Run,f.Run.Room!,80458);
        Check.Equal(80458U,JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(f.Assets.Receipts[key].Result)!.Actor);
        var replay=Outcome(await f.Execute(report));Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);
        Check.Equal((uint?)80458,replay.PassiveObjectCode);Check.Equal((ushort)0,replay.Actor);Check.Equal(f.Account,replay.Account);
        var changed=report.CompleteBody.ToArray();changed[^1]^=1;Rejected(await f.Execute(Report(changed)));
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets,Standalone,f.Catalog,f.Run,f.Account);
        var cold=new SqliteStateStore(f.File);f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);Guid runId=f.Run.RunId;f.Run=LocalDungeonState.Empty;
        Check.Equal(runId,LocalQuestsRules.RequireCompletedTownPassive(f.Account.Selected!,f.Assets,Standalone,f.Catalog,f.Account));
        var quests=new LocalQuestsExecutor(cold,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        var claim=await quests.ExecuteAsync(new LocalQuestCompleteCommand(3205),f.Context(),default);Check.True(claim.Prepared is not null);
        using(claim.Prepared!)
        {
            Check.True(claim.Prepared!.Commit() is null);var completed=(LocalGameplayOutcome)claim.Prepared.Success.Outcome!;
            f.Account=completed.Account;f.Assets=completed.Assets!;
        }
        Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(3205));
        Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[3205]);
        long completedRevision=f.Account.Selected.Revision;
        var again=await quests.ExecuteAsync(new LocalQuestCompleteCommand(3205),f.Context(),default);
        Check.True(again.Prepared is null);Check.Equal(completedRevision,((LocalGameplayOutcome)again.Outcome!).Account.Selected!.Revision);
    }

    private sealed record BootstrapPassive : SessionCommand;
    private sealed record BootstrapPassiveOutcome(Fixture Fixture) : IModuleOutcome
    {public string Status=>"Synthetic";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Run];}
    private sealed class BootstrapPassiveExecutor : ICommandExecutor
    {
        public Fixture Fixture=null!;public ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is BootstrapPassive?ValueTask.FromResult(new CommandEffect("Synthetic",new BootstrapPassiveOutcome(Fixture))):Inner.ExecuteAsync(command,context,token);
    }
    private static async Task StandaloneWideTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var bootstrap=new BootstrapPassiveExecutor();await using var owner=new GameSession(8,bootstrap);
        var f=await Fixture.Create(standalone:true,owner:owner.Id);bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonCombatExecutor(f.Store,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),
            new LocalQuestsExecutor(f.Store,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor()),true);
        var questModule=new LocalQuestsModule(f.Catalog,(_,_,_,_,_)=>ValueTask.CompletedTask);
        var routes=LocalDungeonCombatModule.Routes(questModule.Routes([]),f.Catalog);
        await using var sink=new JsonLinesDiagnosticSink(Path.Combine(Program.Work,"wide-passive-"+Guid.NewGuid().ToString("N")+".jsonl"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        using var cancel=deadline.Token.Register(socket.Dispose);
        await server.StartAsync(deadline.Token);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await owner.SubmitAsync(new BootstrapPassive(),deadline.Token);
        for(ushort seq=1;seq<=2;seq++)
        {
            await LocalEntryTests.Send(socket,39,Body(80458),seq);
            // Exact expected projection order proves there is no aliased NOTI38.
            foreach(ushort opcode in new ushort[]{561,21,356})await LocalEntryTests.ReadExpected(socket,0,opcode,opcode==356?(ushort)0:seq);
        }
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;long revision=account.Selected!.Revision;
        Check.Equal(0U,account.Selected.Gameplay.Quests.Active[3205].Remaining[0]);
        await LocalEntryTests.Send(socket,33,[33,0,0x85,0x0c,0x10,0,0],3);
        Check.Bytes([1,0x85,0x0c,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,1,33,3)).Body);
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
    }
}
