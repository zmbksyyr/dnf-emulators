using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;

namespace Serve100.Tests;

internal static partial class DungeonPassiveCombatTests
{
    // Loading 阶段客户端先报被动物件 C39：旧代码 Accepted no-op 后事实丢失。
    // 这里直接验证 Host 的 pending 保存、C37 后的重放以及去重。
    private static async Task EarlyPassiveReplay()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var bootstrap=new BootstrapPassiveExecutor();
        await using var owner=new GameSession(8,bootstrap);
        uint code=80458;
        var f=await Fixture.Create(standalone:true,owner:owner.Id,standaloneId:3205);bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonCombatExecutor(f.Store,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),
            new LocalQuestsExecutor(f.Store,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor()),true);
        await owner.SubmitAsync(new BootstrapPassive(),deadline.Token);
        var report=Report(Body(code));
        var loading=f.Run with {Phase=LocalDungeonPhase.Loading,InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty};
        Check.True(LocalDungeonCombatModule.IsEarlyPassiveReport(loading,report));
        Check.True(!LocalDungeonCombatModule.IsEarlyPassiveReport(f.Run,report));
        Check.True(!LocalDungeonCombatModule.IsEarlyPassiveReport(loading with {InCinematicLayer=true},report));
        Check.True(!LocalDungeonCombatModule.IsEarlyPassiveReport(loading,Report(Body(code+1))));
        // Same report can be retried by the client; only one replay may remain.
        LocalDungeonCombatModule.HoldEarlyPassive(owner,loading,report);
        LocalDungeonCombatModule.HoldEarlyPassive(owner,loading,report);
        int sends=0;
        var context=new RouteContext(owner,(_,_)=>{sends++;return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        Check.True(await LocalDungeonCombatModule.ReplayEarlyPassiveAsync(context,f.Catalog,91,default));
        var after=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.Equal(0U,after.Gameplay.Quests.Active[3205].Remaining[0]);
        Check.True(after.Gameplay.Quests.Active[3205].Receipts.Any(key=>key.StartsWith("dungeon-passive-death:",StringComparison.Ordinal)));
        Check.True(owner.Snapshot.Get<LocalDungeonState>()!.DeadPassiveObjects.Contains(((byte)0,(byte)0,code)));
        Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
        Check.True(sends>0);
        var revision=after.Revision;
        Check.True(!await LocalDungeonCombatModule.ReplayEarlyPassiveAsync(context,f.Catalog,92,default));
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
    }
}
