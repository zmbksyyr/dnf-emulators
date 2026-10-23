using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class ClearExpCatalog(decimal multiplier=1) : ILocalDungeonClearExperienceCatalog
    {
        public LocalDungeonClearExperienceRate ClearExperience=>new(new('E',64),multiplier);
    }
    private static IEnumerable<(string,Func<Task>)> ClearExperienceCases()
    {
        yield return("Clear EXP PVF rates rounding limits restrictions and frozen proof",ClearExperienceRules);
        yield return("Clear EXP SQLite atomic progression rollback cold replay and legacy receipts",ClearExperienceStorage);
        yield return("Clear EXP unknown COMMIT retains one award and permanent receipt",ClearExperienceUnknown);
        yield return("Clear EXP real TCP kill and clear experience agree with committed state",()=>FreeGoldTcp(false,37,true));
    }
    private static Task ClearExperienceRules()
    {
        var rate=LocalDungeonExperienceCatalog.ParseClearExperience("[clear exp bonusrate]\n1.25\n[monster exp bonusrate]\n1");
        Check.Equal(1.25m,rate.Multiplier);
        Check.Equal(126U,LocalDungeonClearExperienceRules.Award([20,0,0,81],rate,0));
        Check.Equal(3U,LocalDungeonClearExperienceRules.Award([20,0,0,81],rate,ulong.MaxValue-3));
        Check.Equal(uint.MaxValue,LocalDungeonClearExperienceRules.Award([uint.MaxValue,uint.MaxValue,0,0],rate,0));
        Check.Equal(0U,LocalDungeonClearExperienceRules.Award([0,0,0,0],rate,0));
        Check.Equal(0U,LocalDungeonClearExperienceRules.Award([20,0,0,80],rate with {Multiplier=0},0));
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearExperienceRules.Award([20,0,0,80],null!,0));
        foreach(string source in new[]{"","[clear exp bonusrate]\n-1","[clear exp bonusrate]\nNaN",
            "[clear exp bonusrate]\n1 2","[clear exp bonusrate]\n1\n[clear exp bonusrate]\n2"})
            Check.Throws<InvalidDataException>(()=>LocalDungeonExperienceCatalog.ParseClearExperience(source));
        return Task.CompletedTask;
    }
    private static LocalDungeonSettlementExecutor ClearExecutor(Fixture f,ILocalAssetsStore? store=null,decimal rate=1)
        =>new(f.Store,store??f.Store,new FoundationExecutor(),clearExperience:new ClearExpCatalog(rate),
            progression:new LocalGameplayRulesTests.ProgressionCatalog());
    private static async Task<LocalDungeonSettlementOutcome> ClearPlay(Fixture f,LocalDungeonSettlementExecutor? executor=null)
        =>(LocalDungeonSettlementOutcome)f.Apply(await (executor??ClearExecutor(f)).ExecuteAsync(Play(),f.Context,default)).Outcome!;
    private static async Task<Fixture> ClearFixture(string name)
    {
        var f=await Seed(name);await Kill(f,402);await Kill(f,403);await Execute(f,Boss());return f;
    }
    private static async Task ClearExperienceStorage()
    {
        var f=await ClearFixture("clear-exp");var before=f.Account.Selected!;
        Check.Equal(100UL,before.Gameplay.Progression.Experience);Check.Equal((byte)2,before.Level);
        Sql(f.Path,"CREATE TRIGGER clear_exp_fail BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'clear EXP rollback'); END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await ClearPlay(f)).Result);
        Check.Equal(before,f.Account.Selected!);
        var cold=new SqliteStateStore(f.Path);
        var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(100UL,saved.Selected!.Gameplay.Progression.Experience);
        Check.True(!(await cold.ReadAssetsAsync(saved,default)).Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(f.Run)));
        Sql(f.Path,"DROP TRIGGER clear_exp_fail");
        var result=await ClearPlay(f);Check.Equal(LocalDungeonSettlementStatus.Completed,result.Result);
        Check.Equal(100U,result.Receipt!.ClearExperienceAward);Check.Equal(200UL,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal((byte)3,f.Account.Selected.Level);Check.Equal((ushort)(before.Gameplay.Progression.Sp+6),f.Account.Selected.Gameplay.Progression.Sp);
        Check.Equal(1003,f.Account.Selected.Stats.Values["hp_max"]);
        f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        long revision=f.Account.Selected!.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await ClearPlay(f,ClearExecutor(f,rate:9))).Result);
        Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(200UL,f.Account.Selected.Gameplay.Progression.Experience);
        var entry=LocalDungeonSettlementRules.ReadEntry(f.Account,f.Assets,f.Run);
        var proof=result.Receipt.ClearExperience!;
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearExperienceRules.Validate(result.Receipt with {ClearExperience=proof with {After=201}},f.Run));
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearExperienceRules.Validate(result.Receipt with {ClearExperience=null},f.Run));
        Check.Equal(100U,LocalDungeonSettlementRules.ReadResult(f.Assets,f.Run,entry).ClearExperienceAward);
        foreach(int restriction in new[]{0,1,2})
        {
            var restricted=await Seed("clear-exp-restricted");
            restricted.Run=restricted.Run with {Definition=restricted.Run.Definition! with
                {DisableExperience=restriction==0,DisableClearReward=restriction==1,UsesOrdinaryRewards=restriction!=2}};
            await Kill(restricted,402);await Kill(restricted,403);await Execute(restricted,Boss());
            ulong experience=restricted.Account.Selected!.Gameplay.Progression.Experience;
            var denied=await ClearPlay(restricted);Check.Equal(LocalDungeonSettlementStatus.Completed,denied.Result);
            Check.Equal(0U,denied.Receipt!.ClearExperienceAward);Check.Equal(experience,restricted.Account.Selected.Gameplay.Progression.Experience);
        }
        var legacy=await ClearFixture("clear-exp-legacy");await Execute(legacy,Play());
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await ClearPlay(legacy)).Result);
        Check.Equal(100UL,legacy.Account.Selected!.Gameplay.Progression.Experience);
    }
    private static async Task ClearExperienceUnknown()
    {
        var f=await ClearFixture("clear-exp-unknown");var cause=new IOException("Synthetic lost clear EXP COMMIT response");
        var effect=await ClearExecutor(f,new UnknownStore(f.Store,cause)).ExecuteAsync(Play(),f.Context,default);
        using(var prepared=effect.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Expected unknown COMMIT");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        var cold=new SqliteStateStore(f.Path);f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(200UL,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(100U,LocalDungeonSettlementRules.ReadResult(f.Assets,f.Run,LocalDungeonSettlementRules.ReadEntry(f.Account,f.Assets,f.Run)).ClearExperienceAward);
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await ClearPlay(f)).Result);
        Check.Equal(200UL,f.Account.Selected.Gameplay.Progression.Experience);
    }
}
