using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MainlineQuestDropTests
{
    private static readonly ushort[] DailySupported=[2683,2901,2902,4099,4100,8714,10019];
    private static async Task DailyPeriods()
    {
        var f=await Fixture.Create(daily:true);var profile=f.Account.Selected!.Gameplay;
        var now=new DateTimeOffset(2026,10,24,21,59,0,TimeSpan.Zero);
        profile=profile with {Quests=profile.Quests with {Cleared=profile.Quests.Cleared.Add(4099,1).Add(100,1)}};
        var migrated=LocalDailyQuestRules.Refresh(profile,f.Quests,now);
        Check.Equal(20261024L,migrated.Quests.DailyDay);Check.Equal((byte)1,migrated.Quests.Cleared[4099]);
        Check.True(ReferenceEquals(migrated,LocalDailyQuestRules.Refresh(migrated,f.Quests,now.AddHours(-24))));
        var fresh=LocalDailyQuestRules.Refresh(migrated,f.Quests,now.AddMinutes(1));
        Check.Equal(20261025L,fresh.Quests.DailyDay);Check.True(!fresh.Quests.Cleared.ContainsKey(4099));
        Check.Equal((byte)1,fresh.Quests.Cleared[100]);Check.True(ReferenceEquals(migrated.Quests.Active,fresh.Quests.Active));
        Check.Throws<InvalidDataException>(()=>LocalDailyQuestRules.Refresh(profile with {Quests=profile.Quests with {DailyDay=20261340}},f.Quests,now));
        var empty=LocalGameplayProfile.Empty;
        Check.True(ReferenceEquals(empty,LocalDailyQuestRules.Refresh(empty,f.Quests,now)));
        foreach(string invalid in new[]{"[main quest]\n10\n","[event]\n1\n","[account quest]\n","[casecade clear]\n10\n[/casecade clear]\n"})
        {
            string source=Text().Replace("`[epic]`","`[daily mission]`",StringComparison.Ordinal)+"[reward type]\n`[item]`\n[reward int data]\n0 0\n[/reward int data]\n";
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(4099,source+invalid));
        }
        var restored=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(fresh))!;
        Check.Equal(fresh.Quests.DailyDay,restored.Quests.DailyDay);
        Check.Equal(0L,JsonSerializer.Deserialize<LocalQuestState>("{\"Active\":{},\"Cleared\":{}}")!.DailyDay);
    }
    private static async Task DailyClaims()
    {
        var f=await Fixture.Create(daily:true);var initialRun=f.Run;
        var now=new DateTimeOffset(2026,10,24,21,59,0,TimeSpan.Zero);
        var executor=new LocalQuestsExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),
            id=>id==Item?Template():null,new FoundationExecutor(),clock:()=>now);
        async Task<LocalGameplayOutcome> Execute(SessionCommand request)
        {
            var effect=await executor.ExecuteAsync(request,f.Context(false),default);
            if(effect.Prepared is null)return (LocalGameplayOutcome)effect.Outcome!;
            using(effect.Prepared)
            {
                Check.True(effect.Prepared.Commit() is null);var result=(LocalGameplayOutcome)effect.Prepared.Success.Outcome!;
                f.Account=result.Account;f.Assets=result.Assets!;return result;
            }
        }
        var claim=new LocalQuestCompleteCommand(f.Quest.Id);
        await f.Kill();Check.Equal(2U,f.Assets.Items.Single().Count);
        var dropped=await executor.ExecuteAsync(claim,f.Context(false),default);
        Check.True(dropped.Prepared is not null);dropped.Prepared!.Dispose();
        Check.Equal(0L,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!.Gameplay.Quests.DailyDay);
        f.Sql("CREATE TRIGGER reject_daily_claim BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'daily rollback'); END");
        try{Check.Equal(LocalGameplayStatus.PersistenceFailure,(await Execute(claim)).Result);}
        finally{f.Sql("DROP TRIGGER reject_daily_claim");}
        Check.Equal(2U,(await f.Store.ReadAssetsAsync(f.Account,default)).Items.Single().Count);
        Check.Equal(LocalGameplayStatus.Completed,(await Execute(claim)).Result);
        string first="quest-daily:4099:20261024";Check.True(f.Assets.Receipts.ContainsKey(first));Check.True(f.Assets.Items.IsEmpty);
        Check.Equal(20261024L,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts[first].Result)!.DailyDay);
        long revision=f.Assets.Revision;Check.Equal(LocalGameplayStatus.Completed,(await Execute(claim)).Result);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(LocalGameplayStatus.Rejected,(await Execute(new LocalQuestAcceptCommand(4099))).Result);
        var reopen=new SqliteStateStore(f.File);f.Account=await reopen.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await reopen.ReadAssetsAsync(f.Account,default);Check.Equal(20261024L,f.Account.Selected!.Gameplay.Quests.DailyDay);
        now=now.AddMinutes(1);
        // A delayed prior-day claim must not consume today's allowance without a fresh acceptance and objective.
        Check.Equal(LocalGameplayStatus.Rejected,(await Execute(claim)).Result);
        var initialize=new LocalSkillsExecutor(f.Store,new LocalGameplayRulesTests.SkillsCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor(),clock:()=>now,quests:f.Quests);
        var refresh=await initialize.ExecuteAsync(new LocalGameplayInitializeCommand(),f.Context(false),default);
        Check.True(refresh.Prepared is not null);refresh.Prepared!.Dispose();
        Check.Equal(20261024L,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!.Gameplay.Quests.DailyDay);
        refresh=await initialize.ExecuteAsync(new LocalGameplayInitializeCommand(),f.Context(false),default);
        Check.True(refresh.Prepared is not null);
        using(refresh.Prepared!)
        {
            Check.True(refresh.Prepared!.Commit() is null);var projected=(LocalGameplayOutcome)refresh.Prepared.Success.Outcome!;
            f.Account=projected.Account;f.Assets=projected.Assets!;
        }
        Check.Equal(20261025L,f.Account.Selected!.Gameplay.Quests.DailyDay);
        Check.True(!f.Account.Selected.Gameplay.Quests.Cleared.ContainsKey(4099));
        var noRefresh=await initialize.ExecuteAsync(new LocalGameplayInitializeCommand(),f.Context(false),default);
        Check.True(noRefresh.Prepared is null);Check.Equal(LocalGameplayStatus.Unchanged,((LocalGameplayOutcome)noRefresh.Outcome!).Result);
        Check.Equal(LocalGameplayStatus.Accepted,(await Execute(new LocalQuestAcceptCommand(4099))).Result);
        Check.Equal(20261025L,f.Account.Selected!.Gameplay.Quests.DailyDay);Check.True(!f.Account.Selected.Gameplay.Quests.Cleared.ContainsKey(4099));
        f.Run=initialRun with {RunId=Guid.NewGuid()};await f.Kill();
        Check.Equal(LocalGameplayStatus.Completed,(await Execute(claim)).Result);
        Check.True(f.Assets.Receipts.ContainsKey(first)&&f.Assets.Receipts.ContainsKey("quest-daily:4099:20261025"));
        now=now.AddDays(-1);revision=f.Assets.Revision;
        Check.Equal(LocalGameplayStatus.Rejected,(await Execute(new LocalQuestAcceptCommand(4099))).Result);Check.Equal(revision,f.Assets.Revision);
    }
    private static Task ActualDailyCollections()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalQuestCatalog(provider);catalog.Prepare(DailySupported);
        var items=new LocalPvfItemTemplates(provider);var gifts=new LocalPvfGiftBoxCatalog(provider);
        gifts.Prepare(catalog.RewardTemplateIds);items.RegisterGiftTemplates(gifts.Templates.Values);
        items.Prepare(catalog.MaterialTemplateIds.Concat(catalog.RewardTemplateIds));
        var index=provider.ReadIndex("quest",1024*1024).Entries;
        foreach(ushort id in DailySupported)
        {
            var quest=catalog.Get(id)!;Check.True(LocalDailyQuestRules.Supported(quest),$"daily{id}: {quest.UnsupportedReason}");
            Check.True(!quest.DropRules.IsEmpty&&quest.Materials.All(m=>quest.DropRules.Any(r=>r.Template==m.Template)));
            string source=provider.ReadText(index[id],1024*1024);
            var raw=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(source,"monster reward item"));
            Check.Equal(raw.Length/7,quest.DropRules.Length);
            foreach(var pair in raw.Chunk(7).Zip(quest.DropRules))
                Check.Equal(new LocalQuestDropRule((uint)pair.First[0],1,pair.First[1],pair.First[2],(uint)pair.First[3],(uint)pair.First[4],(byte)pair.First[5],pair.First[6]),pair.Second);
            foreach(var material in quest.Materials)
                Check.True(items.Get(material.Template) is {Kind:LocalItemKind.Stackable,FirstBagSlot:177,LastBagSlot:232},$"daily material{material.Template}");
            foreach(var reward in quest.Rewards.Concat(quest.RewardRows.Select(r=>r.Item)))
                Check.True(items.Get(reward.Template) is {} template&&LocalItemRules.ValidTemplate(template),$"daily reward{reward.Template}");
        }
        return Task.CompletedTask;
    }
    private static Task DailyRuneRewards()
    {
        foreach(uint id in new uint[]{490014161,10310786})
        {
            bool talisman=id==490014161;
            string text="[grade]\n1\n[rarity]\n"+(talisman?"2":"3")+"\n[usable job]\n`[all]`\n[/usable job]\n"
                +"[attach type]\n`[trade]`\n[minimum level]\n1\n[weight]\n1\n[price]\n0\n"
                +(talisman?"":"[cool time]\n100\n")+"[stackable type]\n`[legacy]` 0\n"
                +"[action type]\n`[rune random box]` "+(talisman?"1 3":"0 0")+"\n[/action type]\n"
                +"[action usable place]\n`[village]`\n[/action usable place]\n";
            var template=LocalPvfGiftItemTemplates.Parse(id,false,text,new('C',64));
            Check.True(template is {Kind:LocalItemKind.Stackable,FirstBagSlot:65,LastBagSlot:120,PvfGiftItem:true});
            Check.True(template.ResourceExpiration is null&&template.RelativeLifetimeSeconds==0);
            foreach(string invalid in new[]{text.Replace("`[trade]`","`[account]`",StringComparison.Ordinal),
                text.Replace("`[legacy]` 0","`[legacy]` 1",StringComparison.Ordinal),
                text.Replace("`[rune random box]`","`[booster]`",StringComparison.Ordinal),
                text+"[daily delete item]\n1\n",text+"[price]\n0\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,invalid,new('C',64)));
        }
        return Task.CompletedTask;
    }
}
