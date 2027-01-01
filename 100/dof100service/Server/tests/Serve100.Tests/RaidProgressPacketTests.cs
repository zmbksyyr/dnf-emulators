using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class RaidProgressPacketTests
{
    private const uint Start=0x60000000,Fork=400001551,Terror=400001552,Tower=400001554,Throne=400001555;
    private static readonly LocalRaidMember Leader=new(735,"队长",9,0x25,100);

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ozma guide progress opens Terror then Throne with a shared clock and ends without fabricated cards",Phases);
        yield return("Ozma guide 0325 and 0424 type 0 opens only the alternate fork and joins Terror",Alternate);
        yield return("Ozma guide progress restarts the tower timer and rejects unavailable routes",Auxiliary);
        yield return("Ozma guide C1898 and N2066 match CH78 reports and keep current sanity across board updates",Sanity);
        yield return("Ozma normal N570 restores Khazan locks, chaos stages and team sanity separately from N2066",NormalSymbols);
        yield return("Ozma normal C654 shared throne damage, squad assignment and support unlock",SharedThrone);
        yield return("Ozma normal throne patterns validate emblem squads, counters and deadlines",ThronePatterns);
        yield return("Ozma normal throne withdrawal recovers HP and garden reopens on its own clock",ThroneRecovery);
    }

    private static Task SharedThrone()
    {
        var room=new LocalDungeonRoom(1,0,100002924,[new(109010898,100,3)]);
        var run=LocalDungeonState.Empty with {RunId=Guid.NewGuid(),Gate=LocalOzmaGuide.Gate,Phase=LocalDungeonPhase.Ready,
            Definition=new(100000610,100,0,1,0,room),Room=room,InitializedRooms=[(1,0)]};
        var stage=new LocalOzmaRun{Normal=true,Cleared=[100000601]};
        Check.True(stage.ReportThrone(run,2,234,3000)==null);
        Check.True(stage.ReportThrone(run with {InitializedRooms=[]},1,234,3000)==null);
        Check.True(stage.ReportThrone(run with {Definition=run.Definition! with {Id=100000608}},1,234,3000)==null);
        var report=LocalRaidPackets.ReadRaidDamage(new PacketWriter().U32(234).U32(3000).U8(0).Bytes());
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadRaidDamage(new PacketWriter().U32(234).U32(10001).U8(0).Bytes()));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadRaidDamage(new PacketWriter().U32(234).U32(2).U8(1).Bytes()));
        var first=stage.ReportThrone(run,1,report.Symbol,report.Damage)!;
        Check.True(!first.Deathless&&first.PatternHp==7000);
        Check.True(!stage.ReportThrone(run,1,234,2999)!.Open(100000608,10)&&first.Open(100000608,10));
        Check.True(ReferenceEquals(first,first.ReportThrone(run,1,234,2000)));
        var second=first.ReportThrone(run,2,235,2000)!;
        Check.True(second.Deathless&&second.PatternHp==5000);
        var state=Progress(1,100000601) with {ThroneDamage=second.ThroneDamage};
        Symbols(LocalRaidPackets.NormalOzmaNotices(new(Start,5),Leader,state,ImmutableHashSet<uint>.Empty,status:true)
            .Single(p=>p.Opcode==570).Body,(105,1),(106,1),(107,1),(216,1),(234,3000),(235,2000),(237,10000),
            (239,1),(242,1),(302,5000),(303,10000),(305,100));
        var unlocked=second with {Cleared=second.Cleared.Add(100000608)};
        Check.True(!unlocked.Deathless);
        var final=unlocked.ReportThrone(run,3,236,10000)!;
        Check.True(final.ThroneDamage is [3000,2000,5000]&&final.PatternHp==1&&!final.Finished);
        return Task.CompletedTask;
    }

    private static LocalDungeonState ThroneRoom()
    {
        var room=new LocalDungeonRoom(1,0,100002924,[new(109010898,100,3)]);
        return LocalDungeonState.Empty with {RunId=Guid.NewGuid(),Gate=LocalOzmaGuide.Gate,Phase=LocalDungeonPhase.Ready,
            Definition=new(100000610,100,0,1,0,room),Room=room,InitializedRooms=[(1,0)]};
    }

    private static Task ThronePatterns()
    {
        var run=ThroneRoom();
        var outside=run with {Room=new LocalDungeonRoom(0,0,1,[])};
        Check.True(!LocalOzmaRun.OccupiesThrone(outside)&&LocalOzmaRun.OccupiesThrone(run));
        Check.True(LocalOzmaRun.OccupiesThrone(outside with {OzmaEgoOrigin=(1,0)}));
        Check.True(!LocalOzmaRun.OccupiesThrone(run with {DungeonCleared=true}));
        var stage=new LocalOzmaRun{Normal=true,Cleared=[100000601,100000608]};
        var fight=stage.AdvanceThrone(1,5,3,false).ReportThrone(run,1,234,7000,2)!;
        Check.True(fight.AdvanceThrone(60,5,3,false).Battle is {Timer:21,Due:61});
        var emblem=fight.AdvanceThrone(61,5,3,false);
        Check.True(emblem.Battle is {Timer:25,Pattern:249,Remaining:1,Due:96,EmblemSquad:1 or 3});
        int chosen=emblem.Battle.EmblemSquad,other=4-chosen;
        Check.True(emblem.AdvanceThrone(62,5,3,false).Battle.EmblemSquad==chosen);
        Check.True(emblem.ReportThrone(run,other,(uint)(249+other),1,62)==null&&emblem.ReportThrone(run,2,251,1,62)==null);
        Check.True(emblem.ReportThrone(run,chosen,(uint)(249+other),1,62)==null);
        var completed=emblem.ReportThrone(run,chosen,(uint)(249+chosen),1,95)!;
        Check.True(completed.Battle is {Timer:21,Due:185,Result:253,Remaining:0,EmblemSquad:0}
            &&completed.Battle.Emblems==1<<(chosen-1)&&completed.ReportThrone(run,chosen,(uint)(249+chosen),1,95)==null);
        Check.True(emblem.ReportThrone(run,chosen,(uint)(249+chosen),1,96)==null&&emblem.AdvanceThrone(96,5,3,false).Battle.Result==254);
        var boundary=stage.AdvanceThrone(0,4,1,false).ReportThrone(run,3,236,4000,1)!;
        var third=boundary.AdvanceThrone(60,4,1,false);
        Check.True(third.Battle is {Pattern:249,EmblemSquad:3,Remaining:1}&&third.ReportThrone(run,3,252,1,61)!.Battle.Result==253);
        var progress=Serve100.Host.LocalRaidModule.OzmaProgress(new LocalRaidState(1,null){Guide=third});
        var packet=LocalRaidPackets.NormalOzmaNotices(new(Start,60),Leader,progress,third.Available(60).ToHashSet(),changed:true)
            .Single(p=>p.Opcode==570).Body;
        Symbols(packet,(105,1),(106,1),(107,1),(229,1),(230,1),(231,1),(236,4000),(237,10000),(239,1),(240,1),
            (249,3),(300,249),(301,1),(302,6000),(303,10000),(304,25),(305,100));
        Check.True(stage.AdvanceThrone(0,1,1,true).ReportThrone(run,1,234,4000,1)!.AdvanceThrone(60,1,1,true).Battle.Pattern==248);
        var solo=stage.AdvanceThrone(0,1,1,true).ReportThrone(run,1,234,8000,1)!.AdvanceThrone(60,1,1,true);
        Check.True(solo.Battle is {Timer:26,Pattern:255,Remaining:5,Due:90});
        Check.True(solo.ReportThrone(run,1,250,1,61)==null&&solo.AdvanceThrone(90,1,1,true).Battle.Result==259);
        for(int i=0;i<5;i++)solo=solo.ReportThrone(run,1,257,1,61+i)!;
        Check.True(solo.Battle is {Timer:21,Result:258,Remaining:0}&&solo.ReportThrone(run,1,257,1,66)==null);
        var chaos=stage with {Cleared=[100000595,100000600,100000606,100000601,100000608]};
        var counter=chaos.AdvanceThrone(0,1,1,false).ReportThrone(run,1,234,8500,1)!.AdvanceThrone(60,1,1,false);
        Check.True(counter.Battle.Remaining==45);
        var player=run with {CharacterId=17};
        var hit=counter.ReportThrone(player,1,257,1,61,1000)!;
        Check.True(hit.ReportThrone(player,1,257,1,61,1299)==null);
        Check.True(hit.ReportThrone(player,1,257,1,61,1300)!.Battle.Remaining==43);
        Check.True(hit.ReportThrone(run with {CharacterId=18},1,257,1,61,1000)!.Battle.Remaining==43);
        var next=hit.AdvanceThrone(90,1,1,false).AdvanceThrone(180,1,1,false);
        Check.True(next.ReportThrone(player,1,257,1,181,1001)!.Battle.Remaining==44);
        foreach(uint id in new uint[]{250,251,252,257})
        {
            Check.Equal(id,LocalRaidPackets.ReadRaidDamage(new PacketWriter().U32(id).U32(1).U8(0).Bytes()).Symbol);
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadRaidDamage(new PacketWriter().U32(id).U32(2).U8(0).Bytes()));
        }
        return Task.CompletedTask;
    }

    private static Task ThroneRecovery()
    {
        var run=ThroneRoom();
        var stage=new LocalOzmaRun{Normal=true,Cleared=[100000601]};
        var active=stage.AdvanceThrone(0,3,3,false).ReportThrone(run,1,234,3000,1)!;
        var one=active.AdvanceThrone(5,2,2,false).AdvanceThrone(25,2,2,false);
        Check.True(one.PatternHp==7000&&one.Battle.Timer==21);
        var empty=one.AdvanceThrone(26,0,0,false);
        Check.True(empty.ThroneDamage is [0,0,0]&&empty.Battle is {Timer:11,InitialHp:7000,Due:31});
        Check.True(empty.AdvanceThrone(30,0,0,false).PatternHp==7000&&empty.AdvanceThrone(226,0,0,false).PatternHp==10000);
        var again=empty.AdvanceThrone(38,1,1,false);
        Check.True(again.Open(100000608,38)&&again.PatternHp==7200&&again.Battle.Due==98);
        Check.True(again.ReportThrone(run,1,234,50,39)!.PatternHp==7150);
        var garden=again with {Cleared=[100000601,100000609],GardenAt=40,GardenBuff=true};
        Check.True(!garden.Open(100000609,159)&&garden.Open(100000609,160));
        Check.True(garden.AdvanceThrone(339,0,0,false).GardenBuff&&!garden.AdvanceThrone(340,0,0,false).GardenBuff);
        var state=Progress(1,100000601,100000609) with {GardenOpens=160,GardenUntil=340,Started=true,
            Timer=25,Due=100,Pattern=249,Remaining=1,EmblemSquad=1,InitialHp=7200,Rooms=3,Parties=2};
        var notices=LocalRaidPackets.NormalOzmaNotices(new(Start,60),Leader,state,ImmutableHashSet<uint>.Empty,status:true).ToArray();
        Symbols(notices.Single(p=>p.Opcode==570).Body,(105,1),(106,1),(107,1),(228,1),(229,2),(230,1),(231,1),(232,1),
            (237,7200),(239,1),(249,1),(300,249),(301,1),(302,7200),(303,7200),(304,25),(305,100));
        Check.True(notices.Where(p=>p.Opcode==583).Select(p=>p.Body[0]).SequenceEqual(new byte[]{1,3,25}));
        Check.Equal((byte)1,notices.Single(p=>p.Opcode==572).Body[11]);
        return Task.CompletedTask;
    }

    private static LocalOzmaProgress Progress(byte phase,params uint[] ids)=>new(phase,ids.ToImmutableHashSet());
    private static Task Alternate()
    {
        const uint entrance=400001553;
        var route=new Serve100.Game.LocalOzmaRun{Alternate=true};
        Check.True(route.Available(0).SequenceEqual(new[]{entrance}));
        Check.True(route.Available(3483).SequenceEqual(new[]{Tower,entrance}));
        var initial=LocalOzmaProgress.Initial with {Alternate=true};
        var opening=Notices(initial,0,changed:true);
        Symbols(opening.Single(r=>r.Opcode==570).Body,(107,1));
        var entering=Notices(initial,3483,entrance);
        Check.Bytes([1,..BitConverter.GetBytes(entrance),1,1,0xdf,2],entering[0].Body);
        Check.Bytes(Convert.FromHexString("001051E3F5050252E3F5050253E3F5050254E3F5050256E3F5050257E3F5050258E3F5050259E3F50502"
            +"5BE3F505025CE3F505005DE3F505005EE3F505000F8AD71702108AD71702118AD71700128AD71700118AD717"),
            entering.Single(r=>r.Opcode==572).Body);
        Check.Throws<ProtocolException>(()=>Notices(initial,30,Fork));
        Check.Throws<ProtocolException>(()=>Notices(Progress(0,Fork) with {Alternate=true},30));
        var cleared=Progress(0,entrance) with {Alternate=true};
        Symbols(Notices(cleared,50,changed:true).Single(r=>r.Opcode==570).Body,(53,1),(107,1));
        Check.True((route with {Cleared=[entrance]}).Available(50).SequenceEqual(new[]{Terror}));
        Check.True((route with {Cleared=[entrance,Terror]}).Available(90).SequenceEqual(new[]{Throne}));
        return Task.CompletedTask;
    }
    private static Task Sanity()
    {
        foreach(var (request,notice) in new[]{
            ("6300000000000000","010000000100000063000000640000000000000000000000"),
            ("6100000000000000","010000000100000061000000640000000000000000000000"),
            ("6000000000000000","010000000100000060000000640000000000000000000000")})
        {
            byte reported=LocalRaidPackets.ReadGuideSanity(Convert.FromHexString(request));
            Check.Bytes(Convert.FromHexString(notice),[..LocalRaidPackets.GuideSanity(1,reported),..new byte[7]]);
        }
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadGuideSanity([]));
        Check.Equal((byte)200,LocalRaidPackets.ReadGuideSanity([200]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadGuideSanity([201]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.GuideSanity(1,200,201));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadGuideSanity([99,0,0,0,0,0,0,1]));
        var gauge=Notices(LocalOzmaProgress.Initial with {Sanity=97},5,Fork).Single(row=>row.Opcode==2066);
        Check.Bytes(Convert.FromHexString("01000000DF020000610000006400000000"),gauge.Body);
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.GuideSanity(1,101));
        return Task.CompletedTask;
    }
    private static Task NormalSymbols()
    {
        static (ushort Opcode,byte[] Body)[] Board(LocalOzmaProgress progress,bool opening=false,bool changed=false,bool status=false)
            =>LocalRaidPackets.NormalOzmaNotices(new(Start,0),Leader,progress,ImmutableHashSet<uint>.Empty,
                opening:opening,changed:changed,status:status).ToArray();
        var opening=Board(Progress(0),opening:true);
        Symbols(opening.Single(p=>p.Opcode==570).Body,(107,1),(207,1),(208,100),(215,1),(305,100));
        var locked=Progress(0,100000596,100000603,100000595,100000606);
        Symbols(Board(locked,status:true).Single(p=>p.Opcode==570).Body,
            (51,1),(107,1),(201,2),(207,1),(208,100),(211,1),(213,1),(215,1),(221,1),(223,1),(305,100));
        var unlocked=Progress(0,100000596,100000603,100000595,100000606,100000598,100000600,100000593)
            with {Sanity=198,SanityLimit=200};
        var cleared=Board(unlocked,changed:true);
        Symbols(cleared.Single(p=>p.Opcode==570).Body,
            (51,1),(107,1),(201,3),(208,100),(211,1),(212,1),(213,1),(214,1),(221,1),(222,1),(223,1),(305,130));
        Check.Bytes(Convert.FromHexString("01000000DF020000C6000000C800000000"),cleared.Single(p=>p.Opcode==2066).Body);
        Check.True(!Board(unlocked).Any(p=>p.Opcode==570));
        var second=Progress(1,100000596,100000603,100000601,100000593,100000600);
        Symbols(Board(second,changed:true).Single(p=>p.Opcode==570).Body,
            (51,1),(105,1),(106,1),(107,1),(201,1),(212,1),(214,1),(216,1),(222,1),
            (237,10000),(239,1),(302,10000),(303,10000),(305,130));
        Check.Equal((ushort)572,Board(Progress(1,100000601,100000610),status:true,changed:true).Single().Opcode);
        return Task.CompletedTask;
    }
    private static (ushort Opcode,byte[] Body)[] Notices(LocalOzmaProgress progress,int elapsed,uint current=0,bool changed=false)
        =>LocalRaidPackets.OzmaNotices(new(Start,elapsed,current),Leader,progress,
            includeParticipants:current!=0,changed:changed).ToArray();

    // Synthetic post-clear vectors based on ozma.etc and the opening packet format.
    private static Task Phases()
    {
        var first=Progress(0,Fork);
        var cleared=Notices(first,150,changed:true);
        Check.True(cleared.Select(p=>p.Opcode).SequenceEqual(new ushort[]{583,570,572,584,2066}));
        Symbols(cleared[1].Body,(51,1),(107,1),(129,1));
        var entering=Notices(first,155,Terror);
        Check.True(entering.Select(p=>p.Opcode).SequenceEqual(new ushort[]{571,583,572,584,2066}));
        Check.Bytes(Convert.FromHexString("01108AD7170101DF02"),entering[0].Body);
        Check.Bytes(Convert.FromHexString("001051E3F5050052E3F5050053E3F5050054E3F5050356E3F5050057E3F5050058E3F5050059E3F50502"
            +"5BE3F505025CE3F505025DE3F505025EE3F505020F8AD71703108AD71700118AD71702128AD71702108AD717"),entering[2].Body);
        var second=Progress(1,Fork,Terror);
        var next=Notices(second,725,changed:true);
        Check.True(next.Select(p=>p.Opcode).SequenceEqual(new ushort[]{570,572,584,574,2066}));
        Symbols(next[0].Body,(51,1),(105,1),(106,1),(107,1),(129,1),(237,10000),(239,1),(302,10000),(303,10000));
        Check.Bytes(Convert.FromHexString("010560E3F5050261E3F5050263E3F5050264E3F50502138AD7170000000000"),next[1].Body);
        Check.Bytes(Convert.FromHexString("003B0B0000"),next[2].Body);
        Check.Bytes([2,1,..new byte[14]],next[3].Body);
        var throne=Notices(second,730,Throne);
        Check.True(throne.Select(p=>p.Opcode).SequenceEqual(new ushort[]{571,572,584,2066}));
        Check.Bytes(Convert.FromHexString("01138AD7170101DF02"),throne[0].Body);
        Check.Bytes(Convert.FromHexString("138AD717"),throne[1].Body[^4..]);
        var final=Notices(Progress(1,Fork,Terror,Throne),830,changed:true).Single();
        Check.Equal((ushort)572,final.Opcode);
        Check.Bytes(Convert.FromHexString("010560E3F5050261E3F5050263E3F5050264E3F50502138AD7170300000000"),final.Body);
        return Task.CompletedTask;
    }

    private static void Symbols(byte[] body,params (int Id,int Value)[] expected)
    {
        var reader=new PacketReader(body);
        Check.Equal((byte)100,reader.U8());
        var actual=new List<(int,int)>();
        for(int i=0;i<100;i++)
        {
            int id=reader.I32(),value=reader.I32();
            if(value!=0)actual.Add((id,value));
        }
        reader.End();
        Check.True(actual.SequenceEqual(expected));
    }

    private static Task Auxiliary()
    {
        var first=Progress(0,Fork);
        Check.Bytes(Convert.FromHexString("01128AD7170101DF02"),Notices(first,300,Tower)[0].Body);
        var reset=Progress(0,Fork,Tower) with {AuxiliaryReset=370};
        var closed=Notices(reset,370);
        Check.Equal((byte)1,closed[1].Body[^5]);
        Check.Bytes(Convert.FromHexString("01128AD7179E0200602C010000"),closed[0].Body);
        Check.Bytes(Convert.FromHexString("01128AD7179E02006001000000"),Notices(reset,669)[0].Body);
        var reopened=Notices(reset,670);
        Check.Equal((byte)0,reopened[1].Body[^5]);
        Check.Bytes(Convert.FromHexString("02128AD717CA0300602C010000"),reopened[0].Body);
        Check.Throws<ProtocolException>(()=>Notices(reset,369));
        Check.Throws<ProtocolException>(()=>Notices(reset,669,Tower));
        Check.Throws<ProtocolException>(()=>Notices(first,299,Tower));
        Check.Throws<ProtocolException>(()=>Notices(first,400,Throne));
        Check.Throws<ProtocolException>(()=>Notices(first,400,Fork));
        Check.Throws<ProtocolException>(()=>Notices(first,400,100000598));
        Check.Throws<ProtocolException>(()=>Notices(LocalOzmaProgress.Initial,120,Terror));
        Check.Throws<ProtocolException>(()=>Notices(Progress(1,Terror),400));
        Check.Throws<ProtocolException>(()=>Notices(Progress(1,Fork,Terror),400,Tower));
        Check.Throws<ProtocolException>(()=>Notices(Progress(0,400001553),400));
        Check.Throws<ProtocolException>(()=>Notices(Progress(2,Fork,Terror),400));
        return Task.CompletedTask;
    }
}
