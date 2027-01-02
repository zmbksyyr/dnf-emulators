using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ClassicRaidFieldTests
{
    public static Task Run()
    {
        var war=new LocalClassicRaidRun(false,false);
        // 下路 19 在第 300 秒迎敌，本次实机停留在此处。
        Check.Equal(0u,war.FiendEncounter(8,299).Dungeon);
        Check.Equal(291100342u,war.FiendEncounter(8,300).Dungeon);
        Check.True(LocalRaidModule.FiendDirections(8,5,false)!.Contains("按上进 20"));
        Check.True(LocalRaidModule.FiendDirections(8,12,false)==null);
        static (int Id,int Value)[] Facilities(uint[] now,uint[]? prior,bool rejoin=false)
        {
            var p=new LocalClassicProgress(false,false,1,false,3600,now,0,default,0,0,LocalClassicRaidRun.FiendMap,8);
            var notices=LocalRaidPackets.ClassicNotices(new(100,1,0),new(1,"队长",0,0,100),p,new HashSet<uint>(),
                changed:true,resuming:rejoin,previousCleared:prior);
            var r=new PacketReader(notices.Single(n=>n.Opcode==1518).Body);
            int count=r.U8();
            var rows=new List<(int,int)>();
            for(int i=0;i<count;i++)
            {
                int id=r.I32(),value=r.I32();
                if(id is >=81 and <=88 or 105)rows.Add((id,value));
            }
            r.End();
            return rows.ToArray();
        }
        Check.True(Facilities([],null).SequenceEqual([(81,0),(82,0),(83,1),(84,1),(85,1),(86,1),(87,1),(88,1),(105,1)]));
        Check.Equal(0,Facilities([],[]).Length);
        Check.True(Facilities([291100353],[]).SequenceEqual([(83,0)]));
        Check.True(Facilities([],[291100361]).SequenceEqual([(86,1)]));
        Check.True(Facilities([291100353],[291100353],true).SequenceEqual(Facilities([291100353],null)));
        foreach(int empty in new[]{2,3,4,5,6,7,8,9,10,11,12,13,20,22,24,25,26,30,31})
            Check.Equal(0u,war.FiendEncounter(empty,0).Dungeon);
        foreach(int occupied in new[]{14,15,16,17,18,19,21,23})
            Check.Equal(LocalClassicRaidRun.FiendMap(occupied),war.FiendEncounter(occupied,0).Dungeon);
        // 三座前哨封路，打通一条路才可抵达兵营。
        var opened=war.Clear(291100353,Guid.NewGuid(),1);
        foreach(int barracks in new[]{27,28,29})
        {
            Check.Equal(0u,war.FiendEncounter(barracks,0).Dungeon);
            Check.Equal(LocalClassicRaidRun.FiendMap(barracks),opened.FiendEncounter(barracks,1).Dungeon);
        }
        Check.Equal(0u,war.FiendEncounter(14,100).Dungeon);
        Check.Equal(291100343u,war.FiendEncounter(9,100).Dungeon);
        Check.Equal(0u,war.Clear(291100348,Guid.NewGuid(),1).FiendEncounter(14,2).Dungeon);
        Check.Equal(0u,war.FiendEncounter(15,390).Dungeon);
        Check.True(war.Advance(99).Enemies.Any(w=>w.Area==14));
        Check.True(war.Advance(100).Enemies.Any(w=>w.Area==9));
        Check.True(!war.BaseLost(389)&&war.BaseLost(390));
        Check.True(war.Advance(130).Advance(300).Enemies.SequenceEqual(war.Advance(300).Enemies));
        var visit=Guid.NewGuid();
        var wave=war.Forces.Single(w=>w.Area==14) with {Visit=visit,End=220,BattleSeconds=210};
        var held=war.Engage(wave);
        Check.True(held.Advance(219).Forces.Contains(wave));
        Check.True(held.Advance(130).Forces.Any(w=>w.Area==11));
        Check.Equal(0u,held.FiendEncounter(14,150).Dungeon);
        Check.True(ReferenceEquals(held,held.Engage(wave with {Visit=Guid.NewGuid()})));
        Check.Throws<InvalidDataException>(()=>held.Clear(291100348,Guid.NewGuid(),120));
        Check.True(!held.Clear(291100348,visit,120).Forces.Any(w=>w.Serial==wave.Serial));
        Check.True(held.Retreat(Guid.NewGuid(),20).Forces.Contains(wave));
        var moved=held.Retreat(visit,20);
        Check.True(moved.Forces.Any(w=>w.Area==9&&w.End==120&&w.Visit==Guid.Empty));
        Check.True(ReferenceEquals(moved,moved.Retreat(visit,20)));
        Check.True(held.Advance(220).Forces.Any(w=>w.Area==9&&w.End==320&&w.Visit==Guid.Empty));
        Check.True(held.Advance(220).Forces.SequenceEqual(held.Retreat(visit,220).Forces));
        var last=war.Advance(300);
        var baseFight=last.Forces.Single(w=>w.Area==7) with {Visit=visit,End=510,BattleSeconds=210};
        var defending=last.Engage(baseFight);
        Check.True(!defending.BaseLost(390)&&defending.Retreat(visit,390).LostAt==390);
        var board=new LocalClassicProgress(false,false,1,false,3600,[],0,default,0,0,LocalClassicRaidRun.FiendMap,14,
            Enemies:held.Enemies,Battles:[(14,220,210)],PreviousEnemies:war.Enemies);
        var packet=LocalRaidPackets.ClassicNotices(new(100,10,291100348),new(1,"队长",0,0,100),board,new HashSet<uint>(),
            entered:true).Single(n=>n.Opcode==1516);
        var timer=new PacketReader(packet.Body);
        int rows=timer.U8();
        var clocks=new Dictionary<(byte,byte),(uint,int)>();
        for(int i=0;i<rows;i++)clocks.Add((timer.U8(),timer.U8()),(timer.U32(),timer.I32()));
        timer.End();
        Check.Equal((0u,0),clocks[(14,0)]);
        Check.Equal((320u,210),clocks[(14,12)]);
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
