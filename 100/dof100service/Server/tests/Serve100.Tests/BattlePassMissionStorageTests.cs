using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class BattlePassMissionStorageTests
{
    private sealed class Items:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Battle Pass mission SQLite frozen refresh rollback no-op claim and reconnect",Transaction);
        yield return("Battle Pass repair mission shares original debit durability receipt rollback and reconnect",RepairProgress);
        yield return("Battle Pass native shop visit fixed mission increment atomic rollback no-op and reconnect",ShopVisit);
        yield return("Battle Pass enchant mission shares bead transaction including same-card reapplication",EnchantProgress);
        yield return("Battle Pass reinforcement mission commits through the crafting executor with the original debit",ReinforceProgress);
    }
    private static async Task SetPhase(QuestCinematicTests.Fixture f,LocalEntryPhase phase)
    {
        using var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=phase},false,default);
        write.Commit();f.Account=write.Proposed;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
    }
    private static async Task<LocalBattlePassOutcome> Execute(QuestCinematicTests.Fixture f,LocalBattlePassDefinition definition,
        SessionCommand command,DateTimeOffset now)
    {
        var executor=new LocalBattlePassExecutor(f.Store,definition,new Items(),new FoundationExecutor(),()=>now);
        var effect=await executor.ExecuteAsync(command,f.Context(),default);using var prepared=effect.Prepared;
        var outcome=(LocalBattlePassOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
        if(!outcome.StateChanges.IsEmpty){f.Account=outcome.Account;f.Assets=outcome.Assets!;}
        return outcome;
    }
    private static async Task Transaction()
    {
        var f=await QuestCinematicTests.Fixture.Create("battlepass-missions");
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(23,new(23,1,4500,30,"login",-1))};
        await SetPhase(f,LocalEntryPhase.Selected);
        string before=f.Facts();var empty=f.Account.Premium.BattlePass;
        f.Sql("CREATE TRIGGER fail_mission_refresh BEFORE INSERT ON local_account_battle_pass BEGIN SELECT RAISE(ABORT,'refresh rollback'); END");
        Check.Equal("PersistenceFailure",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(true),now)).Status);
        Check.Equal(before,f.Facts());Check.Equal(empty,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.BattlePass);
        f.Sql("DROP TRIGGER fail_mission_refresh");
        var frozen=LocalBattlePassMissionRules.PlanRefresh(f.Account,f.Assets,definition,now,true,new Random(7));
        using(var write=await f.Store.PrepareBattlePassMissionAsync(f.Account,f.Assets,frozen,default))
        {
            Check.Equal(frozen.Assets.Premium.BattlePass,write.ProposedAssets.Premium.BattlePass);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        var saved=f.Account.Premium.BattlePass;Check.Equal(1,saved.MissionState.Weekly.Single(r=>r.Id==23).Progress);
        var revision=f.Assets.Revision;Check.Equal("MissionsCurrent",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(true),now)).Status);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(saved,f.Account.Premium.BattlePass);
        await SetPhase(f,LocalEntryPhase.TownReady);
        Check.Equal("Rejected",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(true),now)).Status);
        var plan=LocalBattlePassMissionRules.PlanClaim(f.Account,f.Assets,definition,LocalBattlePassMissionGroup.Weekly,23,now);
        var forged=plan with {Assets=plan.Assets with {Cera=plan.Assets.Cera+1}};
        try{using var ignored=await f.Store.PrepareBattlePassMissionAsync(f.Account,f.Assets,forged,default);throw new InvalidOperationException("Forged wallet accepted");}
        catch(InvalidDataException){ }
        f.Sql("CREATE TRIGGER fail_mission_claim BEFORE UPDATE ON local_account_battle_pass BEGIN SELECT RAISE(ABORT,'claim rollback'); END");
        before=f.Facts();
        Check.Equal("PersistenceFailure",(await Execute(f,definition,new LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup.Weekly,23),now)).Status);
        Check.Equal(before,f.Facts());Check.Equal(saved,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.BattlePass);
        f.Sql("DROP TRIGGER fail_mission_claim");
        var claimed=await Execute(f,definition,new LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup.Weekly,23),now);
        Check.Equal("MissionClaimed",claimed.Status);Check.Equal(5,f.Account.Premium.BattlePass.Level);Check.Equal(500,f.Account.Premium.BattlePass.Experience);
        Check.Equal(1,f.Account.Premium.BattlePass.MissionState.WeeklyClaims);
        var accepted=f.Account.Premium.BattlePass;var staleAccount=f.Account;var staleAssets=f.Assets;
        var stalePlan=LocalBattlePassMissionRules.PlanRefresh(staleAccount,staleAssets,definition,now.AddDays(1));
        await f.Reconnect(Guid.NewGuid());Check.Equal(accepted,f.Account.Premium.BattlePass);
        Check.Equal("Rejected",(await Execute(f,definition,new LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup.Weekly,23),now)).Status);
        try{using var ignored=await f.Store.PrepareBattlePassMissionAsync(staleAccount,staleAssets,stalePlan,default);throw new InvalidOperationException("Old owner accepted");}
        catch(LocalEntryLeaseException){ }
        var refreshed=await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(),now.AddDays(1));
        Check.Equal("MissionsRefreshed",refreshed.Status);Check.True(accepted.MissionState.Season.SequenceEqual(f.Account.Premium.BattlePass.MissionState.Season));
        Check.Equal(accepted.MissionState.WeeklyClaims,f.Account.Premium.BattlePass.MissionState.WeeklyClaims);
    }
    private static async Task ReinforceProgress()
    {
        var f=await EquipmentCraftTests.Seed("battlepass-reinforce");
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(1,new(1,3,200,16,"reinforce",-1))};
        f.Store.BindBattlePassDefinition(definition,()=>now);
        Check.Equal("MissionsRefreshed",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(),now)).Status);
        LocalItemAsset Item(uint id)=>LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==id);
        var weapon=Item(EquipmentCraftTests.Weapon);var material=Item(EquipmentCraftTests.Material);
        var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Reinforce,weapon.Location,weapon.Slot,
            weapon.Template.TemplateId,MaterialSlot:checked((short)material.Slot),Npc:1);
        int draw=0;
        var executor=new LocalEquipmentCraftExecutor(f.Store,new EquipmentCraftTests.Catalog(),new EquipmentCraftTests.Templates(),
            new FoundationExecutor(),()=>draw);
        var before=f.Assets;
        // Both a failed roll that keeps the level and a successful upgrade are attempts.
        foreach(ushort sequence in new ushort[]{1,2})
        {
            draw=sequence==1?0:99999;
            var effect=await executor.ExecuteAsync(command with {Sequence=sequence},f.Context(),default);
            using var prepared=effect.Prepared;
            var result=(LocalEquipmentCraftOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
            Check.True(result.Apply && result.Result?.Succeeded==(sequence==2),result.Reason??"Unexpected reinforcement outcome");
            f.Account=result.Account;f.Assets=result.Assets!;
            Check.Equal((int)sequence,f.Account.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress);
        }
        Check.Equal(before.Revision+2,f.Assets.Revision);
        Check.Equal(before.AccountRevision+2,f.Assets.AccountRevision);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(2,f.Account.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress);
        Check.Equal((byte)1,Item(EquipmentCraftTests.Weapon).Attributes.Reinforcement);
        Check.Equal(material.Count-4,Item(EquipmentCraftTests.Material).Count);
        Check.Equal(before.Gold-200,f.Assets.Gold);
    }
    private static async Task EnchantProgress()
    {
        var f=await EquipmentCraftTests.Seed("battlepass-enchant");
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(1,new(1,3,200,27,"enchant",-1))};
        f.Store.BindBattlePassDefinition(definition,()=>now);
        Check.Equal("MissionsRefreshed",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(),now)).Status);
        var catalog=new EquipmentCraftTests.Catalog();var templates=new EquipmentCraftTests.Templates();
        LocalItemAsset Item(uint id)=>LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==id);
        LocalAssetsSnapshot Plan()
        {
            var weapon=Item(EquipmentCraftTests.Weapon);var bead=Item(EquipmentCraftTests.Bead);
            var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Enchant,weapon.Location,weapon.Slot,
                weapon.Template.TemplateId,MaterialSlot:-1,Npc:1,SourceSlot:bead.Slot);
            return LocalEquipmentCraftRules.Plan(f.Account,f.Assets,command,catalog,templates,0).Assets;
        }
        async Task Commit(LocalAssetsSnapshot next)
        {
            using var write=await f.Store.PrepareEquipmentCraftAsync(f.Account,f.Assets,next,catalog,templates,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        var before=f.Assets;var account=f.Account;var first=Plan();
        f.Sql("CREATE TRIGGER fail_enchant_mission BEFORE UPDATE ON local_account_battle_pass BEGIN SELECT RAISE(ABORT,'enchant progress rollback'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(()=>Commit(first));
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        Check.Equal(account.Premium.BattlePass,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.BattlePass);
        f.Sql("DROP TRIGGER fail_enchant_mission");
        await Commit(first);
        Check.Equal(1,f.Account.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress);
        Check.Equal(2U,Item(EquipmentCraftTests.Bead).Count);
        Check.Equal(EquipmentCraftTests.Card,Item(EquipmentCraftTests.Weapon).Attributes.Enchantment);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var replay=await f.Store.PrepareEquipmentCraftAsync(account,before,first,catalog,templates,default);});
        await Commit(Plan()); // Applying the same card consumes another bead and is another real enchant.
        Check.Equal(2,f.Account.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress);
        Check.Equal(1U,Item(EquipmentCraftTests.Bead).Count);
        var saved=f.Account.Premium.BattlePass;await f.Reconnect(Guid.NewGuid());
        Check.Equal(saved,f.Account.Premium.BattlePass);Check.Equal(1U,Item(EquipmentCraftTests.Bead).Count);
    }
    private static async Task ShopVisit()
    {
        var f=await QuestCinematicTests.Fixture.Create("battlepass-shop-visit");
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        Check.Equal("MissionsRefreshed",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(),now)).Status);
        var before=f.Facts();var pass=f.Account.Premium.BattlePass;
        var plan=LocalBattlePassMissionRules.PlanShopVisit(f.Account,f.Assets,definition,now);
        Check.Equal(1,plan.Assets.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==2).Progress);
        Check.True(plan.Assets.Premium.BattlePass.MissionState.Daily.Where(row=>row.Id!=2).All(row=>row.Progress==0));
        Check.True(plan.Assets.Premium.BattlePass.MissionState.Weekly.All(row=>row.Progress==0));
        Check.True(plan.Assets.Premium.BattlePass.MissionState.Season.All(row=>row.Progress==0));
        Check.Equal(0,plan.Assets.Premium.BattlePass.Experience);
        var forged=plan with {Assets=plan.Assets with {Cera=plan.Assets.Cera+1}};
        try{using var invalid=await f.Store.PrepareBattlePassMissionAsync(f.Account,f.Assets,forged,default);throw new InvalidOperationException("Unrelated wallet accepted");}
        catch(InvalidDataException){ }
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.ValidatePlan(f.Account,f.Assets,plan with {CountLogin=true}));
        var progress=plan.Assets.Premium.BattlePass.MissionState;
        var extra=progress with {Daily=progress.Daily.Select(row=>row.Id==2?row with {Progress=2}:row).ToImmutableArray()};
        var forgedCount=plan with {Assets=plan.Assets with {Premium=plan.Assets.Premium with
            {BattlePass=plan.Assets.Premium.BattlePass with {MissionState=extra}}}};
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.ValidatePlan(f.Account,f.Assets,forgedCount));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.PlanShopVisit(f.Account,f.Assets,
            definition with {Missions=definition.Missions.SetItem(2,definition.Missions[2] with {EventType=3})},now));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.PlanShopVisit(f.Account,f.Assets,definition,now.AddDays(1)));
        f.Sql("CREATE TRIGGER fail_shop_visit BEFORE UPDATE ON local_account_battle_pass BEGIN SELECT RAISE(ABORT,'visit rollback'); END");
        Check.Equal("PersistenceFailure",(await Execute(f,definition,new LocalBattlePassShopVisitCommand(),now)).Status);
        Check.Equal(before,f.Facts());Check.Equal(pass,f.Account.Premium.BattlePass);f.Sql("DROP TRIGGER fail_shop_visit");
        Check.Equal("ShopVisited",(await Execute(f,definition,new LocalBattlePassShopVisitCommand(),now)).Status);
        Check.Equal(1,f.Account.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==2).Progress);
        Check.Equal("ShopVisited",(await Execute(f,definition,new LocalBattlePassShopVisitCommand(),now)).Status);
        Check.Equal(2,f.Account.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==2).Progress);
        long revision=f.Assets.Revision;pass=f.Account.Premium.BattlePass;
        Check.Equal("ShopVisitCurrent",(await Execute(f,definition,new LocalBattlePassShopVisitCommand(),now)).Status);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(pass,f.Account.Premium.BattlePass);
        var staleAccount=f.Account;var staleAssets=f.Assets;
        var stalePlan=LocalBattlePassMissionRules.PlanShopVisit(staleAccount,staleAssets,definition,now);
        await f.Reconnect(Guid.NewGuid());Check.Equal(pass,f.Account.Premium.BattlePass);
        try{using var old=await f.Store.PrepareBattlePassMissionAsync(staleAccount,staleAssets,stalePlan,default);throw new InvalidOperationException("Old shop owner accepted");}
        catch(LocalEntryLeaseException){ }
        await SetPhase(f,LocalEntryPhase.Selected);
        Check.Equal("Rejected",(await Execute(f,definition,new LocalBattlePassShopVisitCommand(),now)).Status);
        await SetPhase(f,LocalEntryPhase.TownReady);
        Check.Equal("Rejected",(await Execute(f,definition with {Schedule=LocalBattlePassSchedule.Disabled},new LocalBattlePassShopVisitCommand(),now)).Status);
        // A valid PVF period without mission 2 must never turn the report into
        // progress for some other type11 mission or a season-only mission.
        var absent=definition with {DailyMissionRows=[System.Collections.Immutable.ImmutableArray.Create(1,3,4,5,6,7)]};
        var empty=f.Assets with {Premium=f.Assets.Premium with {BattlePass=LocalBattlePassState.Empty}};
        var emptyAccount=f.Account with {Premium=empty.Premium};
        var selection=LocalBattlePassMissionRules.PlanRefresh(emptyAccount,empty,absent,now);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.PlanShopVisit(emptyAccount with {Premium=selection.Assets.Premium},selection.Assets,absent,now));
    }
    private static async Task RepairProgress()
    {
        var f=await QuestCinematicTests.Fixture.Create("battlepass-repair-progress");
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(1,new(1,3,200,18,"repair",-1))};
        f.Store.BindBattlePassDefinition(definition,()=>now);
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [new LocalAssetGrant(EquipmentRepairTests.Template(20),1,new(123,10))],new(Gold:1000));
        using(var seed=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        Check.Equal("MissionsRefreshed",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(),now)).Status);
        var before=f.Assets;var account=f.Account;var command=new LocalEquipmentRepairCommand(20,0,65535,65535,0,0);
        var catalog=new EquipmentRepairTests.Catalog();
        var executor=new LocalCommerceExecutor(f.Store,catalog,new Items(),new FoundationExecutor());
        async Task<LocalCommerceOutcome> Repair()
        {
            var effect=await executor.ExecuteAsync(command,f.Context(),default);using var prepared=effect.Prepared;
            var result=(LocalCommerceOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;}return result;
        }
        // Failure occurs after the original equipment and wallet mutations, during
        // the same transaction's account mission save. All three must roll back.
        f.Sql("CREATE TRIGGER fail_repair_mission BEFORE UPDATE ON local_account_battle_pass BEGIN SELECT RAISE(ABORT,'progress rollback'); END");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Repair()).Result);
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        Check.Equal(account.Premium.BattlePass,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.BattlePass);
        f.Sql("DROP TRIGGER fail_repair_mission");
        Check.Equal(LocalCommerceStatus.EquipmentRepaired,(await Repair()).Result);
        Check.Equal(912L,f.Assets.Gold);Check.Equal((ushort)45,LocalItemRules.All(f.Assets).Single().Attributes.Durability);
        Check.Equal(1,f.Account.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress);
        Check.Equal(1,f.Assets.Receipts.Count(r=>r.Key.StartsWith("equipment-repair:",StringComparison.Ordinal)));
        var saved=f.Account.Premium.BattlePass;var oldRevision=f.Assets.Revision;
        await f.Reconnect(Guid.NewGuid());Check.Equal(saved,f.Account.Premium.BattlePass);
        Check.Equal(LocalCommerceStatus.EquipmentRepaired,(await Repair()).Result);
        Check.Equal(saved,f.Account.Premium.BattlePass);Check.Equal(oldRevision,f.Assets.Revision);
        Check.Equal(912L,f.Assets.Gold);Check.Equal(1,f.Assets.Receipts.Count(r=>r.Key.StartsWith("equipment-repair:",StringComparison.Ordinal)));
    }
}
