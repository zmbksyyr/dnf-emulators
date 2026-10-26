using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Microsoft.Extensions.Logging.Abstractions;

namespace Serve100.Tests;

internal static partial class LocalGmCeraTests
{
    private static async Task WisdomSupply()
    {
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        var f=executor.Fixture=await LocalGmGameTests.New("wisdom-supply",owner.Id);
        var c=f.Account.Selected!;
        await f.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=84,FatigueLimit=156}}},f.Assets);
        var template=new LocalItemTemplate(LocalWisdomRules.Ticket,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new('A',64));
        // The executor's ordinary synthetic template resolver does not own this ID.
        var command=new LocalGmWisdomSupplyCommand("local",1,1000,Guid.Parse("31530001-1234-5678-9876-123456789abc"),"用户授权测试补给");
        var game=new LocalGmExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),id=>id==LocalWisdomRules.Ticket?template:null,new(["local"]),new FoundationExecutor());
        async Task<LocalGmOutcome> Run(LocalGmWisdomSupplyCommand intent)=>
            (LocalGmOutcome)f.Apply(await game.ExecuteAsync(intent,f.Context,default)).Outcome!;
        var before=f.Assets;var beforeCharacter=f.Account.Selected!;
        var forbidden=new LocalGmExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),_=>template,new([]),new FoundationExecutor());
        Check.Equal(LocalGmStatus.Forbidden,((LocalGmOutcome)(await forbidden.ExecuteAsync(command,f.Context,default)).Outcome!).Result);
        await f.ColdUnchanged(before);
        var discarded=await game.ExecuteAsync(command,f.Context,default);discarded.Prepared!.Dispose();await f.ColdUnchanged(before);
        SupplySql(f.Path,"CREATE TRIGGER fail_wisdom_supply BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'supply'); END;");
        Check.Equal(LocalGmStatus.PersistenceFailure,(await Run(command)).Result);await f.ColdUnchanged(before);
        Check.Equal((ushort)84,f.Account.Selected!.Gameplay.Progression.Fatigue);
        SupplySql(f.Path,"DROP TRIGGER fail_wisdom_supply;");
        Check.Equal(LocalGmStatus.Granted,(await Run(command)).Result);var committed=f.Assets;
        Check.Equal((ushort)156,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(1000u,LocalItemRules.All(committed).Single(i=>i.Template.TemplateId==LocalWisdomRules.Ticket).Count);
        Check.Equal(before.Receipts.Count+1,committed.Receipts.Count);
        Check.Equal(beforeCharacter.Gameplay.Quests,f.Account.Selected.Gameplay.Quests);
        Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);await f.ColdUnchanged(committed);
        foreach(var invalid in new[]{command with {StoneCount=999},command with {Character=2},command with {Reason="changed"},command with {OperationId=Guid.NewGuid()},command with {StoneCount=0},command with {StoneCount=10001}})
            Check.Equal(LocalGmStatus.Rejected,(await Run(invalid)).Result);
        await f.ColdUnchanged(committed);
        await f.Save(f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with
            {Progression=f.Account.Selected.Gameplay.Progression with {Fatigue=148}}},f.Assets);
        Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);Check.Equal((ushort)148,f.Account.Selected!.Gameplay.Progression.Fatigue);
        await f.ColdUnchanged(f.Assets);
        using(var login=await f.Store.PrepareLoginAsync(owner.Id,default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);Check.Equal((ushort)148,f.Account.Selected!.Gameplay.Progression.Fatigue);
        if(OperatingSystem.IsWindows())
        {
            executor.Inner=game;await owner.SubmitAsync(new Seed());
            string root=System.IO.Path.Combine(Program.Work,"operator-supply-"+Guid.NewGuid().ToString("N"));
            using var service=new LocalGmOperatorService(root,new(["local"]),NullLogger<LocalGmOperatorService>.Instance);
            service.Register(owner);await service.StartAsync(default);
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var next=command with {OperationId=Guid.Parse("31530001-2345-6789-9876-123456789abc"),StoneCount=5};
                var reply=await LocalGmOperatorService.CallWisdomSupplyAsync(root,next,deadline.Token);
                Check.Equal("Granted",reply.Status);Check.True(reply.ReadBack);Check.Equal((ushort)156,reply.CurrentFatigue);
                Check.Equal(5u,reply.WisdomSupply!.StoneCount);
                var replay=await LocalGmOperatorService.CallWisdomSupplyAsync(root,next,deadline.Token);
                Check.Equal("Replay",replay.Status);Check.True(replay.ReadBack);
                Check.Equal("Forbidden",(await LocalGmOperatorService.CallWisdomSupplyAsync(root,next with {Account="other"},deadline.Token)).Status);
                var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
                var actual=await f.Store.ReadAssetsAsync(account,default);
                Check.Equal(1005u,LocalItemRules.All(actual).Single(i=>i.Template.TemplateId==LocalWisdomRules.Ticket).Count);
            }
            finally{await service.StopAsync(default);}
        }
    }
    private static void SupplySql(string path,string sql)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();
        using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();
    }
}
