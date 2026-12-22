using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task JoannClear()
    {
        var f=await Seed("joann-exp");
        var at=DateTimeOffset.UtcNow;
        // The current character level controls use. The dungeon's prepared
        // level, not the player's level at settlement, controls the award.
        var c=f.Account.Selected! with {Level=25};
        var drinker=f.Account with {Selected=c,Characters=[c]};
        var ticket=LocalLostLandEffects.Empty.Use(drinker,10093452,at);
        Check.Throws<InvalidDataException>(()=>ticket.Use(drinker,10093452,at.AddSeconds(9)));
        Check.True(ticket.Use(drinker,10093452,at.AddSeconds(10)).Current(drinker));
        var active=ticket.Use(drinker,10092885,at);
        Check.Throws<InvalidDataException>(()=>active.Use(drinker,10092891,at.AddMinutes(1)));
        Check.Throws<InvalidDataException>(()=>active.Use(drinker,10092886,at.AddMinutes(1)));
        for(uint item=10092885;item<=10092896;item++)
        {
            byte level=(byte)(25+10*((item-10092885)%6));
            var owner=drinker with {Selected=c with {Level=level}};
            var effect=LocalLostLandEffects.Empty.Use(owner,item,at);
            var definition=f.Run.Definition! with {BasisLevel=level};
            Check.True(effect.Applies(owner,definition));
            Check.True(!effect.Applies(owner,definition with {BasisLevel=(byte)(level+10)}));
            Check.True(!effect.Applies(owner with {Epoch=f.Account.Epoch+1},definition));
            Check.True(!effect.Applies(owner,definition with {DisableClearReward=true}));
        }
        Check.Equal(100u,LocalDungeonClearExperienceRules.WithJoann(100,0,ulong.MaxValue-100));
        Check.Equal(180u,LocalDungeonClearExperienceRules.WithJoann(100,20,ulong.MaxValue-200));
        f.Run=f.Run with {Definition=f.Run.Definition! with {BasisLevel=25}};
        await Kill(f,402);await Kill(f,403);await Execute(f,Boss());
        async Task<LocalDungeonSettlementOutcome> Apply(LocalLostLandEffects effects)
        {
            var initial=f.Context;
            var ctx=initial with {Snapshot=initial.Snapshot with
                {Modules=initial.Snapshot.Modules!.Add(typeof(LocalLostLandEffects),effects)}};
            return (LocalDungeonSettlementOutcome)f.Apply(await ClearExecutor(f).ExecuteAsync(Play(),ctx,default)).Outcome!;
        }
        Sql(f.Path,"CREATE TRIGGER joann_fail BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'rollback'); END");
        var failed=await Apply(active);Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,failed.Result);
        Check.True(failed.Joann is null);Check.Equal(100UL,f.Account.Selected!.Gameplay.Progression.Experience);
        Sql(f.Path,"DROP TRIGGER joann_fail");
        var result=await Apply(active);Check.Equal(LocalDungeonSettlementStatus.Completed,result.Result);
        Check.Equal(200U,result.Receipt!.ClearExperienceAward);Check.Equal(300UL,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(4,result.StateChanges.OfType<LocalLostLandEffects>().Single().Remaining);
        var replay=await Apply(result.Joann!);Check.Equal(LocalDungeonSettlementStatus.ResultReplay,replay.Result);
        Check.True(replay.Joann is null);Check.Equal(300UL,f.Account.Selected!.Gameplay.Progression.Experience);
        var proof=result.Receipt.ClearExperience!;
        Check.Equal(10092885u,proof.JoannItem);
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearExperienceRules.Validate(result.Receipt with
            {ClearExperience=proof with {JoannItem=10092886}},f.Run));
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearExperienceRules.Validate(result.Receipt with
            {ClearExperience=proof with {JoannItem=0}},f.Run));
    }
}
