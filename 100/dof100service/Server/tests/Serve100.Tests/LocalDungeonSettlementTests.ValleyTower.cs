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

    // 实际 PVF 入场、加载、清房、最后一只领主结算、重读贮藏箱。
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

        Check.Equal(LocalDungeonStatus.SelectorOpened,(await Exec(new LocalDungeonSelectCommand(0))).Result);
        Check.Equal(LocalDungeonPhase.Selecting,f.Run.Phase);
        Check.Equal(100,f.Run.Gate);
        Check.True(f.Run.Permissions.SequenceEqual(new uint[]{7601,11006,11007}));
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,(await Exec(new LocalDungeonSelectCommand(11006))).Result);
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,(await Exec(new LocalDungeonSelectCommand(11007))).Result);
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,(await Exec(new LocalDungeonSelectCommand(7601))).Result);

        ushort fatigue=f.Account.Selected!.Gameplay.Progression.Fatigue;
        var enter=new LocalDungeonEnterCommand(7601,true,0);
        var started=await Exec(enter);
        Check.Equal(LocalDungeonStatus.EntryStarted,started.Result);
        Check.Equal(7601U,f.Run.RequestedDungeon);
        var admission=f.Run.DazzlementEntry!;
        Check.Equal(admission.Dungeon,f.Run.Definition!.Id);
        Check.True(f.Run.Definition.Rooms.Length is 1 or 2);
        long revision=f.Account.Selected.Revision;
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

        if(f.Run.Definition.Rooms.Length==2)
        {
            var firstRoom=f.Run.Room!;
            ushort first=LocalDungeonNavigation.ActorBase(f.Run);
            for(int i=0;i<firstRoom.Monsters.Length;i++)await Kill(f,(ushort)(first+i));
            Check.True(f.Run.ClearedRooms.Contains((firstRoom.X,firstRoom.Y)));
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Exec(new LocalDungeonMoveCommand(1,0))).Result);
            await Exec(new LocalDungeonLoadedCommand());
            Check.Equal(LocalDungeonPhase.Ready,f.Run.Phase);
        }
        ushort bossBase=LocalDungeonNavigation.ActorBase(f.Run);
        var bosses=f.Run.Room!.Monsters.Select((m,i)=>(m,i)).Where(x=>x.m.Type==3).ToArray();
        foreach(var (_,i) in bosses)
        {
            Check.True(!f.Run.DungeonCleared);
            await Kill(f,(ushort)(bossBase+i));
        }
        Check.True(f.Run.DungeonCleared);
        var history=await f.Store.ReadAbaddonHistoryAsync(f.Account,default);
        var board=LocalDazzlement.Board(history,f.Account.Selected!.Id,admission.Day);
        Check.True(board.ClearedToday&&board.CurrentDepth==1&&board.Box.Fixed==admission.Fixed);
        Check.True(board.Box.Items.SequenceEqual(admission.Prizes));
        var result=await Execute(f,Play());
        Check.True(result.Result==LocalDungeonSettlementStatus.NoResult&&result.Apply);
        Check.Equal((ushort)(bossBase+bosses[^1].i),result.Settlement!.BossActor);
        Check.True(!(await Execute(f,Play())).Apply);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonSettlementExitCommand(1,0,[1,0,1]))).Result);
        var exit=await Execute(f,new LocalDungeonSettlementExitCommand(1,3,[1,3,1]));
        Check.Equal(LocalDungeonSettlementStatus.Exited,exit.Result);
    }
}
