using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class MainlineQuestDropTests
{
    internal static string MissionSourceText()=>Text().Replace("`[epic]`","`[mission]`",StringComparison.Ordinal)
        +"[dungeon info]\n14 -1\n[/dungeon info]\n";
    private static async Task MissionCollectionMaze()
    {
        var f=await Fixture.Create(mission:true,alternativeDungeon:true);
        var worlds=new Dictionary<int,string>{{20,"[dungeon]\n14 [in progress] 7921\n[/dungeon]\n"}};
        var ids=new HashSet<uint>();var owners=new HashSet<ushort>();
        LocalMainlineDungeonCatalog.IncludeMissionCollectionSources(worlds,f.Quests,ids,owners);
        const string dungeon="[minimum required level]\n1\n[basis level]\n5\n[maze info]\n[quest connection]\n0 7921 -1\n[size]\n2 1\n[greed]\n`BBEE`\n[map specification]\n`map` 0 0 100 `boss` 1 0 101\n[/map specification]\n[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n";
        var catalog=LocalMainlineDungeonCatalog.Parse(worlds,ids,owners,f.Quests,_=>dungeon,
            _=>"[monster]\n900 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n",code=>code==Code);
        var selected=catalog.Get(20,14,f.Account.Selected!,7921,[7921],0)!;Check.True(selected is not null);
        f.Run=f.Run with {Definition=selected,Room=selected!.Start};
        var outcome=await f.Kill();Check.True(outcome.QuestItemsChanged);Check.Equal(2U,f.Assets.Items.Single().Count);
        var committed=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,402);
        Check.Equal(LocalQuestDrops.Version,committed.QuestDrop!.Version);Check.Equal((byte)100,committed.QuestDrop.Rolls.Single().Rule.Rate);
        long revision=f.Assets.Revision;var replay=await f.Combat.ExecuteAsync(f.Report,f.Context(),default);
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)replay.Outcome!).Result);
        Check.Equal(revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
    }
}
