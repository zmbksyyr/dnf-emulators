using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static class LocalGmCeraTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM CERA shared wallet exact receipt replay and reconnect never add twice",GrantReplay);
        yield return("GM CERA unauthorized targets overflow rollback and canceled plans leave wallet unchanged",Rejected);
        yield return("GM CERA current-user operator pipe submits existing owner and cold verifies committed result",OperatorPipe);
    }
    private static LocalGmCeraGrantCommand Intent(long amount=10000000)=>new("local",1,amount,Guid.NewGuid(),"用户授权的独立测试点券发放");
    private static async Task<LocalGmOutcome> Grant(LocalGmGameTests.Fixture f,LocalGmCeraGrantCommand intent)=>
        (LocalGmOutcome)f.Apply(await f.Executor().ExecuteAsync(intent,f.Context,default)).Outcome!;
    private static async Task GrantReplay()
    {
        var f=await LocalGmGameTests.New("cera-replay");var before=f.Assets;var character=f.Account.Selected!;var intent=Intent();
        Check.Equal(LocalGmStatus.Granted,(await Grant(f,intent)).Result);
        Check.Equal(before.Cera+intent.Amount,f.Assets.Cera);Check.Equal(f.Assets.Cera,f.Account.Cera);
        Check.Equal(before.AccountRevision+1,f.Assets.AccountRevision);Check.Equal(before.Revision+1,f.Assets.Revision);
        Check.Equal(character.Gameplay,f.Account.Selected!.Gameplay);
        Check.True(LocalItemRules.SameAssets(before,f.Assets with {Cera=before.Cera,AccountRevision=before.AccountRevision,Receipts=before.Receipts}));
        string key=$"gm-cera:{intent.OperationId:N}";var receipt=f.Assets.Receipts[key];
        var input=JsonSerializer.Deserialize<LocalGmCeraAuditInput>(receipt.Input)!;var result=JsonSerializer.Deserialize<LocalGmCeraAuditResult>(receipt.Result)!;
        Check.Equal(intent.OperationId,input.OperationId);Check.Equal(intent.Amount,result.Amount);Check.Equal(before.Cera,result.Before);
        Check.Equal(f.Assets.Cera,result.After);Check.Equal(character.Revision,result.CharacterRevision);Check.True(receipt.Grants.IsEmpty);
        var committed=f.Assets;Check.Equal(LocalGmStatus.Replay,(await Grant(f,intent)).Result);await f.ColdUnchanged(committed);
        Check.Equal(LocalGmStatus.Rejected,(await Grant(f,intent with {Amount=intent.Amount+1})).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Grant(f,intent with {Reason="different authorization"})).Result);await f.ColdUnchanged(committed);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);committed=f.Assets;
        Check.Equal(LocalGmStatus.Replay,(await Grant(f,intent)).Result);await f.ColdUnchanged(committed);
        Check.Equal(intent.Amount,f.Assets.Cera);Check.Equal(receipt.Input,f.Assets.Receipts[key].Input);Check.Equal(receipt.Result,f.Assets.Receipts[key].Result);
    }
    private static async Task Rejected()
    {
        var f=await LocalGmGameTests.New("cera-rejected");var before=f.Assets;var intent=Intent();
        var forbidden=await f.Executor(policy:new LocalGmPolicy([])).ExecuteAsync(intent,f.Context,default);
        Check.Equal(LocalGmStatus.Forbidden,((LocalGmOutcome)forbidden.Outcome!).Result);Check.True(forbidden.Prepared is null);
        foreach(var wrong in new[]{intent with {Character=2},intent with {Account="other"},intent with {Amount=0},intent with {Amount=-1},
            intent with {Amount=(long)int.MaxValue+1},intent with {OperationId=Guid.Empty},intent with {Reason=""},intent with {Reason="bad\nreason"}})
            Check.Equal(LocalGmStatus.Rejected,(await Grant(f,wrong)).Result);
        await f.ColdUnchanged(before);
        var plan=await f.Executor().ExecuteAsync(intent,f.Context,default);Check.True(plan.Prepared is not null);plan.Prepared!.Dispose();await f.ColdUnchanged(before);
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString()))
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER cera_fail BEFORE UPDATE OF receipts_json ON local_entry_characters WHEN NEW.receipts_json<>OLD.receipts_json BEGIN SELECT RAISE(ABORT,'CERA rollback'); END;";sql.ExecuteNonQuery();}
        Check.Equal(LocalGmStatus.PersistenceFailure,(await Grant(f,intent)).Result);await f.ColdUnchanged(before);
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString()))
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="DROP TRIGGER cera_fail";sql.ExecuteNonQuery();}
        await f.Save(f.Account.Selected!,f.Assets with {Cera=int.MaxValue-10});before=f.Assets;
        Check.Equal(LocalGmStatus.Rejected,(await Grant(f,Intent(11))).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Granted,(await Grant(f,Intent(10))).Result);Check.Equal((long)int.MaxValue,f.Assets.Cera);
        before=f.Assets;using(var takeover=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))takeover.Commit();
        Check.Equal(LocalGmStatus.LeaseLost,(await Grant(f,Intent(1))).Result);
    }
    private sealed record Seed : SessionCommand;
    private sealed record SeedOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) : IModuleOutcome
    {public string Status=>"OperatorSeed";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Executor : ICommandExecutor
    {
        public LocalGmGameTests.Fixture Fixture=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is Seed
            ?ValueTask.FromResult(new CommandEffect("OperatorSeed",new SeedOutcome(Fixture.Account,Fixture.Assets)))
            :Fixture.Executor().ExecuteAsync(command,context,token);
    }
    private static async Task OperatorPipe()
    {
        if(!OperatingSystem.IsWindows())return;
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        executor.Fixture=await LocalGmGameTests.New("cera-pipe",owner.Id);await owner.SubmitAsync(new Seed());
        string root=System.IO.Path.Combine(Program.Work,"operator-"+Guid.NewGuid().ToString("N"));
        using var service=new LocalGmOperatorService(root,new LocalGmPolicy(["local"]),NullLogger<LocalGmOperatorService>.Instance);
        service.Register(owner);await service.StartAsync(default);
        try
        {
            var intent=Intent();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var reply=await LocalGmOperatorService.CallAsync(root,intent,deadline.Token);
            Check.Equal("Granted",reply.Status);Check.True(reply.ReadBack);Check.Equal(intent.Amount,reply.CurrentCera);
            var replay=await LocalGmOperatorService.CallAsync(root,intent,deadline.Token);
            Check.Equal("Replay",replay.Status);Check.True(replay.ReadBack);Check.Equal(reply.CurrentCera,replay.CurrentCera);
            var denied=await LocalGmOperatorService.CallAsync(root,intent with {Account="other"},deadline.Token);Check.Equal("Forbidden",denied.Status);
            var changed=await LocalGmOperatorService.CallAsync(root,intent with {Amount=1},deadline.Token);Check.Equal("Rejected",changed.Status);
            var current=owner.Snapshot.Get<LocalAccountSnapshot>()!;var actual=await executor.Fixture.Store.ReadAssetsAsync(current,deadline.Token);
            Check.Equal(intent.Amount,actual.Cera);Check.Equal(1,actual.Receipts.Count);
        }
        finally{await service.StopAsync(default);}
    }
}
