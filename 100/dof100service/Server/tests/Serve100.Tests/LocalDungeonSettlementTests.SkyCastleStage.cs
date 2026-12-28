using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task SkyCastleStageSettlement()
    {
        // 12308 的两张地图共用 (2,0)，但有 5 + 9 个生成位置。旧编号把舞台
        // 第 6、7 个演员和已清过的另一房间同时分给 419、420，C46 回读错图。
        var stage=new LocalDungeonRoom(2,0,100001178,[
            new(109011615,99,0,false),new(109011617,99,0,false),new(109011616,99,0,false),new(109011000,99,0,false),
            new(109011172,99,0),new(109011304,99,0),new(109011306,99,0),new(109011170,99,0),new(109011607,99,3)])
            {IndependentStage=true};
        var source=new LocalDungeonRoom(2,0,100001177,[
            new(109011616,99,0,false),new(109011615,99,0,false),new(109011617,99,0,false),new(109011000,99,0,false),
            new(1,99,0)]){CinematicLayer=stage};
        var later=new LocalDungeonRoom(2,1,100001160,[new(109011598,99,0),new(109011599,99,0)]);
        var quest=new LocalQuestDefinition(12308,LocalQuestKind.ClearMap,-1,[100001178],new string('D',64),
            0,255,-1,-1,-1,"epic",0,[],[],[],[],[],[],[],[],null){DestinationDungeons=[100000326]};
        var f=await Seed("sky-castle-stage",source,quests:new LocalGameplayRulesTests.QuestCatalog(quest),dungeonId:100000326);
        var definition=f.Run.Definition! with {MazeIndex=5,BossX=2,BossY=0,Rooms=[source,later],
            QuestConnections=ImmutableHashSet.Create((ushort)12308),DisableDrops=true,DisableClearReward=true,UsesOrdinaryRewards=false};
        // 地图编号本身不能把未标记的电影层变成战斗层。
        var unmarked=source with {CinematicLayer=stage with {IndependentStage=false}};
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.OrderedRooms(
            definition with {Start=unmarked,Rooms=[unmarked,later]}));
        f.Run=f.Run with {Definition=definition,ActorFirst=414,Room=later,
            Visited=[(2,0),(2,1)],InitializedRooms=[(2,0),(2,1)]};
        Check.Equal((ushort)428,LocalDungeonNavigation.ActorBase(f.Run));
        await Kill(f,428);await Kill(f,429);
        f.Run=f.Run with {Room=source};
        Check.Equal((ushort)414,LocalDungeonNavigation.ActorBase(f.Run));
        await Kill(f,418);
        Check.True(f.Run.ClearedRooms.Contains((2,0))&&!f.Run.DungeonCleared);
        Check.Equal(1u,f.Account.Selected!.Gameplay.Quests.Active[12308].Remaining[0]);
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        var move=await Navigate(new LocalDungeonMoveCommand(2,0){Layer=true,Sequence=47});
        Check.True(move.Result==LocalDungeonStatus.RoomStarted,move.Reason??move.Status);
        Check.Equal((ushort)419,LocalDungeonNavigation.SceneActorBase(f.Run));
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        Check.True(!f.Run.InCinematicLayer&&f.Run.Room==stage&&!f.Run.ClearedRooms.Contains((2,0)));
        Check.Equal((ushort)419,LocalDungeonNavigation.ActorBase(f.Run));
        Check.Equal((ushort)428,LocalDungeonNavigation.ActorBase(f.Run with {Room=later}));
        foreach(ushort actor in new ushort[]{423,424,425,426})await Kill(f,actor);
        Check.True(!f.Run.DungeonCleared);
        Check.Equal(1u,f.Account.Selected!.Gameplay.Quests.Active[12308].Remaining[0]);
        await Kill(f,427);
        Check.True(f.Run.DungeonCleared);
        Check.Equal(0u,f.Account.Selected!.Gameplay.Quests.Active[12308].Remaining[0]);
        Check.True(f.Run.DeadActors.SetEquals([418,423,424,425,426,427,428,429]));
        Check.Equal(11u,LocalDungeonSettlementRules.RewardWeight(f.Account,f.Assets,f.Run));
        var confirmation=await Execute(f,Confirmation(427,f.Account.Selected.Id));
        Check.True(confirmation.Result==LocalDungeonSettlementStatus.Entered,confirmation.Reason??confirmation.Result.ToString());
        var play=await Execute(f,Play());
        Check.True(play.Result==LocalDungeonSettlementStatus.Completed,play.Reason??play.Result.ToString());
        long revision=f.Account.Selected.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);
        Check.Equal(revision,f.Account.Selected.Revision);
    }
}
