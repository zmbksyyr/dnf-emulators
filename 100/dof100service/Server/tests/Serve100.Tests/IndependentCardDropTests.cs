using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class IndependentCardDropTests
{
    private static readonly LocalItemTemplate Card=new(10154434,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,new('A',64))
        {MonsterCard=true,WeaponQualification=LocalWeaponQualification.None};
    private static LocalDungeonState Run(byte level,byte difficulty)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(700,level,3)]);
        var definition=new LocalDungeonDefinition(901,100,0,0,0,room){Rooms=[room],Difficulty=difficulty,ResourceHash=new('D',64)};
        return new(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,184,[901],definition,123)
            {RunId=Guid.Parse("b7de3abe-f426-43e0-acb6-a9070b72ce64"),Room=room,ActorFirst=402};
    }
    private static string Wrap(string rows)=>"[independent drop]\n"+rows+"[/independent drop]";
    private static string Row(int flag,string probability,string quantity,string limits="0 0 -1")
        =>$"0 700 {(flag==3?Card.TemplateId:0)} {probability} {quantity} {limits} {flag}\n"
            +(flag==4?$"[list]\n{Card.TemplateId} 1\n[/list]\n":"");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Independent cards select matching difficulty quantities and retain saturated probability thresholds",DifficultyColumns);
        yield return("Independent cards enforce lower upper and explicit difficulty constraints",Eligibility);
        yield return("Independent cards preserve duplicate records as separate repeatable draws",DuplicateRows);
    }
    private static Task DifficultyColumns()
    {
        foreach(int flag in new[]{3,4})
        {
            var catalog=LocalIndependentCardDropCatalog.Parse(Wrap(Row(flag,"0 1000000 1000001 2000000 1000000","1 2 3 4 0")),[Card]);
            for(byte difficulty=0;difficulty<5;difficulty++)
            {
                var run=Run(100,difficulty);var rows=catalog.Roll(run,402,run.Room!.Monsters[0]);
                uint expected=new uint[]{0,2,3,4,0}[difficulty];
                Check.Equal(expected==0?0:1,rows.Length);
                if(expected>0){Check.Equal(expected,rows[0].ItemCount);Check.Equal(Card.TemplateId,rows[0].Template!.TemplateId);LocalDungeonDropRules.ValidateReward(rows[0]);}
            }
        }
        return Task.CompletedTask;
    }
    private static Task Eligibility()
    {
        foreach(var (minimum,maximum,difficulty) in new (int,int,int)[]{(0,99,-1),(100,0,-1),(99,100,-1),(0,0,2)})
        {
            var catalog=LocalIndependentCardDropCatalog.Parse(Wrap(Row(3,"1000000 1000000 1000000 1000000 1000000","1 1 1 1 1",$"{minimum} {maximum} {difficulty}")),[Card]);
            foreach(byte level in new byte[]{98,99,100,101})foreach(byte mode in new byte[]{0,2,4})
            {
                var run=Run(level,mode);bool eligible=(minimum==0||level>=minimum)&&(maximum==0||level<=maximum)&&(difficulty<0||mode==difficulty);
                Check.Equal(eligible?1:0,catalog.Roll(run,402,run.Room!.Monsters[0]).Length);
            }
        }
        return Task.CompletedTask;
    }
    private static Task DuplicateRows()
    {
        string row=Row(3,"1000000 1000000 1000000 1000000 1000000","1 2 3 4 4");
        var catalog=LocalIndependentCardDropCatalog.Parse(Wrap(row+row),[Card]);var run=Run(100,2);
        var first=catalog.Roll(run,402,run.Room!.Monsters[0]);Check.Equal(2,first.Length);
        Check.True(first.All(r=>r.ItemCount==3));Check.True(first.SequenceEqual(catalog.Roll(run,402,run.Room.Monsters[0])));
        return Task.CompletedTask;
    }
}
