using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task AbaddonStory()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var towns=new LocalTownRoutes(resources);var catalog=new LocalDungeonCatalog(resources,quests);
        const uint dungeon=100000005;
        Check.True(towns.DungeonGate(38,5)==100);
        for(ushort id=6069;id<=6071;id++)
        {
            var quest=quests.Get(id)!;
            var f=await Seed("abaddon-story-"+id,quests:new LocalGameplayRulesTests.QuestCatalog(quests.Get(6069)!,quests.Get(6070)!,quests.Get(6071)!));
            var selected=f.Account.Selected! with {Town=38,Area=5,X=530,Y=237,Revision=f.Account.Selected!.Revision+1};
            using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=selected,Characters=[selected]},false,default))
            {write.Commit();f.Account=write.Proposed;}
            f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
            var cleared=LocalQuestState.Empty.Cleared.Add(3280,1);
            for(ushort prior=6069;prior<id;prior++)cleared=cleared.Add(prior,1);
            selected=f.Account.Selected! with {Level=100,Gameplay=f.Account.Selected!.Gameplay with
                {Quests=LocalQuestState.Empty with {Cleared=cleared}}};
            Check.True(!catalog.AvailableForCharacter(100,selected).Contains(dungeon));
            selected=LocalQuestsRules.Accept(selected,f.Assets,quest,quests);
            Check.True(catalog.AvailableForCharacter(100,selected).Contains(dungeon),
                string.Join(" | ",catalog.UnavailableMainlineMazes.Where(issue=>issue.Dungeon==dungeon)));
            Check.True(!catalog.AvailableForCharacter(100,selected with {Level=94}).Contains(dungeon));
            Check.True(!catalog.AvailableForCharacter(99,selected).Contains(dungeon));
            Check.True(!catalog.AvailableForCharacter(100,selected).Contains(100000157));
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            f.Run=LocalDungeonState.Empty;
            var navigation=new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),f.Store,f.Quests,true);
            async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
                =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
            var selector=await Navigate(new LocalDungeonSelectCommand(dungeon));
            Check.True(selector.Result==LocalDungeonStatus.SelectorOpened,selector.Reason??selector.Status);
            var enter=new LocalDungeonEnterCommand(dungeon,true,id);
            Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(enter with {Difficulty=1})).Result);
            var started=await Navigate(enter);
            Check.True(started.Result==LocalDungeonStatus.EntryStarted,started.Reason??started.Status);
            var definition=f.Run.Definition!;
            Check.True(definition.Id==dungeon&&definition.Difficulty==0&&definition.QuestConnections.SetEquals([id]));
            Check.Equal((uint)(100000155+id-6069),definition.Start.MapId);
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            ushort terminal=LocalDungeonNavigation.ActorBase(f.Run);
            // 6070 由玩家抢先打死演员，其余由电影销毁，两者都零奖励完成。无主且不是电影销毁的死亡不算。
            var removal=id==6070?Death(terminal,selected.Id,rows:1):Death(terminal,ushort.MaxValue);
            if(id!=6070)removal=removal with {CompleteBody=removal.CompleteBody.SetItem(68,7)};
            async Task<LocalDungeonCombatOutcome> Report(LocalDungeonDeathCommand command)
                =>(LocalDungeonCombatOutcome)f.Apply(await Combat(f,command)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(Death(terminal,ushort.MaxValue))).Result);
            Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[id].Remaining[0]);
            var completed=await Report(removal);
            Check.True(completed.Result==LocalDungeonCombatStatus.Accepted,completed.Reason??completed.Status);
            Check.True(f.Run.DungeonCleared&&completed.ExperienceAward==0&&completed.Drops.IsEmpty);
            Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[id].Remaining[0]);
            Check.True(!catalog.AvailableForCharacter(100,f.Account.Selected!).Contains(dungeon));
            Check.Equal(LocalDungeonCombatStatus.Replay,(await Report(removal)).Result);
            var cold=await new SqliteStateStore(f.Path).ReadAssetsAsync(f.Account,default);
            LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected!,cold,quest,f.Quests,f.Run,f.Account);
        }
    }
}
