using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static class TitleDungeonTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Title dungeon clears match the PVF dungeon, clock, coin receipt and exact tower floor",Floors);
        yield return("Title Ozma personal participation, skipped areas and paid coins persist across maps",Ozma);
        yield return("Title Siroco tracks personal deaths and shared clears without crediting guide or replay",Siroco);
        yield return("Title officers retain the opening commander and real squad leader, not replacements",Officers);
        yield return("Title raid final counts prior participants without crediting another party's boss or a GM clear",OtherParty);
        yield return("Title classic paid battlefield kills and final objectives require the participant and the real route",Classic);
    }

    private static LocalCharacter Hero()=>new(1,0,"Hero",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),0,0,0,0,0,0,"")
        {Gameplay=new LocalGameplayProfile([],LocalProgressionState.Empty,LocalQuestState.Empty,true)};
    private static LocalDungeonState Run(uint id,int gate=100)=>new(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,
        gate,[],new(id,1,0,0,0,new(0,0,10,[]))){RunId=Guid.NewGuid(),DungeonCleared=true};
    private static ushort Left(LocalCharacter hero,uint quest)
        =>LocalTitleQuestRules.Remaining(hero,LocalTitleQuestRules.Catalog.Single(r=>r.Quest==quest));
    private static LocalTitleRule Rule(uint id,ushort count=1)=>new(id,1,0,1,count,10,"raid phase clear",[],false);

    private static Task Floors()
    {
        LocalTitleRule Clear(uint quest,int id,int floor)=>Rule(quest) with {Type="condition under clear",SubType=6,Data=[id,floor]};
        using var scope=LocalTitleQuestRules.UseCatalog([
            Clear(7012,100000157,-1),Clear(7017,100002473,10),Clear(7018,100002473,20),
            Clear(6559,63,-1),Clear(6558,64,-1) with {SubType=0,Data=[64,-1,600]},
            Clear(6556,-1,-1) with {SubType=4,DungeonLimits=[62,63,64],Goal=10}]);
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        var prison=Run(100000157);
        prison=prison with {Definition=prison.Definition! with {Abaddon=true},
            AbaddonEntry=new("test",1,prison.RunId,100000157,1,1,"",0)};
        var hero=Hero();
        Check.Equal(hero,LocalTitleDungeon.Cleared(hero,prison with {DungeonCleared=false},assets));
        Check.Equal(hero,LocalTitleDungeon.Cleared(hero,prison with {TitleGmKill=true},assets));
        hero=LocalTitleDungeon.Cleared(hero,prison,assets);
        Check.Equal((ushort)0,Left(hero,7012));
        var tower=Run(100002473);
        tower=tower with {Definition=tower.Definition! with {GraveFloor=10},
            GraveEntry=new("test",1,tower.RunId,100002473,10,100002473,1,1,"",1,1)};
        hero=LocalTitleDungeon.Cleared(hero,tower,assets);
        Check.Equal((ushort)0,Left(hero,7017));Check.Equal((ushort)1,Left(hero,7018));
        var timed=Run(64) with {ClearElapsedMilliseconds=600001};
        string key=$"revive:{timed.RunId:N}:1";
        var paid=assets with {Receipts=assets.Receipts.Add(key,new(key,"",""))};
        Check.Equal(hero,LocalTitleDungeon.Cleared(hero,timed,paid));
        hero=LocalTitleDungeon.Cleared(hero,timed with {ClearElapsedMilliseconds=600000},paid);
        Check.Equal((ushort)0,Left(hero,6558));Check.Equal((ushort)10,Left(hero,6556));
        hero=LocalTitleDungeon.Cleared(hero,Run(63),paid);
        Check.Equal((ushort)9,Left(hero,6556));Check.Equal((ushort)1,Left(hero,6559));
        return Task.CompletedTask;
    }

    private static Task Classic()
    {
        using var scope=LocalTitleQuestRules.UseCatalog([
            Rule(7003,30) with {Type="clear a dungeon",SubType=6,Data=[291100364,-1,291100339,-1]},
            Rule(7004,5) with {Data=[0,2,5,12]},
            Rule(7005,10) with {Data=[0,2,10,11]},
            Rule(7007,100) with {Type="hunt monster",Data=[-1,-1,-5,1],DungeonLimits=[291100364,291100339]},
            Rule(7008) with {Type="condition under clear",SubType=4,DungeonLimits=[291100364,291100339]},
            Rule(8919,30) with {Data=[2,3,30,2]},
            Rule(8920,30) with {Type="clear a dungeon",SubType=6,Data=[4995,-1,4996,-1,4997,-1,4998,-1]},
            Rule(8922) with {Type="clear a dungeon",SubType=6,Data=[5003,-1]},
            Rule(8923,10) with {Data=[1,3,10,14]},Rule(8924) with {Data=[0,3,0,15]}]);
        var war=new LocalClassicRaidRun(false,false);
        Check.Equal(false,war.Advance(384).BaseAlert);
        Check.Equal(true,war.Advance(385).BaseAlert);
        Check.Equal(0,war.Advance(385).LostAt);
        Check.Equal(true,war.Advance(390).BaseAlert);
        var defended=war.Advance(385) with {Forces=[]};
        Check.Equal(true,defended.Advance(399).BaseAlert);
        var raid=new LocalRaidState(0x012D0001,new(2,"normal",0,0,0,7)){Instance=Guid.NewGuid(),Classic=war,PaidEntry=war.Ticket};
        var first=Run(291100364,raid.Gate);var last=Run(291100339,raid.Gate);
        var hero=Hero();
        Check.Equal(hero,LocalTitleDungeon.EnterRaid(hero,raid with {PaidEntry=0},first));
        var guide=war with {Single=true};
        Check.Equal(hero,LocalTitleDungeon.EnterRaid(hero,raid with {Classic=guide,PaidEntry=guide.Ticket,Options=new(2,"guide",1,0,0,7)},first));
        hero=LocalTitleDungeon.EnterRaid(hero,raid,first);
        Check.Equal(hero,LocalTitleDungeon.FiendKill(hero,raid,last));
        Check.Equal(hero,LocalTitleDungeon.FiendKill(hero,raid,first with {TitleGmKill=true}));
        hero=LocalTitleDungeon.FiendKill(hero,raid,first);Check.Equal((ushort)99,Left(hero,7007));
        hero=LocalTitleDungeon.RaidFailure(hero,raid,first,true);
        var half=raid with {Classic=war with {Cleared=[291100364],LastRun=first.RunId}};
        hero=LocalTitleDungeon.RaidCleared(hero,half,291100364);Check.Equal((ushort)30,Left(hero,7003));
        var finish=raid with {Classic=war with {Cleared=[291100364,291100339],LastRun=last.RunId}};
        Check.Equal(hero,LocalTitleDungeon.RaidCleared(hero,finish,291100339));
        hero=LocalTitleDungeon.EnterRaid(hero,half,last);
        Check.Equal(hero,LocalTitleDungeon.RaidCleared(hero,finish with {TitleGmClear=true},291100339));
        var earned=LocalTitleDungeon.RaidCleared(hero,finish,291100339);
        Check.Equal((ushort)29,Left(earned,7003));Check.Equal((ushort)9,Left(earned,7005));Check.Equal((ushort)0,Left(earned,7008));
        Check.Equal((ushort)4,Left(earned,7004));
        var alerted=finish with {Classic=finish.Classic! with {BaseAlert=defended.BaseAlert}};
        Check.Equal((ushort)5,Left(LocalTitleDungeon.RaidCleared(hero,alerted,291100339),7004));
        Check.Equal(earned,LocalTitleDungeon.RaidCleared(earned,finish,291100339));
        var paid=LocalTitleDungeon.RaidFailure(hero,half,last,true);
        var detour=finish with {Classic=finish.Classic! with {Cleared=[291100364,291100349,291100339]}};
        paid=LocalTitleDungeon.RaidCleared(paid,detour,291100339);
        Check.Equal((ushort)10,Left(paid,7005));Check.Equal((ushort)1,Left(paid,7008));
        var prey=new LocalClassicRaidRun(true,false);
        var team=new LocalRaidState(0x01320001,new(3,"normal",0,0,0,7)){Instance=Guid.NewGuid(),Classic=prey,PaidEntry=prey.Ticket};
        var shrine=Run(4995,team.Gate);var nest=Run(5003,team.Gate);
        var entered=LocalTitleDungeon.EnterRaid(Hero(),team,shrine);
        var wins=team with {Classic=prey with {Cleared=[4995],LastRun=shrine.RunId}};
        var clear=LocalTitleDungeon.RaidCleared(entered,wins,4995);
        Check.Equal((ushort)29,Left(clear,8920));Check.Equal((ushort)30,Left(clear,8919));
        var final=team with {Classic=prey with {Cleared=[4995,4996,4997,4998,5003],LastRun=nest.RunId}};
        var done=LocalTitleDungeon.RaidCleared(LocalTitleDungeon.EnterRaid(clear,team,nest),final,5003);
        Check.Equal((ushort)29,Left(done,8919));Check.Equal((ushort)0,Left(done,8922));
        Check.Equal((ushort)9,Left(done,8923));Check.Equal((ushort)0,Left(done,8924));
        var dead=LocalTitleDungeon.RaidFailure(entered,team,shrine,false);
        dead=LocalTitleDungeon.EnterRaid(dead,team,nest);
        var garden=final with {Classic=final.Classic! with {Cleared=[4995,4996,4997,4998,5002,5003]}};
        dead=LocalTitleDungeon.RaidCleared(dead,garden,5003);
        Check.Equal((ushort)10,Left(dead,8923));Check.Equal((ushort)1,Left(dead,8924));
        return Task.CompletedTask;
    }

    private static Task Ozma()
    {
        using var scope=LocalTitleQuestRules.UseCatalog([Rule(7028,5),Rule(7029,5),Rule(7030,30),Rule(7033),
            Rule(7032,100) with {Type="clear a dungeon",SubType=6,Data=[100000593,-1,100000612,-1]}]);
        var raid=new LocalRaidState(0x014C0001,new(7,"normal",0,0,0,7))
            {Instance=Guid.NewGuid(),Guide=new(){Normal=true}};
        var first=Run(100000593,raid.Gate);
        var hero=LocalTitleDungeon.EnterRaid(Hero(),raid,first);
        hero=LocalTitleDungeon.RaidFailure(hero,raid,first,true);
        // 退出该图仍然算进入过。换图不清除本团已花费的复活币。
        hero=hero with {Gameplay=hero.Gameplay with
            {TitleRaidVisit=JsonSerializer.Deserialize<LocalTitleRaidVisit>(JsonSerializer.Serialize(hero.Gameplay.TitleRaidVisit))}};
        var end=Run(100000612,raid.Gate);
        var phase2=raid with {Guide=raid.Guide with {Cleared=[100000601]}};
        var finished=phase2 with {Guide=phase2.Guide with {Cleared=[100000601,100000612],LastRun=end.RunId}};
        Check.Equal(hero,LocalTitleDungeon.RaidCleared(hero,finished,100000612));
        hero=LocalTitleDungeon.EnterRaid(hero,phase2,end);
        hero=LocalTitleDungeon.RaidCleared(hero,finished,100000612);
        Check.Equal((ushort)5,Left(hero,7028));Check.Equal((ushort)5,Left(hero,7029));Check.Equal((ushort)1,Left(hero,7033));
        Check.Equal((ushort)29,Left(hero,7030));Check.Equal((ushort)99,Left(hero,7032));
        Check.Equal(hero,LocalTitleDungeon.RaidCleared(hero,finished,100000612));
        var clean=LocalTitleDungeon.EnterRaid(Hero(),raid,Run(100000592,raid.Gate));
        clean=LocalTitleDungeon.EnterRaid(clean,phase2,end);
        var chaos=finished with {Guide=finished.Guide with {Cleared=[100000595,100000600,100000601,100000612]}};
        clean=LocalTitleDungeon.RaidCleared(clean,chaos,100000612);
        Check.Equal((ushort)4,Left(clean,7028));Check.Equal((ushort)4,Left(clean,7029));Check.Equal((ushort)0,Left(clean,7033));
        return Task.CompletedTask;
    }

    private static Task Siroco()
    {
        using var scope=LocalTitleQuestRules.UseCatalog([Rule(8728,30),Rule(8731,10),Rule(8732,10),Rule(8733)]);
        var raid=new LocalRaidState(0x01430001,new(6,"normal",0,0,0,7))
            {Instance=Guid.NewGuid(),Siroco=new(false)};
        var first=Run(100000231,raid.Gate);
        var hero=Hero();
        var guide=raid with {Siroco=new(true),Options=raid.Options! with {Option0=1}};
        Check.Equal(hero,LocalTitleDungeon.EnterRaid(hero,guide,Run(100000387,guide.Gate)));
        hero=LocalTitleDungeon.EnterRaid(hero,raid,first);
        hero=LocalTitleDungeon.RaidFailure(hero,raid,first,false);
        var end=Run(100000271,raid.Gate);
        var phase2=raid with {Siroco=new(false){Cleared=[100000243,100000245,100000246]}};
        var finished=phase2 with {Siroco=phase2.Siroco! with
            {Cleared=[100000243,100000245,100000246,100000271],LastRun=end.RunId}};
        var paid=LocalTitleDungeon.RaidCleared(LocalTitleDungeon.EnterRaid(hero,phase2,end),finished,100000271);
        Check.Equal((ushort)29,Left(paid,8728));Check.Equal((ushort)10,Left(paid,8731));
        Check.Equal((ushort)9,Left(paid,8732));Check.Equal((ushort)1,Left(paid,8733));
        Check.Equal(paid,LocalTitleDungeon.RaidCleared(paid,finished,100000271));
        var next=Guid.NewGuid();
        hero=LocalTitleDungeon.EnterRaid(hero,raid with {Instance=next},first);
        hero=LocalTitleDungeon.EnterRaid(hero,phase2 with {Instance=next},end);
        hero=LocalTitleDungeon.RaidCleared(hero,finished with {Instance=next},100000271);
        Check.Equal((ushort)0,Left(hero,8733));
        return Task.CompletedTask;
    }

    private static Task Officers()
    {
        using var scope=LocalTitleQuestRules.UseCatalog([Rule(8729,15),Rule(8730,15)]);
        var raid=new LocalRaidState(0x01430001,new(6,"normal",0,0,0,7))
            {Instance=Guid.NewGuid(),Siroco=new(false)};
        var run=Run(100000271,raid.Gate);
        var hero=LocalTitleDungeon.EnterRaid(Hero(),raid,run);
        LocalRaidTitleOfficers Roster(ushort leader,params (ushort,byte)[] seats)
            =>LocalRaidModule.TitleOfficers(raid.Instance,leader,seats);
        var opening=Roster(1,(1,1),(2,1),(3,2),(4,2),(5,3),(6,0));
        Check.True(opening.LeadsSquad(1)&&opening.LeadsSquad(3)&&!opening.LeadsSquad(5)&&!opening.LeadsSquad(6));
        Check.True(opening.Retained(opening with {Instance=Guid.NewGuid()})==null);
        var finish=raid with {Siroco=new(false){Cleared=[100000245,100000246,100000271],LastRun=run.RunId}};
        LocalCharacter Grant(LocalRaidTitleOfficers current)=>LocalTitleDungeon.RaidCleared(hero,
            finish with {TitleOfficers=opening.Retained(current)},100000271);
        var kept=Grant(opening);
        Check.Equal((ushort)14,Left(kept,8729));Check.Equal((ushort)14,Left(kept,8730));
        var alone=Grant(Roster(1,(1,1)));
        Check.Equal((ushort)14,Left(alone,8729));Check.Equal((ushort)15,Left(alone,8730));
        var moved=Grant(Roster(1,(1,2),(3,2),(2,1),(4,1)));
        Check.Equal((ushort)14,Left(moved,8729));Check.Equal((ushort)15,Left(moved,8730));
        var replaced=Grant(Roster(2,(2,1),(1,1)));
        Check.Equal((ushort)15,Left(replaced,8729));Check.Equal((ushort)15,Left(replaced,8730));
        return Task.CompletedTask;
    }

    private static Task OtherParty()
    {
        using var scope=LocalTitleQuestRules.UseCatalog([Rule(7030,30),Rule(7031,5),
            Rule(7032,100) with {Type="clear a dungeon",SubType=6,Data=[100000594,-1,100000612,-1]}]);
        var raid=new LocalRaidState(0x014C0001,new(7,"normal",0,0,0,7))
            {Instance=Guid.NewGuid(),Guide=new(){Normal=true}};
        var first=Run(100000594,raid.Gate);
        var entered=LocalTitleDungeon.EnterRaid(Hero(),raid,first);
        var firstClear=raid with {Guide=raid.Guide with {Cleared=[100000594],LastRun=first.RunId}};
        var hero=LocalTitleDungeon.RaidCleared(entered,firstClear,100000594);
        Check.Equal((ushort)99,Left(hero,7032));Check.Equal((ushort)30,Left(hero,7030));
        var roles=LocalRaidModule.TitleOfficers(raid.Instance,1,[(1,1),(2,2)]);
        var finished=raid with {TitleOfficers=roles,Guide=raid.Guide with
            {Cleared=[100000594,100000601,100000612],LastRun=Guid.NewGuid()}};
        Check.Equal(entered,LocalTitleDungeon.RaidCleared(entered,finished,100000612));
        Check.Equal(hero,LocalTitleDungeon.RaidCleared(hero,finished with {TitleGmClear=true},100000612));
        var paid=LocalTitleDungeon.RaidCleared(hero,finished,100000612);
        Check.Equal((ushort)29,Left(paid,7030));Check.Equal((ushort)4,Left(paid,7031));Check.Equal((ushort)99,Left(paid,7032));
        Check.Equal(paid,LocalTitleDungeon.RaidCleared(paid,finished,100000612));
        return Task.CompletedTask;
    }
}
