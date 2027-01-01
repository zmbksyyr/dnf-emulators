namespace Serve100.Protocol;

public sealed record LocalClassicProgress(bool Prey,bool Single,byte Phase,bool Finished,int Limit,
    uint[] Cleared,int Health,(int From,int To,int Arrival,int Duration) Flight,int PhaseStarted,
    int ShieldUntil,Func<int,uint> Map,int Area,int Branch=0,
    (int Area,int End,int Serial,int Kind)[]? Enemies=null,int[]? Restores=null,
    (int Area,int End,int Seconds)[]? Battles=null,(int Area,int End,int Serial,int Kind)[]? PreviousEnemies=null);

public static partial class LocalRaidPackets
{
    public const ushort FiendStateOpcode=1511,FiendBossOpcode=1546,FiendSymbolsOpcode=1518;
    public static byte[] FiendState(byte state,bool success=false)=>[state,0,success?(byte)1:(byte)0];

    public static (uint Kind,uint Value) ReadFiendBoss(ReadOnlySpan<byte> body)
    {
        if(body.Length!=8)throw new ProtocolException("Invalid Fiend War boss report length");
        var reader=new PacketReader(body);
        uint kind=reader.U32(),value=reader.U32();
        if(kind>2||kind!=1&&value>100)throw new ProtocolException("Invalid Fiend War boss report");
        return (kind,value);
    }

    public static byte[] FiendPlanetSymbols(bool black,uint mode,uint hp,bool otherCleared)
    {
        int pattern=mode switch {5=>1100,6=>100,7=>11,8=>1,9=>0,_=>throw new ProtocolException("Invalid planet mode")};
        int otherMode=otherCleared?10:4;
        // The native controller waits for both HP views to reach zero before
        // releasing the local boss. This projection never clears the other map.
        int otherHp=otherCleared||hp==0?0:100;
        return ClassicSymbols([(92,black?(int)mode:otherMode),(93,black?otherMode:(int)mode),
            (94,pattern),(95,black?(int)hp:otherHp),(96,black?otherHp:(int)hp)]);
    }

    public static IEnumerable<(ushort Opcode,byte[] Body)> ClassicNotices(LocalRaidClock clock,
        LocalRaidMember leader,LocalClassicProgress p,IReadOnlySet<uint> open,bool opening=false,
        bool entered=false,bool status=false,bool changed=false,bool resuming=false,byte? previousArea=null,
        uint[]? previousCleared=null)
    {
        var notices=new List<(ushort Opcode,byte[] Body)>();
        ushort actor=Actor(leader.Actor);
        byte phase=checked((byte)(p.Phase-1));
        bool refresh=opening||resuming||changed||status;
        if(p.Prey)
        {
            if(refresh&&!p.Finished)
            {
                var state=RunningState();
                state[1]=phase;
                notices.Add((StateOpcode,state));
            }
            if(entered&&clock.CurrentDungeon!=0)
                notices.Add((ParticipationOpcode,Participation([(new LocalRaidRoom(1,clock.CurrentDungeon,[actor],0),1)])));
            notices.Add((570,PreySymbols(clock,p)));
            if(phase==1&&clock.ElapsedSeconds<p.PhaseStarted+30)
                notices.Add((583,new PacketWriter(13).U8(2).U32(1001).U32(clock.StartedAt+(uint)p.PhaseStarted+30)
                    .I32(p.PhaseStarted+30-clock.ElapsedSeconds).Bytes()));
            var maps=Enumerable.Range(phase==0?301:317,phase==0?16:4).Select(p.Map)
                .Where(id=>id!=0).Distinct().Order().ToArray();
            var board=new PacketWriter().U8(phase).U8((byte)maps.Length);
            foreach(uint id in maps)
                board.U32(id).U8(open.Contains(id)?BoardOpen:p.Cleared.Contains(id)?BoardCleared:BoardClosed);
            notices.Add((572,board.U32(clock.CurrentDungeon).Bytes()));
            if(p.Finished)notices.Add((StateOpcode,RewardState(false,true)));
        }
        else
        {
            // Fiend War owns a separate 3-byte state and area board. It does
            // not use the ordinary raid's dungeon selector or party projection.
            // 100CN 0x1418AC890 case 2 每次都会弹出 75516。换区、入图和查战况只刷新战场数据。
            if((opening||resuming)&&!p.Finished)notices.Add((FiendStateOpcode,FiendState(2)));
            if(refresh||entered||p.Finished)
            {
                int area=p.Area;
                if(clock.CurrentDungeon!=0)
                    area=Enumerable.Range(6,38).First(i=>p.Map(i)==clock.CurrentDungeon);
                // 0x1418AD880 按区域、角色维护位置。换区先撤销旧格再登记新格。
                var positions=new PacketWriter().U8(previousArea.HasValue?(byte)2:(byte)1);
                if(previousArea is {} from)positions.U32(2).U8(from).U32(actor).U32(0);
                notices.Add((1513,positions.U32(1).U8(checked((byte)area)).U32(actor).U32(0).Bytes()));
                FiendBoard(notices,p,clock.CurrentDungeon,opening||resuming?null:previousCleared);
            }
            if(!p.Single&&p.Enemies!=null&&!p.Finished)
                FiendWaves(notices,p,clock,refresh||entered);
            if(p.Finished)notices.Add((FiendStateOpcode,FiendState(3,true)));
        }
        if(!p.Finished)notices.Add((584,new PacketWriter(5).U8(0).I32(Math.Max(0,p.Limit-clock.ElapsedSeconds)).Bytes()));
        if(opening||status)notices.Add((1330,GuideStatus(actor)));
        return notices;
    }

