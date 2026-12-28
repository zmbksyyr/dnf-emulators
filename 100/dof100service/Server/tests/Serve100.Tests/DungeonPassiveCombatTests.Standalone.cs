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
    private static LocalQuestDefinition StandaloneQuest(ushort id)=>Passive with {Id=id,Parent=0,Grade="epic",
        Data=id switch {3210=>[27,-1,80456,3,1],3258=>[152,-1,69268,3,1],19998=>[19992,0,0x1234567,3,1],_=>[25,-1,80458,3,1]},
        DestinationDungeons=id switch {3210=>[27],3258=>[152],19998=>[19992],_=>[25]}};
    private static async Task StandaloneWide(ushort id)
    {
        var quest=StandaloneQuest(id);uint code=(uint)quest.Data[2];
        var f=await Fixture.Create(standalone:true,standaloneId:id);var report=Report(Body(code));long revision=f.Account.Selected!.Revision;
        Check.Bytes(id switch {3210=>[0x48,0x3a,1,0,255,255],3258=>[0x94,0x0e,1,0,255,255],
            19998=>[0x67,0x45,0x23,1,255,255],_=>[0x4a,0x3a,1,0,255,255]},report.CompleteBody[..6].ToArray());
        if(id==19998)
        {
            var wrong=f.Run with {Definition=f.Run.Definition! with {Difficulty=1}};
            Rejected(await f.Executor().ExecuteAsync(report,f.Context(run:wrong),default));
            Check.True(!LocalQuestsRules.IsStandalonePassiveObjective(quest with {DestinationDungeons=[19993]}));
        }
        if(id==3258)
        {
            Rejected(await f.Execute(Report(Body(500,f.Account.Selected!.Id))));
            var settlement=f.Settlement;
            f.Settlement=settlement with {ExitOption=0};Rejected(await f.Execute(report));f.Settlement=settlement;
            Rejected(await f.Executor().ExecuteAsync(report,f.Context(run:f.Run with {DungeonCleared=false}),default));
            // The same altar can also die before settlement. Discarding a prepared
            // fact must leave the later real report eligible and progress unchanged.
            f.Settlement=LocalDungeonSettlementState.Empty;
            var early=await f.Executor().ExecuteAsync(report,f.Context(run:f.Run with {DungeonCleared=false}),default);
            Check.True(early.Prepared is not null);early.Prepared!.Dispose();f.Settlement=settlement;
        }
        else
        {
            f.Settlement=new(f.Run.Owner,f.Run.Epoch,f.Run.CharacterId,f.Run.RunId,500);
            Rejected(await f.Execute(report));f.Settlement=LocalDungeonSettlementState.Empty;
            Rejected(await f.Executor().ExecuteAsync(report,f.Context(run:f.Run with {DungeonCleared=true}),default));
        }
        // The existing C39 script-removal and inactive-run ACKs must never
        // prepare an award, mark a placement used, or advance the quest.
        PassiveScriptAck(await f.Execute(Report(Body(0))),f.Run);
        Rejected(await f.Execute(Report(Body(0,owner:f.Account.Selected!.Id))));
        foreach(uint invalid in new uint[]{code&65535,65535,code-1,code+1,id==3210?80458U:80456U,uint.MaxValue})Rejected(await f.Execute(Report(Body(invalid))));
        foreach(var run in new[]{f.Run with {Phase=LocalDungeonPhase.Loading},f.Run with {Owner=Guid.NewGuid()}})
            PassiveScriptAck(await f.Executor().ExecuteAsync(report,f.Context(run:run),default),run);
        foreach(var run in new[]{f.Run with {Definition=f.Run.Definition! with {QuestConnections=[]}},f.Run with {Room=f.Run.Room! with {MapId=f.Run.Room.MapId+1}},
            f.Run with {Definition=f.Run.Definition! with {Id=id==3210?25U:27U}},
            f.Run with {Room=f.Run.Room! with {PassiveObjectCodes=[code,code]}}})
            Rejected(await f.Executor().ExecuteAsync(report,f.Context(run:run),default));
        Sql(f.File,"CREATE TRIGGER wide_passive_rollback BEFORE INSERT ON local_receipt_entries BEGIN SELECT RAISE(ABORT,'wide passive rollback'); END");
        Rejected(await f.Execute(report));
        Sql(f.File,"DROP TRIGGER wide_passive_rollback");
        var saved=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(revision,saved.Selected!.Revision);Check.Equal(1U,saved.Selected.Gameplay.Quests.Active[id].Remaining[0]);
        Check.True((await f.Store.ReadAssetsAsync(saved,default)).Receipts.IsEmpty);
        // A callback alone and an inactive objective cannot manufacture progress.
        var questsBefore=new LocalQuestsExecutor(f.Store,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        var pending=await questsBefore.ExecuteAsync(new LocalQuestTriggerCommand(id,0x10,0){HasExplicitTrigger=true},f.Context(),default);
        Check.True(pending.Prepared is null);Check.Equal("Rejected",((LocalGameplayOutcome)pending.Outcome!).Status);
        Rejected(await f.Executor(quests:new Catalog([])).ExecuteAsync(report,f.Context(),default));
        var effect=await f.Execute(report);Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Passive write was not prepared");
        using(effect.Prepared!)
        {Check.True(effect.Prepared!.Commit() is null);f.Adopt(Outcome(effect.Prepared.Success));}
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[id].Remaining[0]);
        Check.Equal(0UL,f.Account.Selected.Gameplay.Progression.Experience);Check.Equal(revision+1,f.Account.Selected.Revision);
        Check.True(f.Run.DeadActors.IsEmpty&&f.Run.ClearedRooms.IsEmpty&&f.Run.DungeonCleared==(id==3258));
        Check.True(f.Assets.Receipts.Values.All(r=>r.Grants.IsEmpty));
        Check.True(f.Run.DeadPassiveObjects.Contains((0,0,code)));
        string key=LocalDungeonCombatRules.PassiveKey(f.Run,f.Run.Room!,code);
        Check.Equal(code,JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(f.Assets.Receipts[key].Result)!.Actor);
        var replay=Outcome(await f.Execute(report));Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);
        Check.Equal((uint?)code,replay.PassiveObjectCode);Check.Equal((ushort)0,replay.Actor);Check.Equal(f.Account,replay.Account);
        var changed=report.CompleteBody.ToArray();changed[^1]^=1;Rejected(await f.Execute(Report(changed)));
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets,quest,f.Catalog,f.Run,f.Account);
        var cold=new SqliteStateStore(f.File);f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);Guid runId=f.Run.RunId;f.Run=LocalDungeonState.Empty;
        Check.Equal(runId,LocalQuestsRules.RequireCompletedTownPassive(f.Account.Selected!,f.Assets,quest,f.Catalog,f.Account));
        if(id==19998)
        {
            var receipt=f.Assets.Receipts[key];
            var input=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptInput>(receipt.Input)!;
            var wrong=receipt with {Input=JsonSerializer.Serialize(input with {Difficulty=1})};
            var altered=f.Assets with {Receipts=f.Assets.Receipts.SetItem(key,wrong)};
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedTownPassive(f.Account.Selected!,altered,quest,f.Catalog,f.Account));
        }
        var quests=new LocalQuestsExecutor(cold,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        var claim=await quests.ExecuteAsync(new LocalQuestCompleteCommand(id),f.Context(),default);Check.True(claim.Prepared is not null);
        using(claim.Prepared!)
        {
            Check.True(claim.Prepared!.Commit() is null);var completed=(LocalGameplayOutcome)claim.Prepared.Success.Outcome!;
            f.Account=completed.Account;f.Assets=completed.Assets!;
        }
        Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(id));
        Check.Equal((byte)1,f.Account.Selected.Gameplay.Quests.Cleared[id]);
        long completedRevision=f.Account.Selected.Revision;
        var again=await quests.ExecuteAsync(new LocalQuestCompleteCommand(id),f.Context(),default);
        Check.True(again.Prepared is null);Check.Equal(completedRevision,((LocalGameplayOutcome)again.Outcome!).Account.Selected!.Revision);
    }

    private sealed record BootstrapPassive : SessionCommand;
    private sealed record BootstrapPassiveOutcome(Fixture Fixture) : IModuleOutcome
    {public string Status=>"Synthetic";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Run,Fixture.Settlement];}
    private sealed class BootstrapPassiveExecutor : ICommandExecutor
    {
        public Fixture Fixture=null!;public ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is BootstrapPassive?ValueTask.FromResult(new CommandEffect("Synthetic",new BootstrapPassiveOutcome(Fixture))):Inner.ExecuteAsync(command,context,token);
    }
    private static async Task StandaloneWideTcp(ushort id)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var bootstrap=new BootstrapPassiveExecutor();await using var owner=new GameSession(8,bootstrap);
        var quest=StandaloneQuest(id);uint code=(uint)quest.Data[2];
        var f=await Fixture.Create(standalone:true,owner:owner.Id,standaloneId:id);bootstrap.Fixture=f;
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
        byte[] claim=[34,0,(byte)id,(byte)(id>>8),255,255,1,0,255,255];
        await LocalEntryTests.Send(socket,34,claim,90);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,34,90)).Body);
        for(ushort seq=1;seq<=2;seq++)
        {
            await LocalEntryTests.Send(socket,39,Body(code),seq);
            // Exact expected projection order proves there is no aliased NOTI38.
            foreach(ushort opcode in new ushort[]{561,21,356})await LocalEntryTests.ReadExpected(socket,0,opcode,opcode==356?(ushort)0:seq);
        }
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;long revision=account.Selected!.Revision;
        Check.Equal(f.Settlement,owner.Snapshot.Get<LocalDungeonSettlementState>()!);
        Check.Equal(0U,account.Selected.Gameplay.Quests.Active[id].Remaining[0]);
        await LocalEntryTests.Send(socket,33,[33,0,(byte)id,(byte)(id>>8),0x10,0,0],3);
        Check.Bytes([1,(byte)id,(byte)(id>>8),0,0,0,0],(await LocalEntryTests.ReadExpected(socket,1,33,3)).Body);
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        long? claimedRevision=null;
        foreach(ushort seq in new ushort[]{4,5})
        {
            await LocalEntryTests.Send(socket,34,claim,seq);
            Check.Bytes([1,(byte)id,(byte)(id>>8),0,0,0,0,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,1,34,seq)).Body);
            foreach(ushort opcode in new ushort[]{561,21,356,37})
                await LocalEntryTests.ReadExpected(socket,0,opcode,opcode==356?(ushort)0:seq);
            var completed=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            Check.True(!completed.Gameplay.Quests.Active.ContainsKey(id));Check.Equal((byte)1,completed.Gameplay.Quests.Cleared[id]);
            claimedRevision??=completed.Revision;Check.Equal(claimedRevision.Value,completed.Revision);
            Check.Equal(f.Run.RunId,owner.Snapshot.Get<LocalDungeonState>()!.RunId);
            var receipt=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts["quest:"+id];
            Check.Equal(f.Run.RunId,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(receipt.Result)!.DungeonRunId);
        }
        var saved=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var cold=await f.Store.ReadLocalEntryAsync(saved.OwnerGuid,saved.Epoch,deadline.Token);
        Check.Equal(claimedRevision!.Value,cold.Selected!.Revision);Check.Equal((byte)1,cold.Selected.Gameplay.Quests.Cleared[id]);
    }
}
