using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task PaidBattlePass()
    {
        var paid=new PaidRewards();
        var f=await PaidRewardFixture("pass-paid-card",paid);
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {DailyMissionRows=[ImmutableArray.Create(1,2,3,4,5,18)],
            Missions=definition.Missions.SetItem(18,new(18,1,200,22,"通关地下城翻开黄金卡牌",1))};
        f.Store.BindBattlePassDefinition(definition,()=>now);
        var refresh=LocalBattlePassMissionRules.PlanRefresh(f.Account,f.Assets,definition,now);
        using(var write=await f.Store.PrepareBattlePassMissionAsync(f.Account,f.Assets,refresh,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var before=f.Account;var assets=f.Assets;var settlement=f.Settlement;
        Sql(f.Path,"CREATE TRIGGER fail_pass_card BEFORE UPDATE ON local_account_battle_pass BEGIN SELECT RAISE(ABORT,'pass rollback'); END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Paid(),paidRewards:paid)).Result);
        await PaidUnchanged(f,before,assets,settlement);
        Sql(f.Path,"DROP TRIGGER fail_pass_card");
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:paid)).Result);
        Check.Equal(87L,f.Assets.Gold);
        Check.Equal(811u,LocalItemRules.All(f.Assets).Single().Template.TemplateId);
        var revision=f.Assets.Revision;
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:paid)).Result);
        Check.Equal(revision,f.Assets.Revision);
        var saved=await f.Store.ReadLocalEntryAsync(before.OwnerGuid,before.Epoch,default);
        var pass=saved.Premium.BattlePass;
        Check.Equal(1,pass.MissionState.Daily.Single(row=>row.Id==18).Progress);
        Check.Equal(200,LocalBattlePassMissionRules.Claim(pass,definition,LocalBattlePassMissionGroup.Daily,18,now).Experience);
    }
}
