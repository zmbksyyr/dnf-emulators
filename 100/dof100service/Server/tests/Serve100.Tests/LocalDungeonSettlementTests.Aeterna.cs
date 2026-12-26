using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task AeternaBattle()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var towns=new LocalTownRoutes(resources);
        var catalog=new LocalDungeonCatalog(resources);
        var world=catalog.Expedition;
        for(byte area=0;area<=54;area++)
        {
            var zone=world.Field(area);
            foreach(var target in zone.Points.Where(x=>x.Group>=0).DistinctBy(x=>x.Group))
            {
                var map=world.Arena(area,target);
                Check.True(map.Rooms.Any(r=>map.IsBossRoom(r)&&r.Monsters.Length>0),$"Empty Aeterna target {area}/{target.Group}");
            }
        }
        var f=await StormFixture("aeterna-field");
        var c=f.Account.Selected!;
        var hero=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Cleared=c.Gameplay.Quests.Cleared.SetItem(8751,1)}}};
        using(var change=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,f.Assets,default))
        {change.Commit();f.Account=change.ProposedAccount;f.Assets=change.ProposedAssets;}
        hero=f.Account.Selected! with {Town=47,Area=2,X=320,Y=220,Revision=f.Account.Selected.Revision+1};
        using(var position=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=hero,Characters=[hero]},false,default))
        {position.Commit();f.Account=position.Proposed;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);}
        f.Run=LocalDungeonState.Empty;
        var executor=new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Dungeon(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
        var field=world.Field(2);
        var point=field.Points.First(p=>p.Group>=0&&p.RequiredLevel<=1);
        var arena=world.Arena(2,point);
        var enter=new LocalDungeonEnterCommand(arena.Id,true,0){Difficulty=arena.Difficulty};
        Check.Equal(LocalDungeonStatus.Rejected,(await Dungeon(enter)).Result);
        var started=await Dungeon(enter with {AeternaEntry=arena});
        Check.True(started.Result==LocalDungeonStatus.EntryStarted,started.Reason??"Aeterna field not admitted");
        Check.Equal((ushort)152,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(LocalDungeonStatus.Loaded,(await Dungeon(new LocalDungeonLoadedCommand())).Result);
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Dungeon(new LocalDungeonMoveCommand(arena.BossX,arena.BossY))).Result);
        Check.Equal(LocalDungeonStatus.Loaded,(await Dungeon(new LocalDungeonLoadedCommand())).Result);
        await RubyRoomKills(f);
        Check.True(f.Run.DungeonCleared);
        var cold=await new SqliteStateStore(f.Path).ReadAssetsAsync(f.Account,default);
        Check.Equal(point.Experience,LocalAeternaEncounter.Progress(cold,world.Required).Experience);
        var settled=await Execute(f,Confirmation(LocalDungeonNavigation.ActorBase(f.Run),hero.Id));
        Check.True(settled.Result==LocalDungeonSettlementStatus.Entered,settled.Reason??"Field battle confirmation");
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,new LocalDungeonSettlementExitCommand(1,2,[1,2]))).Result);
        Check.Equal((ushort)47,f.Account.Selected!.Town);
    }
}
