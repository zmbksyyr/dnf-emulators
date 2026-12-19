using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class ValleyTowerTowns:ILocalTownRoutes
    {
        public bool IsRoom(ushort t,ushort a)=>false;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint a,LocalTownPoint b,byte l)=>true;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
        public int? DungeonGate(ushort t,ushort a)=>LocalValleyTowerRules.Gate;
    }

    // 通用副本流程的最小入口回归:选择→C1/16→加载→清第一间→移动→清Boss房。
    // 不使用任何亡者峡谷专属协议或状态字段,只验证目录许可已把7601交给现有流程。
    internal static async Task ValleyTowerEntryFlow()
    {
        var catalog=ValleyTowerTests.ActualCatalog();
        var f=await Seed("valley-tower-entry");
        var character=f.Account.Selected! with {Level=100,Gameplay=f.Account.Selected!.Gameplay with
            {Progression=f.Account.Selected.Gameplay.Progression with {Fatigue=156,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)}}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=LocalDungeonState.Empty;
        var executor=new LocalDungeonExecutor(f.Store,new ValleyTowerTowns(),catalog,new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Exec(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;

        // 祭坛只有在目录中可见,选择/进入都不得获得许可或产生运行状态。
        Check.Equal(LocalDungeonStatus.Rejected,(await Exec(new LocalDungeonSelectCommand(11006))).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await Exec(new LocalDungeonSelectCommand(11007))).Result);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
        Check.Equal(LocalDungeonStatus.SelectorOpened,(await Exec(new LocalDungeonSelectCommand(0))).Result);
        Check.Equal(LocalDungeonPhase.Selecting,f.Run.Phase);
        Check.Equal(100,f.Run.Gate);
        Check.True(f.Run.Permissions.SequenceEqual(new uint[]{7601}));
        Check.Equal(LocalDungeonStatus.Rejected,(await Exec(new LocalDungeonSelectCommand(11006))).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await Exec(new LocalDungeonEnterCommand(11007,true,0))).Result);
        Check.Equal(LocalDungeonPhase.Selecting,f.Run.Phase);
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,(await Exec(new LocalDungeonSelectCommand(7601))).Result);

        long revision=f.Account.Selected!.Revision;ushort fatigue=f.Account.Selected.Gameplay.Progression.Fatigue;
        var enter=new LocalDungeonEnterCommand(7601,true,0);
        var started=await Exec(enter);
        Check.Equal(LocalDungeonStatus.EntryStarted,started.Result);
        Check.Equal(7601U,f.Run.Definition!.Id);
        Check.Equal(2,f.Run.Definition.Rooms.Length);
        Check.Equal((byte)100,f.Run.RewardLevel);
        Check.Equal(LocalDungeonPhase.Loading,f.Run.Phase);
        Check.Equal(fatigue,f.Account.Selected.Gameplay.Progression.Fatigue);
        Check.Equal((ushort)0,f.Run.Definition.EntryFatigueCost);
        Check.Equal((ushort)0,f.Run.Definition.RoomFatigueCost);
        var runId=f.Run.RunId;
        Check.Equal(LocalDungeonStatus.EntryReplay,(await Exec(enter)).Result);
        Check.Equal(runId,f.Run.RunId);
        Check.Equal(revision,f.Account.Selected.Revision);
        await Exec(new LocalDungeonLoadedCommand());
        Check.Equal(LocalDungeonPhase.Ready,f.Run.Phase);

        ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        for(int i=0;i<f.Run.Room!.Monsters.Length;i++)await Kill(f,(ushort)(first+i));
        Check.True(f.Run.ClearedRooms.Contains((f.Run.Room.X,f.Run.Room.Y)));
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Exec(new LocalDungeonMoveCommand(1,0))).Result);
        await Exec(new LocalDungeonLoadedCommand());
        Check.Equal(LocalDungeonPhase.Ready,f.Run.Phase);
        Check.Equal(450002U,f.Run.Room.MapId);
        Check.True(f.Run.Room.Monsters.Any(monster=>monster.Type==3));
        first=LocalDungeonNavigation.ActorBase(f.Run);
        for(int i=0;i<f.Run.Room!.Monsters.Length;i++)await Kill(f,(ushort)(first+i));
        Check.True(f.Run.DungeonCleared);
    }
}
