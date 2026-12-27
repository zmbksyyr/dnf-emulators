using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task RogerHandIn()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        var items=new LocalPvfItemTemplates(pvf);items.Prepare([10164787,10164789]);
        foreach(bool alreadyAccepted in new[]{false,true})
        {
            var f=await StoryActor(40,1,20,3169,3170,3171,3172);
            var q=quests.Get(3173)!;
            var hero=f.Account.Selected!;
            if(alreadyAccepted)hero=LocalQuestsRules.Accept(hero,f.Assets,q,quests);
            var bag=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(items.Get(10164789)!,1,DateTimeOffset.UtcNow));
            using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,bag,default))
            {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
            var executor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),items.Get,new FoundationExecutor());
            async Task Quest(SessionCommand command,LocalGameplayStatus expected)
            {
                var result=(LocalGameplayOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
                Check.True(result.Result==expected,result.Reason??result.Status);
            }
            if(!alreadyAccepted)
            {
                await Quest(new LocalQuestAcceptCommand(3173),LocalGameplayStatus.Accepted);
                await Quest(new LocalQuestAcceptCommand(3173),LocalGameplayStatus.Accepted);
                Check.True(LocalQuestAcceptanceItems.Project(q,f.Assets) is [{Count:1},{Count:1}]);
            }
            await Quest(new LocalQuestTriggerCommand(3173,0x10,0){HasExplicitTrigger=true},LocalGameplayStatus.Progressed);
            Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==10164787).Count);
            Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==10164789).Count);
            await Quest(new LocalQuestCompleteCommand(3173),LocalGameplayStatus.Completed);
            Check.True(f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(3173));
            Check.True(!(await f.Store.ReadAssetsAsync(f.Account,default)).Items.Any(i=>i.Template.TemplateId is 10164787 or 10164789));
        }
    }

    private static async Task ReportedStoryGates()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        var towns=new LocalTownRoutes(pvf);var catalog=new LocalDungeonCatalog(pvf,quests);
        foreach(var (id,pre,town,area,gate,dungeon,first) in new (ushort,ushort,ushort,ushort,int,uint,uint)[]{
            (12430,12392,80,3,162,400001383,400004000),
            (12376,12375,92,1,191,100000556,100002024),
            (12483,12196,78,0,182,100002576,100003453)})
        {
            var f=await StoryActor(town,area,100,pre);
            Check.True(towns.DungeonGate(town,area)==gate,$"{id} gate mismatch");
            Check.True(!catalog.AvailableForCharacter(gate,f.Account.Selected!).Contains(dungeon));
            var story=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor(),towns);
            var result=(LocalGameplayOutcome)f.Apply(await story.ExecuteAsync(new LocalQuestAcceptCommand(id),f.Context,default)).Outcome!;
            Check.True(result.Result==LocalGameplayStatus.Accepted,$"{id} {result.Reason}");
            var entry=new LocalDungeonExecutor(f.Store,towns,catalog,story,f.Store,quests,true);
            async Task Do(SessionCommand command,LocalDungeonStatus expected)
            {
                var action=(LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(command,f.Context,default)).Outcome!;
                Check.True(action.Result==expected,$"{id} {expected} {action.Reason??action.Status}");
            }
            await Do(new LocalDungeonSelectCommand(0),LocalDungeonStatus.SelectorOpened);
            Check.True(f.Run.Permissions.Contains(dungeon),$"{id} missing N5 grant");
            await Do(new LocalDungeonSelectCommand(dungeon),LocalDungeonStatus.SelectorAcknowledged);
            await Do(new LocalDungeonEnterCommand(dungeon,true,0),LocalDungeonStatus.EntryStarted);
            await Do(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
            Check.True(f.Run.Room?.MapId==first&&f.Run.Definition!.QuestConnections.SetEquals([id]));
        }
    }
}
