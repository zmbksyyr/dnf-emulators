using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalTeleportTests
{
    internal static readonly LocalItemTemplate Item=new(490701707,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,1,new string('A',64))
        {WeaponQualification=LocalWeaponQualification.None};
    internal static readonly LocalTownPoint Arrival=new(39,0,582,177,5);
    internal sealed class Catalog : ILocalTeleportCatalog
    {public LocalTeleportDefinition? Get(uint id)=>id==Item.TemplateId?new(Item,10000,[Arrival],new string('B',64)):null;}
    internal sealed class Towns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38&&area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==38&&area==1||town==39&&area==0;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Teleport potion transaction failure tamper cooldown ownership and reload preserve item and position",Transactions);
    }
    internal static Task Seed(LocalGmGameTests.Fixture f)=>f.Save(f.Account.Selected!,
        LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Item,2,new(0,0))));
    private static async Task Transactions()
    {
        var f=await LocalGmGameTests.New("teleport-transaction");await Seed(f);long now=2000000000000;
        var catalog=new Catalog();var towns=new Towns();var use=new LocalTeleportCommand(1,3,Item.TemplateId,0,39,0,32767,32767);
        var executor=new LocalTeleportExecutor(f.Store,catalog,towns,new FoundationExecutor(),()=>now);
        var before=f.Assets;var character=f.Account.Selected!;
        var plan=LocalTeleportRules.Plan(f.Account,before,use,catalog.Get(Item.TemplateId)!,now,towns);
        var explicitPoint=LocalTeleportRules.Plan(f.Account,before,use with {X=600,Y=200},catalog.Get(Item.TemplateId)!,now,towns);
        Check.Equal(new LocalTownPoint(39,0,600,200,5),LocalTownRules.Point(explicitPoint.Character));
        await Check.ThrowsAsync<InvalidDataException>(async()=>
            {using var w=await f.Store.PrepareTeleportAsync(f.Account,before,plan with {Character=plan.Character with {Level=100}},default);});
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString()))
        {db.Open();using var cmd=db.CreateCommand();cmd.CommandText="CREATE TRIGGER teleport_fail BEFORE UPDATE OF town ON local_entry_characters BEGIN SELECT RAISE(ABORT,'teleport rollback'); END;";cmd.ExecuteNonQuery();}
        var failed=(LocalTeleportOutcome)f.Apply(await executor.ExecuteAsync(use,f.Context,default)).Outcome!;
        Check.True(failed.Result==LocalTeleportStatus.PersistenceFailure,failed.Reason??failed.Result.ToString());await f.ColdUnchanged(before);
        Check.Equal(LocalTownRules.Point(character),LocalTownRules.Point((await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!));
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString()))
        {db.Open();using var cmd=db.CreateCommand();cmd.CommandText="DROP TRIGGER teleport_fail";cmd.ExecuteNonQuery();}
        var used=(LocalTeleportOutcome)f.Apply(await executor.ExecuteAsync(use,f.Context,default)).Outcome!;
        Check.Equal(LocalTeleportStatus.Used,used.Result);Check.Equal(1U,f.Assets.Items.Single().Count);
        Check.Equal(Arrival,LocalTownRules.Point(f.Account.Selected!));Check.Equal(now,f.Account.Selected!.Gameplay.TeleportPotionUsedAt);
        var replayContext=new CommandContext(f.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets)
            .Add(typeof(LocalTeleportReplay),used.Replay!).Add(typeof(LocalTownRecovery),used.Recovery!)));
        Check.Equal(LocalTeleportStatus.Replay,((LocalTeleportOutcome)(await executor.ExecuteAsync(use,replayContext,default)).Outcome!).Result);
        Check.Equal(LocalTeleportStatus.Rejected,((LocalTeleportOutcome)(await executor.ExecuteAsync(use with {Sequence=2},f.Context,default)).Outcome!).Result);
        Check.Equal(LocalTeleportStatus.Rejected,((LocalTeleportOutcome)(await executor.ExecuteAsync(use with {Town=76},f.Context,default)).Outcome!).Result);
        var restored=await new SqliteStateStore(f.Path).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(Arrival,LocalTownRules.Point(restored.Selected!));Check.Equal(now,restored.Selected!.Gameplay.TeleportPotionUsedAt);
        Check.Equal(1U,(await f.Store.ReadAssetsAsync(restored,default)).Items.Single().Count);
        using(var takeover=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))takeover.Commit();
        now+=10001;Check.Equal(LocalTeleportStatus.LeaseLost,((LocalTeleportOutcome)(await executor.ExecuteAsync(use,f.Context,default)).Outcome!).Result);
        var dto=LocalTeleportPackets.Read(Convert.FromHexString("03008B833F1D002700000000FF7FFF7F"));
        Check.Equal(Item.TemplateId,dto.TemplateId);Check.Equal(39U,dto.Town);Check.Equal((ushort)32767,dto.X);
        Check.Throws<ProtocolException>(()=>LocalTeleportPackets.Read(new byte[15]));
        Check.Throws<ProtocolException>(()=>LocalTeleportPackets.Read(Convert.FromHexString("41008B833F1D072700000000FF7FFF7F")));
    }
}
