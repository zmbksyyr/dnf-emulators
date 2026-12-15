using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalGmProgressionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM progression level and experience grants advance stats skills points and replay exactly",GrantAndReplay);
        yield return("GM progression SP set replaces remaining points and replays exactly",SpSetAndReplay);
        yield return("GM progression TP set replaces remaining points and replays exactly",TpSetAndReplay);
        yield return("GM progression fatigue reset restores the daily limit and replays exactly",FatigueResetAndReplay);
    }

    private static async Task GrantAndReplay()
    {
        var fixture=await LocalGmGameTests.New("gm-progression");
        var progression=new LocalGameplayRulesTests.ProgressionCatalog();
        var skills=new LocalGameplayRulesTests.SkillsCatalog();
        var executor=fixture.Executor(progression:progression,skills:skills);
        async Task<LocalGmOutcome> Run(SessionCommand command)
            =>(LocalGmOutcome)fixture.Apply(await executor.ExecuteAsync(command,fixture.Context,default)).Outcome!;

        var levelIntent=new LocalGmLevelGrantCommand("local",1,5,Guid.NewGuid(),"网页 GM 调整等级");
        Check.Equal(LocalGmStatus.Granted,(await Run(levelIntent)).Result);
        var character=fixture.Account.Selected!;
        Check.Equal((byte)5,character.Level);
        Check.Equal(400UL,character.Gameplay.Progression.Experience);
        Check.Equal((ushort)41,character.Gameplay.Progression.Sp);
        Check.Equal(1005L,character.Stats.Values["hp_max"]);
        var committed=fixture.Assets;
        Check.Equal(LocalGmStatus.Replay,(await Run(levelIntent)).Result);
        await fixture.ColdUnchanged(committed);
        Check.Equal(LocalGmStatus.Rejected,(await Run(levelIntent with {Level=4})).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Run(levelIntent with {Character=2})).Result);

        var experienceIntent=new LocalGmExperienceGrantCommand("local",1,1000,Guid.NewGuid(),"网页 GM 调整经验");
        Check.Equal(LocalGmStatus.Granted,(await Run(experienceIntent)).Result);
        character=fixture.Account.Selected!;
        Check.Equal((byte)11,character.Level);
        Check.Equal(1000UL,character.Gameplay.Progression.Experience);
        Check.Equal((ushort)143,character.Gameplay.Progression.Sp);
        Check.Equal(1011L,character.Stats.Values["hp_max"]);
        committed=fixture.Assets;
        Check.Equal(LocalGmStatus.Replay,(await Run(experienceIntent)).Result);
        await fixture.ColdUnchanged(committed);
        Check.Equal(LocalGmStatus.Rejected,(await Run(experienceIntent with {Experience=999})).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Run(experienceIntent with {Reason=""})).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Run(experienceIntent with {OperationId=Guid.Empty})).Result);
        var focus=new LocalGmExperienceGrantCommand("local",1,1050,Guid.NewGuid(),"raise within level");
        Check.Equal(LocalGmStatus.Granted,(await Run(focus)).Result);
        var decrease=new LocalGmExperienceGrantCommand("local",1,1020,Guid.NewGuid(),"lower within level");
        Check.Equal(LocalGmStatus.Granted,(await Run(decrease)).Result);
        character=fixture.Account.Selected!;
        Check.Equal((byte)11,character.Level);
        Check.Equal(1020UL,character.Gameplay.Progression.Experience);
        Check.Equal(LocalGmStatus.Rejected,(await Run(new LocalGmExperienceGrantCommand("local",1,999,Guid.NewGuid(),"below minimum"))).Result);
        var levelDown=new LocalGmLevelGrantCommand("local",1,5,Guid.NewGuid(),"lower level");
        Check.Equal(LocalGmStatus.Granted,(await Run(levelDown)).Result);
        character=fixture.Account.Selected!;
        Check.Equal((byte)5,character.Level);
        Check.Equal(400UL,character.Gameplay.Progression.Experience);
        Check.Equal((ushort)143,character.Gameplay.Progression.Sp);
        Check.Equal(1005L,character.Stats.Values["hp_max"]);
        committed=fixture.Assets;
        Check.Equal(LocalGmStatus.Replay,(await Run(levelDown)).Result);
        await fixture.ColdUnchanged(committed);

        var unauthorized=await fixture.Executor(progression:progression,skills:skills,policy:new LocalGmPolicy([]))
            .ExecuteAsync(new LocalGmExperienceGrantCommand("local",1,2000,Guid.NewGuid(),"unauthorized"),fixture.Context,default);
        Check.Equal(LocalGmStatus.Forbidden,((LocalGmOutcome)unauthorized.Outcome!).Result);
        Check.True(unauthorized.Prepared is null);
    }

    private static async Task SpSetAndReplay()
    {
        var fixture=await LocalGmGameTests.New("gm-sp");
        var executor=fixture.Executor();
        async Task<LocalGmOutcome> Run(SessionCommand command)
            =>(LocalGmOutcome)fixture.Apply(await executor.ExecuteAsync(command,fixture.Context,default)).Outcome!;
        var command=new LocalGmSetSpCommand("local",1,77,Guid.NewGuid(),"网页 GM 调整 SP");
        Check.Equal(LocalGmStatus.Granted,(await Run(command)).Result);
        Check.Equal((ushort)77,fixture.Account.Selected!.Gameplay.Progression.Sp);
        var committed=fixture.Assets;
        Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);
        await fixture.ColdUnchanged(committed);
        Check.Equal(LocalGmStatus.Rejected,(await Run(command with {Sp=78})).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Run(new LocalGmSetSpCommand("local",1,10,Guid.Empty,"bad operation"))).Result);
    }

    private static async Task TpSetAndReplay()
    {
        var fixture=await LocalGmGameTests.New("gm-tp");
        var executor=fixture.Executor();
        async Task<LocalGmOutcome> Run(SessionCommand command)
            =>(LocalGmOutcome)fixture.Apply(await executor.ExecuteAsync(command,fixture.Context,default)).Outcome!;
        var command=new LocalGmSetTpCommand("local",1,55,Guid.NewGuid(),"网页 GM 调整 TP");
        Check.Equal(LocalGmStatus.Granted,(await Run(command)).Result);
        Check.Equal((ushort)55,fixture.Account.Selected!.Gameplay.Progression.Tp);
        var committed=fixture.Assets;
        Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);
        await fixture.ColdUnchanged(committed);
        Check.Equal(LocalGmStatus.Rejected,(await Run(command with {Tp=56})).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Run(new LocalGmSetTpCommand("local",1,10,Guid.Empty,"bad operation"))).Result);
    }

    private static async Task FatigueResetAndReplay()
    {
        var fixture=await LocalGmGameTests.New("gm-fatigue");
        var executor=fixture.Executor();
        async Task<LocalGmOutcome> Run(SessionCommand command)
            =>(LocalGmOutcome)fixture.Apply(await executor.ExecuteAsync(command,fixture.Context,default)).Outcome!;
        var before=fixture.Account.Selected!.Gameplay.Progression;
        Check.True(before.Fatigue<before.FatigueLimit);
        var command=new LocalGmResetFatigueCommand("local",1,Guid.NewGuid(),"网页 GM 重置疲劳");
        Check.Equal(LocalGmStatus.Granted,(await Run(command)).Result);
        var after=fixture.Account.Selected!.Gameplay.Progression;
        Check.Equal(after.FatigueLimit,after.Fatigue);
        var committed=fixture.Assets;
        Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);
        await fixture.ColdUnchanged(committed);
        Check.Equal(LocalGmStatus.Unchanged,(await Run(new LocalGmResetFatigueCommand("local",1,Guid.NewGuid(),"again"))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Run(command with {Reason=""})).Result);
    }
}
