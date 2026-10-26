using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class LocalGmCeraTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM Wisdom supply exact grant fatigue rollback identity replay and cold load",WisdomSupply);
        yield return("GM CERA shared wallet exact receipt replay and reconnect never add twice",GrantReplay);
        yield return("GM CERA unauthorized targets overflow rollback and canceled plans leave wallet unchanged",Rejected);
        yield return("GM CERA current-user operator pipe submits existing owner and cold verifies committed result",OperatorPipe);
        yield return("GM wallet combined grant rollback overflow identity fences and exact persisted replay",WalletGrant);
        yield return("GM wallet current-user pipe grants both balances and cold verifies one receipt",WalletPipe);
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
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER cera_fail BEFORE UPDATE OF receipts_json ON local_character_receipts WHEN NEW.receipts_json<>OLD.receipts_json BEGIN SELECT RAISE(ABORT,'CERA rollback'); END;";sql.ExecuteNonQuery();}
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
    private sealed class WalletCarry : ILocalAssetCarryPolicy
    {public long GoldCarryLimit(byte level)=>10000;public long ItemWeight(uint template)=>0;}
    private static LocalGmWalletGrantCommand WalletIntent(ushort character=1)
    {
        byte[] bytes=Guid.NewGuid().ToByteArray();System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes,character);bytes[2]=0x57;bytes[3]=0x31;
        return new("local",character,10000000,1000000000,new Guid(bytes),"用户授权的独立测试组合钱包发放");
    }
    private static async Task WalletGrant()
    {
        var f=await LocalGmGameTests.New("wallet",carry:new WalletCarry());var intent=WalletIntent();var before=f.Assets;
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanChange(f.Account,before,[],[],new(Gold:1000000000)));
        async Task<LocalGmOutcome> Run(LocalGmWalletGrantCommand command)=>
            (LocalGmOutcome)f.Apply(await f.Executor().ExecuteAsync(command,f.Context,default)).Outcome!;
        var disabled=await f.Executor(policy:new LocalGmPolicy([])).ExecuteAsync(intent,f.Context,default);
        Check.Equal(LocalGmStatus.Forbidden,((LocalGmOutcome)disabled.Outcome!).Result);
        foreach(var bad in new[]{intent with {Character=2},intent with {Account="other"},intent with {OperationId=Guid.NewGuid()},
            intent with {CeraAmount=-1},intent with {GoldAmount=(long)int.MaxValue+1},intent with {CeraAmount=0,GoldAmount=0},intent with {Reason=""}})
            Check.Equal(LocalGmStatus.Rejected,(await Run(bad)).Result);
        var plan=await f.Executor().ExecuteAsync(intent,f.Context,default);Check.True(plan.Prepared is not null);plan.Prepared!.Dispose();await f.ColdUnchanged(before);
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString()))
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER wallet_fail BEFORE UPDATE OF receipts_json ON local_character_receipts WHEN NEW.receipts_json<>OLD.receipts_json BEGIN SELECT RAISE(ABORT,'wallet rollback'); END;";sql.ExecuteNonQuery();}
        Check.Equal(LocalGmStatus.PersistenceFailure,(await Run(intent)).Result);await f.ColdUnchanged(before);
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString()))
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="DROP TRIGGER wallet_fail";sql.ExecuteNonQuery();}
        Check.Equal(LocalGmStatus.Granted,(await Run(intent)).Result);
        Check.Equal(before.Cera+intent.CeraAmount,f.Assets.Cera);Check.Equal(before.Gold+intent.GoldAmount,f.Assets.Gold);
        Check.True(LocalItemRules.SameAssets(before,f.Assets with {Gold=before.Gold,Cera=before.Cera,AccountRevision=before.AccountRevision,Receipts=before.Receipts}));
        var actual=f.Assets;Check.Equal(LocalGmStatus.Replay,(await Run(intent)).Result);await f.ColdUnchanged(actual);
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanChange(f.Account,actual,[],[],new(Gold:1)));
        var paid=LocalAssetMutations.PlanChange(f.Account,actual,[],[],new(Gold:-1));Check.Equal(actual.Gold-1,paid.Gold);
        Check.Equal(LocalGmStatus.Rejected,(await Run(intent with {GoldAmount=1})).Result);await f.ColdUnchanged(actual);
        Check.Equal(LocalGmStatus.Rejected,(await Run(WalletIntent() with {GoldAmount=int.MaxValue})).Result);await f.ColdUnchanged(actual);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);actual=f.Assets;
        Check.Equal(LocalGmStatus.Replay,(await Run(intent)).Result);await f.ColdUnchanged(actual);
    }
    private static async Task WalletPipe()
    {
        if(!OperatingSystem.IsWindows())return;
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        var fixture=executor.Fixture=await LocalGmGameTests.New("wallet-pipe",owner.Id);
        var first=fixture.Account.Selected!;var template=new LocalCharacterTemplate(first.Job,first.Stats,first.StoredResourceHash){Gameplay=first.Gameplay};
        using(var list=await fixture.Store.PrepareSaveAsync(fixture.Account,fixture.Account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();fixture.Account=list.Proposed;}
        foreach(string name in new[]{"WalletTwo","WalletThree"})
        {using var create=await fixture.Store.PrepareCreateAsync(fixture.Account,name,template,1,default);create.Commit();fixture.Account=create.Proposed;}
        using(var select=await fixture.Store.PrepareSaveAsync(fixture.Account,fixture.Account with {Phase=LocalEntryPhase.TownReady,Selected=fixture.Account.Characters.Single(c=>c.Id==3)},false,default))
        {select.Commit();fixture.Account=select.Proposed;}
        fixture.Assets=await fixture.Store.ReadAssetsAsync(fixture.Account,default);await owner.SubmitAsync(new Seed());
        string root=System.IO.Path.Combine(Program.Work,"operator-wallet-"+Guid.NewGuid().ToString("N"));
        using var service=new LocalGmOperatorService(root,new LocalGmPolicy(["local"]),NullLogger<LocalGmOperatorService>.Instance);
        service.Register(owner);await service.StartAsync(default);
        try
        {
            var intent=WalletIntent(3);using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var reply=await LocalGmOperatorService.CallWalletAsync(root,intent,deadline.Token);
            Check.Equal("Granted",reply.Status);Check.True(reply.ReadBack);Check.Equal(intent.CeraAmount,reply.CurrentCera);
            Check.Equal(intent.GoldAmount,reply.CurrentGold);Check.Equal(0L,reply.WalletGrant!.GoldBefore);
            var replay=await LocalGmOperatorService.CallWalletAsync(root,intent,deadline.Token);
            Check.Equal("Replay",replay.Status);Check.True(replay.ReadBack);Check.Equal(reply.CurrentGold,replay.CurrentGold);
            Check.Equal("Forbidden",(await LocalGmOperatorService.CallWalletAsync(root,intent with {Account="other"},deadline.Token)).Status);
            Check.Equal("Rejected",(await LocalGmOperatorService.CallWalletAsync(root,intent with {Character=2},deadline.Token)).Status);
            var actual=await executor.Fixture.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,deadline.Token);
            Check.Equal(intent.CeraAmount,actual.Cera);Check.Equal(intent.GoldAmount,actual.Gold);Check.Equal(1,actual.Receipts.Count);
        }
        finally{await service.StopAsync(default);}
    }
    private sealed record SeedOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) : IModuleOutcome
    {public string Status=>"OperatorSeed";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Executor : ICommandExecutor
    {
        public LocalGmGameTests.Fixture Fixture=null!;
        public ICommandExecutor? Inner;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is Seed
            ?ValueTask.FromResult(new CommandEffect("OperatorSeed",new SeedOutcome(Fixture.Account,Fixture.Assets)))
            :(Inner??Fixture.Executor()).ExecuteAsync(command,context,token);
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