    private static byte[] ClassicSymbols(IReadOnlyList<(int Id,int Value)> rows)
    {
        var w=new PacketWriter().U8(checked((byte)rows.Count));
        foreach(var (id,value) in rows)w.I32(id).I32(value);
        return w.Bytes();
    }

    private static byte[] PreySymbols(LocalRaidClock clock,LocalClassicProgress p)
    {
        var f=p.Flight;
        bool sky=p.Phase==2;
        var rows=new List<(int,int)>
        {
            (105,sky?1:0),(106,sky?1:0),(107,1),(129,p.Branch),(140,1),
            (201,p.Health),(202,f.Duration),(203,f.From),(204,f.To),(205,(int)clock.StartedAt+f.Arrival),
            (206,clock.ElapsedSeconds<p.ShieldUntil?1:0),(207,p.Health>6000?0:p.Health>2000?1:2),
            (208,sky?10000-2*p.PhaseStarted:0),
            (217,clock.CurrentDungeon is 4999 or 5001 or 5003 or 291100397?1:0),
            (224,p.Cleared.Count(id=>id is 4991 or 4992 or 291100386 or 291100387)),
            (225,p.Cleared.Contains(291100395u)?1:0)
        };
        if(p.Finished)rows.Add((210,0));
        else if(clock.CurrentDungeon==0)rows.Add((210,10000));
        // prey.etc.symbol 301..320 identify dungeons, 401..420 their island types.
        for(int i=301;i<=320;i++)
        {
            uint id=(i>=317)==sky?p.Map(i):0;
            rows.Add((i,(int)id));
            rows.Add((i+100,id switch
            {
                4993 or 4994 or 291100388 or 291100389=>1,
                4991 or 4992 or 291100386 or 291100387=>2,
                5002 or 291100396=>3,
                >=4995 and <=4998 or >=291100390 and <=291100393=>4,
                >=4988 and <=4990 or 291100382 or 291100384 or 291100385=>5,
                5003 or 291100397=>6,0=>7,_=>0
            }));
        }
        return ClassicSymbols(rows);
    }

    private static void FiendWaves(List<(ushort Opcode,byte[] Body)> notices,LocalClassicProgress p,LocalRaidClock clock,bool refresh)
    {
        int now=clock.ElapsedSeconds;
        bool radar=p.Cleared.Contains(p.Map(15));
        var units=new PacketWriter();
        var timers=new PacketWriter();
        var warning=new PacketWriter();
        byte n=0,t=0,w=0;
        void Timer(int area,int kind,int end,int duration)
        {
            timers.U8((byte)area).U8((byte)kind).U32(end==0?0:clock.StartedAt+(uint)end).I32(duration);
            t++;
        }
        // 0 为敌军移动，12 为交战时限。旧格撤销按上次实发的位置判断，撤退可能发生在任意一秒。
        if(refresh&&p.PreviousEnemies!=null)
            foreach(var old in p.PreviousEnemies)
            {
                if(p.Enemies!.Any(w=>w.Area==old.Area&&w.Serial==old.Serial))continue;
                units.U8((byte)old.Area).I32(old.Serial).U8((byte)(radar?old.Kind:0)).U32(2).U32(2);
                Timer(old.Area,old.End==0?12:0,0,0);
                n++;
            }
        foreach(var (area,end,serial,kind) in p.Enemies!)
        {
            int duration=area is 7 or 11 or 16?130:100;
            int prior=area switch {6=>10,10=>9,9=>14,7=>11,11=>16,8=>12,12=>13,13=>18,14=>20,16=>25,18=>22,20=>24,22=>26,_=>0};
            if(now==end-5)
            {
                int target=area switch {6=>3,7=>4,8=>5,9=>10,10=>6,11=>7,12=>8,13=>12,14=>9,16=>11,18=>13,
                    20=>14,22=>18,24=>20,25=>16,26=>22,_=>0};
                warning.U8((byte)target).U8(1);
                w++;
            }
            if(!refresh&&now!=end-duration)continue;
            if(p.PreviousEnemies==null&&prior!=0&&now==end-duration&&now>0)
            {
                units.U8((byte)prior).I32(serial).U8((byte)(radar?kind:0)).U32(2).U32(2);
                Timer(prior,0,0,0);
                n++;
            }
            units.U8((byte)area).I32(serial).U8((byte)(radar?kind:0)).U32(1).U32(2);
            Timer(area,0,end,end==0?0:duration);
            n++;
        }
        if(refresh&&p.Battles!=null)
            foreach(var battle in p.Battles)Timer(battle.Area,12,battle.End,battle.Seconds);
        if(p.Restores is {} restores)
            for(int i=0;i<restores.Length;i++)
                if(refresh||restores[i]-720==now)
                    Timer(27+i,2,restores[i],restores[i]==0?0:720);
        if(w>0)notices.Add((1512,new PacketWriter().U8(w).Raw(warning.Bytes()).Bytes()));
        if(n>0)notices.Add((1515,new PacketWriter().U8(n).Raw(units.Bytes()).Bytes()));
        if(t>0)notices.Add((1516,new PacketWriter().U8(t).Raw(timers.Bytes()).Bytes()));
    }

