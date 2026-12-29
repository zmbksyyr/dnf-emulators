using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalGmQuestUncompleteTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM quest uncomplete clears the completed flag and replays exactly",UncompleteAndReplay);
    }

    private static async Task UncompleteAndReplay()
    {
        var f=await LocalGmGameTests.New("gm-quest-uncomplete");
        var prerequisite=LocalQuestCatalog.Parse(99,LocalGameplayRulesTests.MeetNpc);
        var q=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc) with
            {MinimumLevel=50,Required=[[99]],AwakeningAward=new(0,0),Materials=[],Rewards=[]};
        var catalog=new LocalGameplayRulesTests.QuestCatalog(prerequisite,q);
        Check.Equal(LocalGmStatus.QuestAccepted,
            (await f.Gm(new LocalGmCommand("//quest 100",Guid.NewGuid().ToString("N")),catalog)).Result);
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[prerequisite.Id]);
        Check.Equal(LocalGmStatus.QuestCleared,
            (await f.Gm(new LocalGmCommand("//questclear2 100",Guid.NewGuid().ToString("N")),catalog)).Result);
        Check.True(f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(100));
        async Task<LocalGmOutcome> Run(SessionCommand command)
            =>(LocalGmOutcome)f.Apply(await f.Executor(catalog).ExecuteAsync(command,f.Context,default)).Outcome!;
        var command=new LocalGmQuestBatchCommand("local",1,LocalGmWebQuestAction.Uncomplete,[100],Guid.NewGuid());
        Check.Equal(LocalGmStatus.Granted,(await Run(command)).Result);
        Check.True(!f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(100));
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[prerequisite.Id]);
        var committed=f.Assets;
        Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);
        await f.ColdUnchanged(committed);
        Check.Equal(LocalGmStatus.Unchanged,(await Run(new LocalGmQuestBatchCommand("local",1,LocalGmWebQuestAction.Uncomplete,[100],Guid.NewGuid()))).Result);
        Check.Equal(LocalGmStatus.QuestAccepted,
            (await f.Gm(new LocalGmCommand("//quest 100",Guid.NewGuid().ToString("N")),catalog)).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Run(new LocalGmQuestBatchCommand("local",1,LocalGmWebQuestAction.Uncomplete,[100],Guid.NewGuid()))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Run(new LocalGmQuestBatchCommand("local",1,LocalGmWebQuestAction.Uncomplete,[100],Guid.Empty))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Run(new LocalGmQuestBatchCommand("local",1,LocalGmWebQuestAction.Uncomplete,[101],Guid.NewGuid()))).Result);
    }
}
