using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalComboChainTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dark Knight C500 saves custom chains to SQLite once, rolls back errors and survives reconnect",Persistence);
    }

    private static async Task Persistence()
    {
        var fixture=await QuestCinematicTests.Fixture.Create("combo-chains");
        var catalog=new Catalog();
        await using var session=new GameSession(8,new Owner(fixture,catalog));
        fixture.Sql("UPDATE local_entry_characters SET job=9");
        await fixture.Reconnect(session.Id);
        var actor=fixture.Account.Selected!;
        await fixture.Save(actor with {Gameplay=actor.Gameplay with {Skills=catalog.Initial(9)}});
        await session.SubmitAsync(new ObserveFrameCommand("ComboBootstrap"));
        LocalCharacter Current()=>session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        var initial=Current();
        var route=LocalSkillsModule.Routes([]).Single(r=>r.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,500)).Value;
        var context=new RouteContext(session,(_,_)=>throw new InvalidOperationException("Unexpected C500 reply"),(_,_)=>ValueTask.CompletedTask);
        // Move 8 to the first chain and 46 to the second. Four empty columns are intentional.
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,500,50,false,
            Convert.FromHexString("000676000108007700012E007800007900007A00007B000000"),[]);
        string before=fixture.Facts();
        fixture.Sql("CREATE TRIGGER fail_combo BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'combo rollback'); END");
        try
        {
            Check.Equal("LocalComboChainsPersistenceFailure",(await route.HandleAsync(packet,context,default)).Outcome);
            Check.True(Current().Gameplay.ComboChains is null);
            Check.Equal(initial.Revision,Current().Revision);
            Check.Equal(before,fixture.Facts());
        }
        finally{fixture.Sql("DROP TRIGGER fail_combo");}

        Check.Equal("LocalComboChainsComboChainsSaved",(await route.HandleAsync(packet with {Sequence=51},context,default)).Outcome);
        var committed=Current();
        Check.Equal(initial.Revision+1,committed.Revision);
        VerifyPage(committed.Gameplay);
        string saved=fixture.Facts();
        Check.True(saved!=before);
        Check.Equal("LocalComboChainsUnchanged",(await route.HandleAsync(packet with {Sequence=52},context,default)).Outcome);
        Check.Equal(committed.Revision,Current().Revision);
        Check.Equal(saved,fixture.Facts());

        await fixture.Reconnect(Guid.NewGuid());
        var loaded=fixture.Account.Selected!;
        Check.Equal(committed.Revision,loaded.Revision);
        Check.True(loaded.Gameplay.Skills.SequenceEqual(initial.Gameplay.Skills));
        Check.Equal(initial.Gameplay.Progression.Sp,loaded.Gameplay.Progression.Sp);
        Check.Equal(initial.Gameplay.Progression.Tp,loaded.Gameplay.Progression.Tp);
        VerifyPage(loaded.Gameplay);
    }

    private static void VerifyPage(LocalGameplayProfile profile)
    {
        var page=profile.ComboChains!.Single();
        Check.Equal((byte)0,page.Key);
        Check.True(page.Value.Select(g=>g.Root).SequenceEqual(new ushort[]{118,119,120,121,122,123}));
        Check.True(page.Value[0].Children is [8] && page.Value[1].Children is [46]);
        Check.True(page.Value.Skip(2).All(g=>g.Children.IsEmpty));
    }

    private sealed record Seed(QuestCinematicTests.Fixture Fixture):IModuleOutcome
    {
        public string Status=>"SyntheticOnly";
        public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets];
    }

    private sealed class Owner(QuestCinematicTests.Fixture fixture,Catalog catalog):ICommandExecutor
    {
        private readonly LocalSkillsExecutor _skills=new(fixture.Store,catalog,new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"ComboBootstrap"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticOnly",new Seed(fixture)))
                :_skills.ExecuteAsync(command,context,token);
    }

    private sealed class Catalog:ILocalSkillCatalog
    {
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>job==9
            ?[new(118,1,0),new(119,1,1),new(120,1,2),new(121,1,3),new(122,1,4),new(123,1,5),new(46,1,102),new(8,1,103)]:[];
        public ImmutableArray<LocalComboGroup> ComboPreset(byte job)=>job==9
            ?[new(118,[46,8]),new(119,[]),new(120,[]),new(121,[]),new(122,[]),new(123,[])]:[];
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==9 && id is 8 or 46 or >=118 and <=123
            ?new(id,true,1,0,[1],[],[],[],[],[0],[],1,new string('A',64)):null;
    }
}
