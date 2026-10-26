using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;
internal static partial class MainlineQuestDropTests
{
    private static async Task OrdinaryDifficultyCollection()
    {
        var f=await Fixture.Create(awakening:true);
        string dungeon="[minimum required level]\n1\n[basis level]\n5\n[difficulty level]\n1 1 1 0 0\n"
            +"[maze info]\n[size]\n2 1\n[greed]\n`BBEE`\n[map specification]\n`map` 0 0 100 `boss` 1 0 101\n[/map specification]\n"
            +"[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n";
        string map="[monster]\n900 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n";
        var catalog=LocalMainlineDungeonCatalog.Parse(new Dictionary<int,string>{{20,"[dungeon]\n14 -1\n[/dungeon]\n"}},
            [14],ImmutableHashSet<ushort>.Empty,f.Quests,_=>dungeon,_=>map,code=>code==Code);
        var low=catalog.Get(20,14,f.Account.Selected!,0,[],1)!;
        var selected=catalog.Get(20,14,f.Account.Selected!,0,[],2)!;
        Check.True(low is not null&&selected is not null);
        var lowRun=f.Run with {Definition=low,Room=low!.Start};
        Check.True(LocalQuestDrops.Plan(f.Account,f.Assets,lowRun,f.Key,Code,1,f.Quests,_=>Template()).Grants.IsEmpty);
        f.Run=f.Run with {Definition=selected,Room=selected!.Start};
        Check.Equal((byte)100,f.Quest.DropRules.Single().Rate);Check.Equal((byte)2,f.Run.Definition!.Difficulty);
        long revision=f.Assets.Revision;
        f.Sql("CREATE TRIGGER reject_selected_difficulty BEFORE UPDATE OF receipts_json ON local_entry_characters WHEN NEW.receipts_json<>OLD.receipts_json BEGIN SELECT RAISE(ABORT,'selected difficulty rollback'); END;");
        var failed=await f.Combat.ExecuteAsync(f.Report,f.Context(),default);
        Check.True(failed.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)failed.Outcome!).Result);
        var after=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(revision,after.Revision);Check.True(after.Items.IsEmpty&&after.Receipts.IsEmpty);
        f.Sql("DROP TRIGGER reject_selected_difficulty");
        var outcome=await f.Kill();Check.True(outcome.QuestItemsChanged);var item=f.Assets.Items.Single();Check.Equal(2U,item.Count);
        var committed=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,402);
        var roll=committed.QuestDrop!.Rolls.Single();Check.Equal(2,roll.Rule.Difficulty);Check.Equal((byte)100,roll.Rule.Rate);Check.Equal(2U,roll.Granted);
        revision=f.Assets.Revision;var replay=await f.Combat.ExecuteAsync(f.Report,f.Context(),default);
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)replay.Outcome!).Result);
        Check.Equal(revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
        var cold=new SqliteStateStore(f.File);var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(account,default);Check.True(LocalItemRules.SameAssets(f.Assets,assets));
        Check.Equal(item.InstanceId,assets.Items.Single().InstanceId);
    }
}
