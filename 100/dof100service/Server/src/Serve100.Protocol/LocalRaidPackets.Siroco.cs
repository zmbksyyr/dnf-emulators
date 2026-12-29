namespace Serve100.Protocol;

public static partial class LocalRaidPackets
{
    public const ushort SirocoDamageOpcode=654;

    // C654 的末字节为运算符，0 是赋值。只接受三棺的累计伤害，不接受客户端改写血量或通关标志。
    public static (uint Symbol,uint Damage) ReadSirocoDamage(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (9 or 12 or 16)||body[8..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid Siroco damage assignment");
        var reader=new PacketReader(body);
        uint symbol=reader.U32(),damage=reader.U32();
        if(SirocoGuardian(symbol)&&damage==1)return (symbol,damage);
        ValidateSirocoDamage(symbol,damage);
        return (symbol,damage);
    }

    // 第一层四扇门（231～234）的守门 Boss 倒下时客户端发 C654(203～206, 1)。
    // 成品服立即回 N570：另外三个守门符号升序在前、本门符号在后，全部置 1，客户端据此让守门 Boss 死亡并出 N115。
    // 门的通关仍由 C117/C46 记账，结算后整表 N570 按真实通关状态覆盖。
    public static bool SirocoGuardian(uint symbol)=>symbol is >=203 and <=206;
    public static byte[] SirocoGateTimer(uint now,uint remaining)=>
        new PacketWriter(13).U8(7).U32(99999).U32(now+remaining).U32(remaining).Bytes();
    public static byte[] SirocoGuardianDefeated(uint symbol)
    {
        if(!SirocoGuardian(symbol))throw new ProtocolException("Invalid Siroco guardian symbol");
        var w=new PacketWriter(1+4*8).U8(4);
        for(uint id=203;id<=206;id++)if(id!=symbol)w.U32(id).U32(1);
        return w.U32(symbol).U32(1).Bytes();
    }

    public static byte[] SirocoDamage(uint symbol,uint damage)
    {
        ValidateSirocoDamage(symbol,damage);
        return new PacketWriter(9).U8(1).U32(symbol).U32(damage).Bytes();
    }

    private static void ValidateSirocoDamage(uint symbol,uint damage)
    {
        if(symbol is <227 or >229||damage is 0 or >10000)
            throw new ProtocolException("Invalid Siroco damage symbol or value");
    }

    // 本版 siroco.etc 普通、引导各有两阶段，每阶段独立计时 40 分钟。
    // 3060 的引导首图记录在 C16 后为 N571、N572、N584、N1330，C37 后不重复添加成员。
    public static IEnumerable<(ushort Opcode,byte[] Body)> SirocoNotices(LocalRaidClock clock,LocalRaidMember leader,
        byte phase,IReadOnlySet<uint> cleared,IReadOnlySet<uint> open,bool single,bool finished,
        bool opening=false,bool entered=false,bool status=false,bool changed=false,bool hard=false,IReadOnlyList<int>? gateRanks=null)
    {
        const int duration=2400;
        uint origin=(single,phase) switch
        {
            (false,0)=>100000231,(false,1)=>100000261,
            (true,0)=>100000387,(true,1)=>100000403,
            _=>throw new ProtocolException("Invalid Siroco phase")
        };
        // 困难沿用普通的分层，第一阶段在末尾多一张 374。
        uint first=!hard?origin:phase==0?100000343u:100000359u;
        var ids=Enumerable.Range((int)first,phase==0?16:14).Select(id=>(uint)id).ToList();
        if(hard&&phase==0)ids.Add(100000374);
        uint current=clock.CurrentDungeon;
        if(clock.ElapsedSeconds<0||opening&&(phase!=0||current!=0||finished)||entered&&current==0
            ||finished&&(phase!=1||current!=0)||current!=0&&!open.Contains(current)
            ||hard&&single||open.Any(id=>!ids.Contains(id)))
            throw new ProtocolException("Invalid Siroco board");

        ushort actor=Actor(leader.Actor);
        // 每层四个节点，最后一层为六个。已通过的楼层按脚本隐藏，不重复显示为可选地图。
        int group=open.Count==0?0:(int)((open.Max(SirocoNormalMap)-origin)/4);
        int floor=finished?6:phase==0?group:4+Math.Min(group,2);
        bool alternate=single&&(open.Any(SecondRoute)||cleared.Any(SecondRoute));
        var board=new PacketWriter(6+5*ids.Count).U8(phase).U8((byte)ids.Count);
        foreach(uint id in ids)
        {
            byte state=open.Contains(id)?BoardOpen:SirocoState(id,floor,alternate,finished,cleared);
            board.U32(id).U8(state);
        }
        var notices=new List<(ushort Opcode,byte[] Body)>(5);
        if(entered)
            notices.Add((571,new PacketWriter(9).U8(1).U32(current).U8(1).U8(1).U16(actor).Bytes()));
        if(opening||changed)
            notices.Add((570,SirocoSymbols(floor,single,alternate,finished,cleared,hard,gateRanks)));
        notices.Add((572,board.U32(current).Bytes()));
        if(finished)return notices;
        notices.Add((584,new PacketWriter(5).U8(0).I32(Math.Max(0,duration-clock.ElapsedSeconds)).Bytes()));
        if(opening||changed&&phase==1)
        {
            var state=RunningState();
            state[1]=phase;
            notices.Add((StateOpcode,state));
        }
        if(opening&&single)notices.Add((1615,CurrentGuideBinding(true,leader.Name)));
        if(opening||status)notices.Add((1330,GuideStatus(actor)));
        return notices;

        static bool SecondRoute(uint id)=>id is 100000396 or 100000398 or 100000400 or 100000402;
    }

    /// <summary>困难地图对应的普通地图。困难第三层的必打图和支援图与普通的编号次序相反。</summary>
    public static uint SirocoNormalMap(uint id)=>id switch
    {
        100000374=>100000245,
        100000351 or 100000352=>id-110,
        100000353 or 100000354=>id-114,
        >=100000343 and <=100000358=>id-112,
        >=100000359 and <=100000372=>id-98,
        _=>id
    };

    // 脚本跳过的节点仅投影为 clear，不能写入玩家的通关集合或计入奖励次数。
    private static byte SirocoState(uint id,int floor,bool alternate,bool finished,IReadOnlySet<uint> cleared)
    {
        switch(SirocoNormalMap(id))
        {
            case >=100000388 and <=100000390 when floor==0:
            case >=100000404 and <=100000406:
            case 100000408 or 100000410 when floor==5:
                return BoardCleared;
            case >=100000231 and <=100000234 or >=100000387 and <=100000390 when floor>0:
            case >=100000235 and <=100000238 or >=100000391 and <=100000394 when floor>1:
            case 100000239 or 100000240 or 100000397 or 100000398 when floor>2:
            case >=100000261 and <=100000264 or 100000403 when floor>4:
            case >=100000265 and <=100000268 or >=100000407 and <=100000410 when floor>5:
                return BoardHidden;
            case 100000395 or 100000397 when floor>=2&&alternate:
            case 100000396 or 100000398 when floor>=2&&!alternate:
            case 100000399 or 100000401 when floor==3&&alternate:
            case 100000400 or 100000402 when floor==3&&!alternate:
                return BoardCleared;
            case 100000243 or 100000244 when floor==3:
                return cleared.Contains(id+2)?BoardCleared:BoardClosed;
            case 100000269 or 100000270 or 100000271 when floor==6:
                return finished?BoardCleared:BoardClosed;
            case 100000274 when floor==6:
            case 100000411 or 100000412 or 100000413 or 100000416 when floor==6:
                return cleared.Contains(id)?BoardCleared:BoardClosed;
        }
        return cleared.Contains(id)?BoardCleared:BoardHidden;
    }

    private static byte[] SirocoSymbols(int floor,bool single,bool alternate,bool finished,IReadOnlySet<uint> cleared,bool hard,
        IReadOnlyList<int>? gateRanks)
    {
        bool Done(uint normal)=>cleared.Any(id=>SirocoNormalMap(id)==normal);
        // siroco.etc.symbol 共 89 项，普通与引导共享索引。只有第二阶段存在希洛克的共享血量。
        ReadOnlySpan<(int First,int Last)> ranges=[(50,82),(102,107),(129,129),(140,140),(160,160),(201,245),(250,251)];
        // 单人推进只需一次压制。普通三棺按 1/2/0 起始，压制后轮转到 0/1/2，第一棺匹配本体。
        bool matched=Done(single?100000414u:100000272u);
        var symbols=new PacketWriter(1+89*8).U8(89);
        foreach(var (first,last) in ranges)
            for(int id=first;id<=last;id++)
                symbols.I32(id).I32(id switch
                {
                    107=>1,
                    105 or 106 when floor>=4=>1,
                    129 when alternate=>1,
                    201=>floor,
                    203 when Done(single?100000387u:100000231u)=>1,
                    >=204 and <=206 when single||Done((uint)(100000231+id-203))=>1,
                    217 when floor==3&&(Done(100000399)||Done(100000243))=>1,
                    218 when floor==3&&(Done(100000400)||Done(hard?100000243u:100000244u))=>1,
                    219 when floor==5&&(Done(100000407)||Done(100000265))=>1,
                    220 when floor==5&&Done(100000266)=>1,
                    >=221 and <=223 when floor==6=>(id-221+(matched?0:1))%3,
                    226 when floor>=4&&!finished=>10000,
                    230 when matched=>1,
                    231 when !single&&finished=>1,
                    >=232 and <=235 when !single&&floor==0&&gateRanks is {Count:4}=>gateRanks[id-232],
                    240 when single&&floor==6=>1,
                    _=>0
                });
        return symbols.Bytes();
    }
}