    // 100CN handlers 188B190/188ACC0 read 10/14 bytes per unit. Use stable
    // area identities and withdraw cleared rows, including on a restored board.
    private static void FiendBoard(List<(ushort Opcode,byte[] Body)> notices,LocalClassicProgress p,uint current,uint[]? previousCleared)
    {
        bool Won(int area)=>p.Cleared.Contains(p.Map(area));
        bool radar=p.Single?p.Branch==1||Won(38):Won(15);
        bool battery=p.Single?p.Branch==0||Won(40):Won(17);
        var rows=new List<(int Id,int Value)>();
        (int Area,int Kind)[] units=p.Single
            ?p.Branch==0?[(35,2),(36,3),(37,4),(39,7),(42,11),(43,13)]
                :[(35,2),(36,1),(37,9),(39,8),(41,10),(42,12),(43,13)]
            :[(15,5),(17,6),(19,7),(21,8),(23,9),(27,10),(28,11),(29,12)];
        var monsters=new PacketWriter();
        var enemies=new PacketWriter();
        byte count=0;
        foreach(var (area,kind) in units)
        {
            bool monster=area==35&&p.Branch==0;
            bool won=Won(area);
            bool inside=p.Map(area)==current;
            rows.Add((area+(p.Single?98:48),won?0:(monster?2:1)+(inside?2:0)));
            var unit=monster?monsters:enemies;
            unit.U8((byte)area).U32((uint)area).U8((byte)(radar||p.Single?kind:0)).U32(won?2u:1u);
            if(monster)count++;
            else unit.U32(2);
        }
        // 100CN 0x1418AD0A0 对 81..88 每次都广播。首次先给设施再置 105，之后只发实际变化。
        if(p.Single)
        {
            rows.Add((81,radar?1:0));
            rows.Add((82,battery?1:0));
        }
        else
        {
            ReadOnlySpan<int> facilities=[15,17,19,21,23,27,28,29];
            for(int i=0;i<facilities.Length;i++)
            {
                int area=facilities[i];
                bool won=Won(area);
                if(previousCleared!=null&&previousCleared.Contains(p.Map(area))==won)continue;
                bool active=i<2?won:!won;
                rows.Add((81+i,active?1:0));
            }
            if(current is 291100364 or 291100339||Won(30)||Won(31))
            {
                rows.Add((92,Won(30)?10:2));
                rows.Add((93,Won(31)?10:2));
                rows.Add((94,0));
                rows.Add((95,Won(30)?0:100));
                rows.Add((96,Won(31)?0:100));
            }
        }
        if(p.Single||previousCleared==null)
        {
            rows.Add((105,1));
            rows.Add((129,p.Branch));
        }
        if(!p.Single&&p.Enemies!=null)
        {
            if(p.PreviousEnemies!=null)
                foreach(var old in p.PreviousEnemies.Where(old=>!p.Enemies.Any(w=>w.Area==old.Area)))
                    rows.Add((old.Area+48,0));
            foreach(var wave in p.Enemies)rows.Add((wave.Area+48,wave.End==0?3:1));
        }
        notices.Add((1514,new PacketWriter().U8(count).Raw(monsters.Bytes()).Bytes()));
        notices.Add((1515,new PacketWriter().U8((byte)(units.Length-count)).Raw(enemies.Bytes()).Bytes()));
        notices.Add((FiendSymbolsOpcode,ClassicSymbols(rows)));
    }
}
