using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class TownEpisodeTests
{
    internal const string EnterBody="52000000007F01F0000516000000040052E2F50500";
    internal const string ReturnBody="16000000049102F200055200000000006001000000";
    internal const string ObservedReturnBody="16000000049102FE00055200000000006001000000";
    private const string EricaReturnBody="16000000048F03FE00054B00000000006101000000";
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Town episode native NPC target body16 preserves kind0 without ordinary route fallback",Wire);
        yield return("Town episode NPC pair composes accepted quest destination level fixed arrival and postcompletion return",Routes);
    }
    internal static LocalTownRoutes Catalog(bool brokenNpc=false,bool missingSource=false,bool changedReturnPlacement=false)
    {
        var towns=new Dictionary<ushort,string>
        {
            [38]="[area]\n0 `synthetic/out.map`\n[/area]\n[area]\n1 `synthetic/home.map`\n`[gate]` 450 234\n[/area]\n",
            [22]="[area]\n4 `synthetic/jelva.map`\n[permission]\n[need level]\n85\n[need quest]\n3779\n[/need quest]\n[/permission]\n[/area]\n",
            [82]="[area]\n0 `synthetic/episode.map`\n[permission]\n[need level]\n95\n[off quest]\n6423\n[/off quest]\n[in progress quest]\n6420\n[/in progress quest]\n[/permission]\n[/area]\n"
        };
        var maps=new Dictionary<string,string>
        {
            ["synthetic/out.map"]="[town movable area]\n0 0 20 20 38 1\n[/town movable area]\n",
            ["synthetic/home.map"]="[town movable area]\n858 103 30 300 38 0 433 311 0 0 22 4 640 230 0 0 -1 -1\n[/town movable area]\n",
            ["synthetic/jelva.map"]=missingSource?"":"[NPC]\n352 `[left]` 657 "+(changedReturnPlacement?"213":"212")+" 0\n[/NPC]\n",
            ["synthetic/episode.map"]="[NPC]\n100000338 `[right]` 383 210 0\n[/NPC]\n"
        };
        var npcs=new Dictionary<uint,string>
        {
            [352]="[role]\n`[move town]` 100000338\n[/role]\n[npc role data]\n`[move town]`\n[in progress quest]\n6420\n[/in progress quest]\n[open quest]\n6420 6421 6422\n[/open quest]\n[close quest]\n6423\n[/close quest]\n[/npc role data]\n",
            [100000338]="[role]\n`[move town]` "+(brokenNpc?"353":"352")+"\n[/role]\n"
        };
        return LocalTownRoutes.ParseCatalog(towns,maps,npcDefinitions:npcs);
    }
    private static Task Wire()
    {
        var enter=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString(EnterBody));
        Check.Equal(82u,enter.Town);Check.Equal((ushort)383,enter.X);Check.Equal((ushort)240,enter.Y);
        Check.Equal(100000338u,enter.CanonicalTargetNpcId);Check.Equal((byte)0,enter.CanonicalSeriaWarpKind);
        var leave=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString(ReturnBody));
        Check.Equal(22u,leave.Town);Check.Equal((byte)4,leave.Area);Check.Equal(352u,leave.CanonicalTargetNpcId);
        var observed=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString(ObservedReturnBody));
        Check.Equal(22u,observed.Town);Check.Equal((byte)4,observed.Area);Check.Equal((ushort)657,observed.X);
        Check.Equal((ushort)254,observed.Y);Check.Equal(352u,observed.CanonicalTargetNpcId);
        var erica=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString(EricaReturnBody));
        Check.Equal(75u,erica.PreviousTown);Check.Equal((byte)0,erica.PreviousArea);
        Check.Equal(22u,erica.Town);Check.Equal((byte)4,erica.Area);Check.Equal(353u,erica.CanonicalTargetNpcId);
        Check.Equal((ushort)911,erica.X);Check.Equal((ushort)254,erica.Y);Check.Equal((byte)5,erica.Direction);
        foreach(int at in new[]{15,20})
        {
            byte[] body=Convert.FromHexString(EnterBody);body[at]=1;
            Check.Equal(0u,LocalEntryPackets.ReadTownChangeRequest(body).CanonicalTargetNpcId);
        }
        Check.True(!LocalTownRules.ValidChangeFields(new(82,0,383,240,5,22,4){TransitionKind=5,TargetNpcId=100000338}));
        return Task.CompletedTask;
    }
    private static Task Routes()
    {
        var routes=Catalog();var sourcePoint=new LocalTownPoint(22,4,640,230,5);var to=new LocalTownPoint(82,0,383,240,5);
        var c=TownRouteCatalogTests.Character(100,3779) with {Town=22,Area=4,X=640,Y=230};
        Check.True(!routes.AllowsNpcWarp(c,sourcePoint,to,100000338));
        var started=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(6420,new("SYNTHETIC",[1],ImmutableHashSet<string>.Empty))}}};
        Check.True(routes.AllowsNpcWarp(started,sourcePoint,to,100000338));
        var completed=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(6420,1)}}};
        Check.True(routes.AllowsNpcWarp(completed,sourcePoint,to,100000338));
        Check.True(!routes.AllowsTransition(completed,sourcePoint,to));
        Check.True(!routes.AllowsNpcWarp(completed,sourcePoint,to,352));
        Check.True(!routes.AllowsNpcWarp(completed,sourcePoint,to with {X=384},100000338));
        Check.True(!routes.AllowsNpcWarp(completed,sourcePoint with {Area=3},to,100000338));
        Check.True(!routes.AllowsNpcWarp(completed with {Level=94},sourcePoint,to,100000338));
        Check.True(!Catalog(brokenNpc:true).AllowsNpcWarp(completed,sourcePoint,to,100000338));
        Check.True(!Catalog(missingSource:true).AllowsNpcWarp(completed,sourcePoint,to,100000338));
        var finished=completed with {Gameplay=completed.Gameplay with {Quests=completed.Gameplay.Quests with
            {Cleared=completed.Gameplay.Quests.Cleared.Add(6423,1)}}};
        Check.True(!routes.AllowsNpcWarp(finished,sourcePoint,to,100000338));
        var inside=finished with {Town=82,Area=0,X=383,Y=240};
        Check.True(routes.AllowsNpcWarp(inside,to,new(22,4,657,242,5),352));
        var nativeReturn=new LocalTownPoint(22,4,657,254,5);
        Check.True(routes.AllowsNpcWarp(inside,to,nativeReturn,352));
        foreach(var bad in new[]{nativeReturn with {X=658},nativeReturn with {Y=253},nativeReturn with {Y=255},
            nativeReturn with {Direction=4},nativeReturn with {Area=3}})
            Check.True(!routes.AllowsNpcWarp(inside,to,bad,352));
        Check.True(!routes.AllowsNpcWarp(inside,to,nativeReturn,353));
        Check.True(!routes.AllowsNpcWarp(inside,to with {Town=81},nativeReturn,352));
        Check.True(!Catalog(brokenNpc:true).AllowsNpcWarp(inside,to,nativeReturn,352));
        Check.True(!Catalog(missingSource:true).AllowsNpcWarp(inside,to,nativeReturn,352));
        Check.True(!Catalog(changedReturnPlacement:true).AllowsNpcWarp(inside,to,nativeReturn,352));
        Check.True(!routes.AllowsPosition(inside,to));
        Check.True(routes.AllowsMovement(inside,to with {X=59,Y=316}));
        Check.True(routes.AllowsMovement(completed with {Town=82,Area=0},to));
        Check.True(!routes.AllowsMovement(finished,to));
        Check.True(!routes.AllowsMovement(inside,to with {Area=1}));
        Check.True(!routes.AllowsMovement(inside,to with {X=32768}));
        Check.True(!routes.AllowsMovement(inside,to with {Y=32768}));
        Check.True(!routes.AllowsMovement(inside with {Level=94},to));
        var unstarted=inside with {Gameplay=inside.Gameplay with {Quests=inside.Gameplay.Quests with
            {Cleared=inside.Gameplay.Quests.Cleared.Remove(6420)}}};
        Check.True(!routes.AllowsMovement(unstarted,to));
        var activity=new MovementActivity();var composed=new LocalFateTownRoutes(routes,activity);
        Check.True(composed.AllowsMovement(inside,to));
        var camp=activity.Definition!.Town.Camp;
        var camper=inside with {Town=camp.Town,Area=camp.Area};
        Check.True(composed.AllowsMovement(camper,camp));
        Check.True(!composed.AllowsMovement(inside,camp));
        Check.True(!composed.AllowsMovement(camper,camp with {X=32768}));
        Check.True(!composed.AllowsMovement(camper with {Level=0},camp));
        var noOutsidePermission=inside with {Gameplay=inside.Gameplay with {Quests=inside.Gameplay.Quests with
            {Cleared=inside.Gameplay.Quests.Cleared.Remove(3779)}}};
        Check.True(!routes.AllowsNpcWarp(noOutsidePermission,to,new(22,4,657,242,5),352));
        Check.True(!routes.AllowsNpcWarp(noOutsidePermission,to,nativeReturn,352));
        return Task.CompletedTask;
    }
    internal static void Actual(LocalTownRoutes routes)
    {
        var sourcePoint=new LocalTownPoint(22,4,657,242,5);var to=new LocalTownPoint(82,0,383,240,5);
        var c=TownRouteCatalogTests.Character(100,3779,6420) with {Town=22,Area=4,X=657,Y=242};
        Check.True(routes.AllowsNpcWarp(c,sourcePoint,to,100000338),"Actual NPC352 must enter episode via NPC100000338");
        Check.True(!routes.AllowsTransition(c,sourcePoint,to));
        var finished=c with {Town=82,Area=0,X=383,Y=240,Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Cleared=c.Gameplay.Quests.Cleared.Add(6423,1)}}};
        Check.True(!routes.AllowsPosition(finished,to));
        Check.True(routes.AllowsMovement(finished,to with {X=59,Y=316}),"Actual completed episode must retain local movement");
        Check.True(routes.AllowsNpcWarp(finished,to,sourcePoint,352),"Actual completed episode must allow its explicit return NPC");
        Check.True(routes.AllowsNpcWarp(finished,to,sourcePoint with {Y=254},352),"Observed native NPC352 return must match actual PVF route");
        var erika=new LocalTownPoint(22,4,911,242,5);
        var tower=new LocalTownPoint(75,0,524,238,5);
        var nativeTower=tower with {Y=148};
        var towerVisitor=TownRouteCatalogTests.Character(100,3779,6352) with {Town=22,Area=4,X=911,Y=242};
        Check.True(!routes.AllowsNpcWarp(towerVisitor,erika,tower,100000257));
        Check.True(!routes.AllowsNpcWarp(towerVisitor,erika,nativeTower,100000257));
        towerVisitor=towerVisitor with {Gameplay=towerVisitor.Gameplay with {Quests=towerVisitor.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(6061,new("SYNTHETIC",[1],ImmutableHashSet<string>.Empty))}}};
        Check.True(routes.AllowsNpcWarp(towerVisitor,erika,tower,100000257),"Actual NPC353 must reach quest6061 via NPC100000257");
        var island=erika with {X=790,Y=366};
        var visitor=towerVisitor with {X=island.X,Y=island.Y};
        Check.True(routes.AllowsNpcWarp(visitor,island,nativeTower,100000257),"Native Erica menu must enter the tower episode");
        Check.True(!routes.AllowsNpcWarp(visitor with {Level=94},island,nativeTower,100000257));
        Check.True(!routes.AllowsNpcWarp(visitor,island,nativeTower with {Y=149},100000257));
        Check.True(!routes.AllowsNpcWarp(visitor,island,nativeTower with {X=525},100000257));
        Check.True(!routes.AllowsNpcWarp(visitor,island,nativeTower,100000338));
        Check.True(!routes.AllowsNpcWarp(towerVisitor with {Level=94},erika,tower,100000257));
        Check.True(!routes.AllowsNpcWarp(towerVisitor,erika,tower with {Y=239},100000257));
        Check.True(!routes.AllowsNpcWarp(towerVisitor,erika,tower,100000338));
        Check.True(!routes.AllowsTransition(towerVisitor,erika,tower));
        var progressing=TownRouteCatalogTests.Character(100,3779,6061) with {Town=22,Area=4,X=911,Y=242};
        Check.True(routes.AllowsNpcWarp(progressing,erika,tower,100000257));
        var towerDone=TownRouteCatalogTests.Character(100,3779,6061,6066) with {Town=22,Area=4,X=911,Y=242};
        Check.True(!routes.AllowsNpcWarp(towerDone,erika,tower,100000257));
        Check.True(!routes.AllowsNpcWarp(towerDone,erika,nativeTower,100000257));
        towerDone=towerDone with {Town=75,Area=0,X=524,Y=238};
        Check.True(routes.AllowsMovement(towerDone,tower));
        Check.True(routes.AllowsNpcWarp(towerDone,tower,erika,353));
        var request=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString(EricaReturnBody));
        var back=new LocalTownPoint((ushort)request.Town,request.Area,request.X,request.Y,request.Direction);
        var inside=progressing with {Town=75,Area=0,X=345,Y=243};
        var towerPoint=LocalTownRules.Point(inside);
        Check.True(routes.AllowsNpcWarp(inside,towerPoint,back,request.CanonicalTargetNpcId),"Native Erica return during quest progression");
        Check.True(routes.AllowsNpcWarp(towerDone,tower,back,353),"Native Erica return after quest completion");
        foreach(var bad in new[]{back with {X=912},back with {Y=253},back with {Y=255},back with {Area=3},back with {Direction=4}})
            Check.True(!routes.AllowsNpcWarp(inside,towerPoint,bad,353));
        Check.True(!routes.AllowsNpcWarp(inside,towerPoint,back,352));
        Check.True(!routes.AllowsNpcWarp(inside,towerPoint with {Town=82},back,353));
        Check.True(!routes.AllowsNpcWarp(inside with {Level=94},towerPoint,back,353));
        Check.True(!routes.AllowsNpcWarp(inside with {Gameplay=TownRouteCatalogTests.Character(100,3779).Gameplay},towerPoint,back,353));
    }
    private sealed class MovementActivity : ILocalFateCatalog
    {public LocalFateDefinition? Definition {get;}=FateRulesTests.Definition();}
}
