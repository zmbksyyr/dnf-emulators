namespace Serve100.Game;

// CH45/50 use town areas and landing symbols. The negative keys are private to the
// dungeon selector and must not alias ordinary world 201 (超时空之战).
public sealed record LocalClassicRaidRun(bool Prey,bool Single)
{
    public const int FiendGate=-45,PreyGate=-50;
    public int Gate=>Prey?PreyGate:FiendGate;
    public int Limit=>Single&&!Prey?1800:3600;
    public uint Ticket=>Prey?(Single?10309342u:10308560u):(Single?10309054u:10306760u);
    public int Branch {get;init;}
    // 同一场漩涡的两条线路分别保留上轮破防结束时确认的血量。
    public uint BlackHp {get;init;}=100;
    public uint WhiteHp {get;init;}=100;
    public uint[] Cleared {get;init;}=[];
    public Guid LastRun {get;init;}
    public int PhaseStarted {get;init;}
    public int ShieldUntil {get;init;}
    public int ShieldStart {get;init;}
    public uint[]? AssignedStops {get;init;}
    // 行军时 End 是到达时间，交战时为本局副本时限。两者都用同一攻坚时钟。
    public sealed record Wave(int Area,int End,int Serial,int Kind)
    {
        public Guid Visit {get;init;}
        public int BattleSeconds {get;init;}
    }
    public Wave[] Forces {get;init;}=[new(14,100,101,1),new(16,130,102,1),new(18,100,103,1)];
    public int[] Restores {get;init;}=[0,0,0];
    public int[] Reinforce {get;init;}=[300,300,300];
    public int WaveSeed {get;init;}
    public int LostAt {get;init;}
    public bool BaseAlert {get;init;}
    public LocalPreyTowers? Towers {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public (int Area,int End,int Serial,int Kind)[] Enemies=>Forces.Select(f=>(f.Area,f.Visit==Guid.Empty?f.End:0,f.Serial,f.Kind)).ToArray();

    public LocalClassicRaidRun Allocate(Guid instance)
    {
        if(Single)return this;
        int seed=instance.GetHashCode();
        if(!Prey)return this with {WaveSeed=seed,Forces=Forces.Select(w=>w with {Kind=EnemyKind(seed,w.Serial)}).ToArray()};
        // CN100 landing rates 200/200/100, two distinct initial defence forces.
        var random=new Random(seed);
        int[] anchors=[0,4,8,12];
        var other=Enumerable.Range(0,16).Except(anchors).ToArray();
        random.Shuffle(anchors);
        random.Shuffle(other);
        uint[] stops=new uint[16];
        for(int i=0;i<4;i++)
        {
            stops[anchors[i]]=4995u+(uint)i;
            stops[other[i]]=4991u+(uint)i;
        }
        var choices=new List<uint>{4988,4989,4990};
        for(int i=4;i<6;i++)
        {
            int draw=random.Next(choices.Sum(d=>d==4990?1:2));
            uint id=choices.First(d=>(draw-=d==4990?1:2)<0);
            stops[other[i]]=id;
            choices.Remove(id);
        }
        return this with {AssignedStops=stops};
    }

    private static int EnemyKind(int seed,int serial)=>new Random(seed^serial).Next(10)/3+1;
    private static int Destination(int area)=>area switch
    {
        24=>20,20=>14,14=>9,9=>10,10=>6,6=>3,
        25=>16,16=>11,11=>7,7=>4,
        26=>22,22=>18,18=>13,13=>12,12=>8,8=>5,
        _=>throw new InvalidDataException("Unknown Fiend War enemy origin")
    };
    private static int Travel(int area)=>area is 16 or 11 or 7?130:100;
    public bool BaseLost(int elapsed)=>!Prey&&!Single&&Advance(elapsed).LostAt!=0;

    // 只有实际入图的敌军会被冻结。同一波入图后不能被另一局接管。
    public LocalClassicRaidRun Engage(Wave battle)
    {
        int slot=Array.FindIndex(Forces,w=>w.Area==battle.Area&&w.Serial==battle.Serial);
        if(Prey||Single||battle.Visit==Guid.Empty||slot<0||Forces[slot].Visit!=Guid.Empty)
            return this;
        var units=Forces.ToArray();
        units[slot]=battle;
        return this with {Forces=units};
    }

    public LocalClassicRaidRun Retreat(Guid visit,int elapsed)
    {
        var field=Advance(elapsed);
        if(visit==Guid.Empty||field.LostAt!=0||!field.Forces.Any(w=>w.Visit==visit))return field;
        // 撤退与超时都只推进原来那一波一次。其余小队、其他线路的计时不变。
        var due=field.Forces.Select(w=>w.Visit==visit?w with {End=elapsed}:w).ToArray();
        return (field with {Forces=due}).Advance(elapsed);
    }

    // All deadlines are elapsed seconds on the same raid clock, independent of
    // heartbeat cadence. An event at the exact deadline precedes a new clear.
    public LocalClassicRaidRun Advance(int elapsed)
    {
        if(Prey&&!Single&&!Finished&&Phase==1&&Towers is {} towers&&elapsed>=0&&elapsed<Limit)
        {
            var next=towers.Advance(elapsed);
            return ReferenceEquals(towers,next)?this:this with {Towers=next};
        }
        if(Prey||Single||LostAt!=0||Finished||BossOpen)return this;
        var state=this;
        while(true)
        {
            int due=state.Forces.Select(f=>f.End).Concat(state.Restores.Concat(state.Reinforce).Where(t=>t>0))
                .DefaultIfEmpty(int.MaxValue).Min();
            // FreshRoot CosmoFiendWarRun.CheckBase。最后一格离基地还剩五秒即触发，
            // 击退敌军不能撤销已经发生的警报。只累计到本次事件，不能预判后续波次。
            int until=Math.Min(elapsed,due);
            if(!state.BaseAlert&&state.Forces.Any(w=>w.Visit==Guid.Empty&&w.Area is 6 or 7 or 8&&w.End-5<=until))
                state=state with {BaseAlert=true};
            if(due>elapsed||due>=Limit)return state;
            var units=state.Forces.ToList();
            var restores=state.Restores.ToArray();
            var spawns=state.Reinforce.ToArray();
            var done=state.Cleared.ToHashSet();
            foreach(var unit in state.Forces.Where(f=>f.End==due))
            {
                int area=Destination(unit.Area);
                if(area<=5)return state with {LostAt=due};
                units.Remove(unit);
                if(units.Any(w=>w.Area==area))
                {
                    units.Add(unit with {End=due+5,Visit=Guid.Empty,BattleSeconds=0});
                    continue;
                }
                units.Add(unit with {Area=area,End=due+Travel(area),Visit=Guid.Empty,BattleSeconds=0});
                done.Remove(FiendMap(area));
            }
            for(int lane=0;lane<3;lane++)
            {
                bool restored=restores[lane]==due;
                if(!restored&&spawns[lane]!=due)continue;
                if(restored)
                {
                    restores[lane]=0;
                    done.Remove(FiendMap(27+lane));
                }
                int area=restored||done.Contains(FiendMap(19+lane*2))?24+lane:14+lane*2;
                if(units.Any(w=>w.Area==area)){spawns[lane]=due+5;continue;}
                int serial=200+due*3+lane;
                units.Add(new(area,due+Travel(area),serial,EnemyKind(WaveSeed,serial)));
                done.Remove(FiendMap(area));
                spawns[lane]=due+300;
            }
            state=state with {Forces=units.ToArray(),Cleared=done.ToArray(),Restores=restores,Reinforce=spawns};
        }
    }
    public byte Phase=>Prey&&Sanctuaries.All(Cleared.Contains)?(byte)2:(byte)1;
    public bool Finished=>Prey?Cleared.Contains(Single?291100397u:5003u)
        :Single?Cleared.Contains(5356u):Cleared.Contains(291100339u)&&Cleared.Contains(291100364u);

    public static bool IsMap(uint id)=>id is >=291100339 and <=291100364 or >=5350 and <=5358
        or >=4988 and <=4999 or >=5001 and <=5003 or 291100382 or >=291100384 and <=291100397;

    // fiendwar_kr/fiendwar.etc AREA INFO. The two boss areas are reversed in dungeon order.
    public static uint FiendMap(int area)=>area switch
    {
        >=6 and <=30=>(uint)(291100334+area),31=>291100339,
        >=35 and <=39=>(uint)(5315+area),40=>5357,41=>5355,42=>5358,43=>5356,
        _=>0
    };

    public static int FiendArea(uint id)=>id switch
    {
        >=291100340 and <=291100364=>(int)id-291100334,291100339=>31,
        >=5350 and <=5354=>(int)id-5315,5357=>40,5355=>41,5358=>42,5356=>43,
        _=>0
    };

    private static readonly int[][] Lanes=
    [
        [],[],[3,4,5],[2,6],[2,7],[2,8],
        [3,10],[4,11],[5,12],[10,14],[6,9,11],[7,10,12,16],[8,11,13],[12,18],
        [9,15,19],[14],[11,21],[18],[13,17,23],[14,20],[19,21,24],[16,20,22,25],
        [21,23,26],[18,22],[20,25,27],[21,24,26,28],[22,25,29],
        [24,30,31],[25,30,31],[26,30,31],[27,28,29],[27,28,29]
    ];
    private static readonly int[] Radar=[33,34,35,36,37,38,39,41,42,43];
    private static readonly int[] Battery=[33,34,35,36,37,40,39,41,42,43];
    private int[] GuideLane=>Branch==0?Radar:Battery;
    private bool Passable(int area)=>area is not (19 or 21 or 23 or 27 or 28 or 29)||Cleared.Contains(FiendMap(area));
    private bool BossOpen=>Passable(27)&&Passable(28)&&Passable(29);

    // 普通路线的空地也有 DGN。只有实际占领该格的敌军、设施和已解锁的罗什触发遭遇。
    public (uint Dungeon,uint? Maze) FiendEncounter(int area,int elapsed)
    {
        uint id=FiendMap(area);
        if(Prey||id==0)return default;
        var field=Advance(elapsed);
        var wave=field.Forces.FirstOrDefault(w=>w.Area==area);
        if(wave!=null&&wave.Visit!=Guid.Empty)return default;
        if(!Single&&wave==null&&area is not (15 or 17 or 19 or 21 or 23 or >=27 and <=31))return default;
        if(!field.Available(elapsed).Contains(id))return default;
        // 移动敌军种类 1..4 对应同一 DGN 内的迷宫 0..3，战斗随机种子独立。
        return (id,wave==null?null:(uint)(wave.Kind-1));
    }

    public bool CanMove(int from,int to)
    {
        if(Prey)return (from,to) is (2,3) or (3,4 or 5) or (4 or 5,3);
        if(!Single)return from is >=2 and <=31&&Lanes[from].Contains(to)
            &&(to<30||BossOpen)&&Passable(from);
        int a=Array.IndexOf(GuideLane,from),b=Array.IndexOf(GuideLane,to);
        return a>=0&&b>=0&&Math.Abs(a-b)==1&&(a>b||from<35||from==41&&Branch==0||Cleared.Contains(FiendMap(from)));
    }

    private IEnumerable<uint> FiendOpen()
    {
        if(Single)
        {
            foreach(int area in GuideLane)
            {
                if(area<35||area==41&&Branch==0)continue;
                uint id=FiendMap(area);
                if(Cleared.Contains(id))continue;
                yield return id;
                yield break;
            }
            yield break;
        }
        // Empty squares are traversable. A live outpost or command centre blocks
        // traversal but can itself be attacked from any connected adjacent lane.
        var reached=new HashSet<int>{2};
        var queue=new Queue<int>();
        queue.Enqueue(2);
        while(queue.TryDequeue(out int from))
        {
            foreach(int to in Lanes[from])
            {
                if(!CanMove(from,to)||!reached.Add(to))continue;
                uint id=FiendMap(to);
                if(id!=0&&!Cleared.Contains(id))yield return id;
                if(to<30&&Passable(to))queue.Enqueue(to);
            }
        }
    }

    private static readonly uint[] OrdinarySanctuaries=[4995,4996,4997,4998];
    private static readonly uint[] GuideZero=[291100391,291100393],GuideOne=[291100390,291100392];
    private uint[] Sanctuaries=>!Single?OrdinarySanctuaries:Branch==0?GuideZero:GuideOne;
    private static readonly int[] Sky=[317,320,318,320,319,320];
    // One stable first-stage board per route. Unoccupied stops carry a zero symbol.
    private static readonly uint[] Islands=[4995,4988,4991,0,4996,4993,4989,0,4997,4992,0,0,4998,4994,4990,0];
    private static readonly uint[] IslandsZero=[291100391,291100382,291100387,0,0,291100389,291100384,0,291100393,0,0,0,0,0,291100385,0];
    private static readonly uint[] IslandsOne=[291100390,291100382,291100386,0,0,291100388,291100384,0,291100392,0,0,0,0,0,291100385,0];
    private uint[] IslandsForRun=>!Single?AssignedStops??Islands:Branch==0?IslandsZero:IslandsOne;
    public uint StopMap(int stop)=>stop switch
    {
        >=301 and <=316=>IslandsForRun[stop-301],
        317=>Single?291100396u:5002u,318=>Single?291100394u:4999u,
        319=>Single?291100395u:5001u,320=>Single?291100397u:5003u,
        _=>0
    };

    // Server elapsed time is relative to combat start, including the 30s phase-two
    // shield. Projecting the route is side-effect free on heartbeat and reconnect.
    public (int From,int To,int Arrival,int Duration) Flight(int elapsed)
    {
        if(!Prey)return default;
        bool sky=Phase==2;
        int seconds=sky?10:Single?5:15;
        int start=sky?PhaseStarted+30:0;
        int legs=Math.Max(0,elapsed-start)/seconds;
        int Stop(int index)=>sky?Sky[index%Sky.Length]:301+index%16;
        return (legs==0?0:Stop(legs-1),Stop(legs),start+(legs+1)*seconds,seconds);
    }

    public int Health(int elapsed)
    {
        if(!Prey)return 0;
        if(Phase==1)return Math.Max(0,10000-2*elapsed);
        int start=PhaseStarted+30;
        int immune=Math.Max(0,Math.Min(elapsed,ShieldUntil)-Math.Max(start,ShieldStart));
        return Math.Max(0,10000-2*PhaseStarted-17*(Math.Max(0,elapsed-start)-immune));
    }

    private IEnumerable<uint> PreyOpen()
    {
        if(Phase==1)return IslandsForRun.Where(id=>id!=0&&(!Cleared.Contains(id)
            ||!Single&&id is >=4988 and <=4990&&Towers is {Pending:>0}));
        // The single-party route can visit the support maps without a second
        // party staying inside the nest. Guide mode first needs the observatory.
        return Enumerable.Range(317,4).Select(StopMap).Where(id=>!Cleared.Contains(id)
            &&(id!=291100397||Cleared.Contains(291100394u)));
    }

    public IEnumerable<uint> Available(int elapsed)
    {
        if(elapsed<0||elapsed>=Limit||Finished||Prey&&Health(elapsed)==0)return [];
        if(Prey)return Advance(elapsed).PreyOpen();
        var field=Advance(elapsed);
        return field.LostAt==0?field.FiendOpen():[];
    }

    public LocalClassicRaidRun Clear(uint id,Guid runId,int elapsed)
    {
        if(Prey&&Cleared.Contains(id))
        {
            // 最后一队入场后 Pending 已为零，清图依据是本局入场凭据，不能再查下一次入场权限。
            if(Single||Finished||Phase!=1||elapsed<0||elapsed>=Limit||Health(elapsed)==0||id is <4988 or >4990
                ||runId==Guid.Empty||runId==LastRun||Towers is not {} towers||towers.Visit!=runId||towers.Defence!=id)
                throw new InvalidDataException("Missing Prey reinforcement admission");
            return this with {LastRun=runId,Towers=towers.Advance(elapsed) with
                {Visit=Guid.Empty,Defence=0,LastIntercept=runId,Intercepts=towers.Intercepts+1}};
        }
        if(runId==Guid.Empty||runId==LastRun||!Available(elapsed).Contains(id))
            throw new InvalidDataException("Classic raid dungeon is not open for this clear");
        var field=Advance(elapsed);
        if(!Prey&&!Single&&field.Forces.Any(w=>w.Area==FiendArea(id)&&w.Visit!=Guid.Empty&&w.Visit!=runId))
            throw new InvalidDataException("Another party is fighting this Fiend War wave");
        var next=field with {Cleared=[..field.Cleared,id],LastRun=runId};
        // 同秒先派兵，再延后被击破的那座魔塔。另一座塔和已经排队的援军不变。
        if(Prey&&!Single&&field.Towers is {} clock&&id is 4993 or 4994)
            return next with {Towers=id==4993?clock with {West=elapsed+360}:clock with {East=elapsed+360}};
        if(!Prey&&!Single)
        {
            int area=FiendArea(id);
            var restores=field.Restores.ToArray();
            var spawns=field.Reinforce.ToArray();
            if(area is 19 or 21 or 23)
            {
                int lane=(area-19)/2;
                spawns[lane]=restores[lane]==0?elapsed+300:0;
            }
            if(area is >=27 and <=29)
            {
                restores[area-27]=elapsed+720;
                spawns[area-27]=0;
            }
            if(next.BossOpen)return next with {Forces=[],Restores=[0,0,0],Reinforce=[0,0,0]};
            return next with {Forces=field.Forces.Where(w=>w.Area!=area).ToArray(),Restores=restores,Reinforce=spawns};
        }
        if(next.Phase!=Phase)return next with {PhaseStarted=elapsed,ShieldUntil=elapsed+30};
        if(id is 5002 or 291100396)return next with {ShieldStart=elapsed,ShieldUntil=Single?Limit:elapsed+360};
        return next;
    }
}
