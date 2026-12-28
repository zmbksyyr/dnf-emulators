using Serve100.Game;

namespace Serve100.Tests;

internal static class ClassicRaidFieldTests
{
    public static Task Run()
    {
        var war=new LocalClassicRaidRun(false,false);
        Check.True(war.Advance(99).Enemies.Any(w=>w.Area==14));
        Check.True(war.Advance(100).Enemies.Any(w=>w.Area==9));
        Check.True(!war.BaseLost(389)&&war.BaseLost(390));
        Check.True(war.Advance(130).Advance(300).Enemies.SequenceEqual(war.Advance(300).Enemies));
        var field=war.Clear(291100348,Guid.NewGuid(),1).Clear(291100350,Guid.NewGuid(),2)
            .Clear(291100352,Guid.NewGuid(),3).Clear(291100353,Guid.NewGuid(),4)
            .Clear(291100361,Guid.NewGuid(),5);
        foreach(int t in new[]{301,601})
            field=field.Clear(291100350,Guid.NewGuid(),t).Clear(291100352,Guid.NewGuid(),t);
        Check.True(!field.Available(724).Contains(291100361u));
        Check.True(field.Available(725).Contains(291100361u)&&field.Advance(725).Enemies.Any(w=>w.Area==24));
        var prey=new LocalClassicRaidRun(true,false);
        var battle=Guid.NewGuid();
        var assigned=prey.Allocate(battle);
        var stops=Enumerable.Range(301,16).Select(assigned.StopMap).ToArray();
        Check.True(stops.SequenceEqual(Enumerable.Range(301,16).Select(prey.Allocate(battle).StopMap)));
        Check.Equal(4,stops.Where((id,i)=>i%4==0&&id is >=4995 and <=4998).Distinct().Count());
        Check.Equal(2,stops.Where(id=>id is >=4988 and <=4990).Distinct().Count());
        return Task.CompletedTask;
    }
}
