using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task DarkDimensionPvF()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var towns=new LocalTownRoutes(resources);
        var catalog=new LocalDungeonCatalog(resources);
        var items=new LocalPvfItemTemplates(resources);
        foreach(uint id in new[]{LocalDarkDimension.TraceReward,LocalDarkDimension.FloorBox,LocalDarkDimension.VictoryBox})
        {
            items.PrepareGm(id);Check.True(items.Get(id)!=null,$"Missing item {id}");
        }
        var f=await StormFixture("dark-dimension");
        var c=f.Account.Selected!;
        Check.True(catalog.AvailableForCharacter(188,c).IsEmpty);
        var hero=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Cleared=c.Gameplay.Quests.Cleared.SetItem(12217,1).SetItem(8682,1).SetItem(8751,1)}}};
        using(var change=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,f.Assets,default))
        {change.Commit();f.Account=change.ProposedAccount;f.Assets=change.ProposedAssets;}
        hero=f.Account.Selected!;
        foreach(var point in new LocalTownPoint[]{new(48,0,543,255,5),new(115,0,862,345,5),new(79,0,1080,360,5),new(47,0,474,234,5)})
            Check.True(towns.AllowsPosition(hero,point),$"Bad channel arrival: {point}");
        Check.Equal(LocalEmpireArenaRules.Gate,towns.DungeonGate(48,0)!.Value);
        Check.Equal(187,towns.DungeonGate(77,0)!.Value);
        Check.Equal(188,towns.DungeonGate(79,1)!.Value);
        Check.Equal(201,towns.DungeonGate(115,1)!.Value);
        Check.Equal(262,towns.DungeonGate(47,2)!.Value);
        Check.Equal(21,catalog.AvailableForCharacter(188,hero).Length);
        foreach(uint id in LocalDarkDimension.Dungeons)
        {
            int variants=id switch {9650=>24,<400000902=>3,<400000907=>4,<400000912=>12,_=>24};
            for(uint seed=0;seed<variants;seed++)
            {
                var maze=catalog.GetForCharacter(188,id,hero,0,[],0,seed);
                Check.True(maze is {PartyLimit:1,RoomFatigueCost:0}&&maze.MazeIndex==seed&&maze.Id==id,$"Invalid maze {id}/{seed}");
            }
        }
        hero=hero with {Town=79,Area=1,X=180,Y=250,Revision=hero.Revision+1};
        using(var position=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=hero,Characters=[hero]},false,default))
        {position.Commit();f.Account=position.Proposed;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);}
        f.Run=LocalDungeonState.Empty;
        var executor=new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Dungeon(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
        var combat=new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
            new FoundationExecutor(),true,questItems:items.Get);
        async Task Clear(uint requested,uint actual,ushort fatigue)
        {
            var enter=new LocalDungeonEnterCommand(requested,true,0);
            var started=await Dungeon(enter);
            Check.True(started.Result==LocalDungeonStatus.EntryStarted,started.Reason??"Admission failed");
            Check.Equal(actual,f.Run.Definition!.Id);
            Check.Equal(LocalDungeonStatus.EntryReplay,(await Dungeon(enter)).Result);
            Check.Equal(fatigue,f.Account.Selected!.Gameplay.Progression.Fatigue);
            foreach(var room in f.Run.Definition.Rooms.Where(r=>r.Y==0).OrderBy(r=>r.X))
            {
                if(room.X!=0)Check.Equal(LocalDungeonStatus.RoomStarted,(await Dungeon(new LocalDungeonMoveCommand(room.X,room.Y))).Result);
                Check.Equal(LocalDungeonStatus.Loaded,(await Dungeon(new LocalDungeonLoadedCommand())).Result);
                ushort first=LocalDungeonNavigation.ActorBase(f.Run);
                for(int i=0;i<room.Monsters.Length;i++)
                {
                    var result=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(Death((ushort)(first+i),hero.Id),f.Context,default)).Outcome!;
                    Check.True(result.Result==LocalDungeonCombatStatus.Accepted,result.Reason??"Death rejected");
                }
            }
            Check.True(f.Run.DungeonCleared);
        }
        Check.Equal(LocalDungeonStatus.SelectorOpened,(await Dungeon(new LocalDungeonSelectCommand(0))).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await Dungeon(new LocalDungeonEnterCommand(400000898,true,0))).Result);
        await Clear(9650,9650,148);
        ushort boss=LocalDungeonNavigation.ActorBase(f.Run);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(boss,hero.Id))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,new LocalDungeonSettlementExitCommand(1,2,[1,2]))).Result);
        var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
        f.Apply(await revival.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),f.Context,default));
        var next=await Dungeon(new LocalDungeonSelectCommand(0));
        Check.True(next.Result==LocalDungeonStatus.SelectorOpened,next.Reason??"Cannot reopen");
        await Clear(400000897,400000897,128);
        Check.Equal(LocalDungeonStatus.Rejected,(await Dungeon(new LocalDungeonEnterCommand(400000900,true,0))).Result);
        await Clear(400000897,400000898,128);
        var cold=new SqliteStateStore(f.Path);
        var history=await cold.ReadAbaddonHistoryAsync(f.Account,default);
        var now=DateTimeOffset.UtcNow;
        var board=LocalDarkDimension.Read(history,hero.Id,now);
        Check.True(board is {Guard:145,Next:3,Total:2,Personal:2,TraceCount:1,Awarded:3});
        Check.Equal(3,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.True(LocalDarkDimension.Read(history,hero.Id,now.AddDays(7)) is {Guard:300,Next:1,Total:0,TraceCount:0,Awarded:0});
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,new LocalDungeonSettlementExitCommand(1,2,[1,2]))).Result);
    }
}
