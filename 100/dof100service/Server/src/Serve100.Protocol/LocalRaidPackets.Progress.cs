using System.Collections.Immutable;

namespace Serve100.Protocol;

/// <summary>一次奥兹玛攻坚的两阶段进度。AuxiliaryReset 为上一次通关启示之塔时的累计开战秒数。</summary>
public sealed record LocalOzmaProgress(byte Phase,IReadOnlySet<uint> Cleared,int AuxiliaryReset=0,uint Sanity=100,bool Alternate=false,uint SanityLimit=100)
{
    public static LocalOzmaProgress Initial {get;}=new(0,ImmutableHashSet<uint>.Empty);
    public ImmutableArray<uint> ThroneDamage {get;init;}=[0,0,0];
    public int InitialHp {get;init;}=10000;
    public int PatternHp=>Math.Max(1,InitialHp-(int)(ThroneDamage[0]+ThroneDamage[1]+ThroneDamage[2]));
    public int GardenOpens {get;init;}
    public int GardenUntil {get;init;}
    public bool Started {get;init;}
    public int Parties {get;init;}
    public byte Rooms {get;init;}
    public byte Timer {get;init;}
    public int Due {get;init;}
    public int Pattern {get;init;}
    public int Result {get;init;}
    public int Remaining {get;init;}
    public byte Emblems {get;init;}
    public byte EmblemSquad {get;init;}
    public bool Deathless=>!Cleared.Contains(100000608)&&PatternHp<=5000;
}

public static partial class LocalRaidPackets
{
    public static IEnumerable<(ushort Opcode,byte[] Body)> NormalOzmaNotices(LocalRaidClock clock,LocalRaidMember leader,
        LocalOzmaProgress progress,IReadOnlySet<uint> open,bool opening=false,bool entered=false,bool status=false,bool changed=false)
    {
        bool second=progress.Phase==1;
        bool finished=progress.Cleared.Any(id=>id is >=100000610 and <=100000612);
        int remaining=Math.Max(0,(second?1200:1800)-clock.ElapsedSeconds);
        uint current=clock.CurrentDungeon;
        ushort actor=Actor(leader.Actor);
        var notices=new List<(ushort Opcode,byte[] Body)>();
        if(entered)
            notices.Add((571,new PacketWriter(9).U8(1).U32(current).U8(1).U8(1).U16(actor).Bytes()));
        if(!second)
        {
            int next=Math.Min(1800,progress.AuxiliaryReset+TimerSeconds);
            notices.Add((583,new PacketWriter(13).U8(open.Contains(100000607)?(byte)2:(byte)1).U32(100000607)
                .U32(clock.StartedAt+(uint)next).I32(Math.Max(0,next-clock.ElapsedSeconds)).Bytes()));
        }
        else if(!finished)
        {
            if(progress.GardenOpens>clock.ElapsedSeconds)
                notices.Add((583,OzmaTimer(clock,1,100000609,progress.GardenOpens)));
            if(progress.GardenUntil>clock.ElapsedSeconds)
                notices.Add((583,OzmaTimer(clock,3,100000609,progress.GardenUntil)));
            if(progress.Timer!=0&&progress.Due>clock.ElapsedSeconds)
                notices.Add((583,OzmaTimer(clock,progress.Timer,100000610,progress.Due)));
        }
        if((opening||changed||status)&&!finished)
            notices.Add((570,OzmaSymbols(progress.Phase,progress.Cleared.Contains(100000596),second,normal:progress)));
        int first=second?100000608:100000592,count=second?5:16;
        var board=new PacketWriter(6+5*count).U8(progress.Phase).U8((byte)count);
        for(uint id=(uint)first;id<first+count;id++)
        {
            byte state=open.Contains(id)?BoardOpen:id==100000609&&progress.GardenOpens>clock.ElapsedSeconds
                ?BoardClosed:progress.Cleared.Contains(id)?BoardCleared:BoardHidden;
            board.U32(id).U8(state);
        }
        notices.Add((572,board.U32(current).Bytes()));
        if(finished)return notices;
        notices.Add((584,new PacketWriter(5).U8(0).I32(remaining).Bytes()));
        if(opening||changed&&second)
        {
            var state=RunningState();
            state[1]=progress.Phase;
            notices.Add((StateOpcode,state));
        }
        notices.Add((SanityOpcode,GuideSanity(actor,progress.Sanity,progress.SanityLimit)));
        if(opening)
            notices.Add((1615,new PacketWriter().U16(1).U32(11).U16(1).Block(EncodeText(leader.Name,MaximumNameBytes)).U32(0).Bytes()));
        if(opening||status)notices.Add((1330,GuideStatus(actor)));
        return notices;
    }

    public static byte[] OzmaTimer(LocalRaidClock clock,byte timer,uint map,int due)=>
        new PacketWriter(13).U8(timer).U32(map).U32(due==0?0:clock.StartedAt+(uint)due)
            .I32(Math.Max(0,due-clock.ElapsedSeconds)).Bytes();
    private const uint GuideTerror=400001552,AlternateEntrance=400001553,GuideThrone=400001555;
    private const byte BoardOpen=0,BoardClosed=1,BoardHidden=2,BoardCleared=3;

    // 3060 040047 conn8 的开场和 300 秒解锁确定 N570/572/583/584 的布局。
    // 0325/0424 的 TYPE 0 和原 TYPE 1 只开放各自一条首图路线；通关后按 ozma.etc 汇合。
    public static IEnumerable<(ushort Opcode,byte[] Body)> OzmaNotices(LocalRaidClock clock,LocalRaidMember leader,
        LocalOzmaProgress progress,bool opening=false,bool includeParticipants=false,bool includeStatus=false,bool changed=false,
        ushort? failureDeaths=null,bool resuming=false)
    {
        int elapsed=clock.ElapsedSeconds,reset=progress.AuxiliaryReset;
        uint entrance=progress.Alternate?AlternateEntrance:GuideEntrance;
        bool fork=progress.Cleared.Contains(entrance),terror=progress.Cleared.Contains(GuideTerror);
        bool finished=progress.Cleared.Contains(GuideThrone);
        if(clock.StartedAt==0||clock.StartedAt>int.MaxValue-GuideSeconds||elapsed is <0 or >GuideSeconds
            ||progress.Phase>1||progress.Cleared.Any(id=>id!=entrance&&id is not (GuideTerror or TimedDungeon or GuideThrone))
            ||terror&&!fork||progress.Phase==1&&!terror||finished&&progress.Phase!=1
            ||reset<0||reset>elapsed||reset is >0 and <TimerSeconds
            ||opening&&(clock.CurrentDungeon!=0||progress.Phase!=0||progress.Cleared.Count!=0||reset!=0)
            ||includeParticipants&&clock.CurrentDungeon==0
            ||failureDeaths!=null&&(elapsed!=GuideSeconds||finished||clock.CurrentDungeon!=0||opening||changed||includeStatus))
            throw new ProtocolException("Invalid Ozma guide clock or progress");
        ushort actor=Actor(leader.Actor);
        int cycle=elapsed-reset;
        byte tower=cycle>=TimerSeconds?BoardOpen:reset==0?BoardHidden:BoardClosed;
        var board=OzmaBoard(clock.CurrentDungeon,progress.Phase,fork,terror,tower,finished,entrance);
        var notices=new List<(ushort Opcode,byte[] Body)>(8);
        if(includeParticipants)
            notices.Add((571,new PacketWriter(9).U8(1).U32(clock.CurrentDungeon).U8(1).U8(1).U16(actor).Bytes()));
        if(failureDeaths is {} deaths)
            notices.Add((MovieOpcode,GuideFailureMovie(progress.Phase,deaths)));
        // CH78 未通关时第五轮倒计时为类型 1。之后停发 N583，N572 仍显示塔已开放。
        else if(!terror&&cycle<5*TimerSeconds)
        {
            int next=Math.Min(GuideSeconds,reset+(cycle/TimerSeconds+1)*TimerSeconds);
            notices.Add((583,new PacketWriter(13).U8(tower==BoardOpen&&cycle<4*TimerSeconds?(byte)2:(byte)1).U32(TimedDungeon)
                .U32(clock.StartedAt+(uint)next).I32(next-elapsed).Bytes()));
        }
        // 王座已通关时只更新地图，不能重置首领血量或重新宣告运行中。
        if((opening||changed||resuming)&&!finished)notices.Add((570,OzmaSymbols(progress.Phase,fork,terror,alternate:progress.Alternate)));
        notices.Add((572,board));
        if(finished)return notices;
        // N584 的 0 是战斗计时，单人模式两阶段共用 SINGLE RAID TIME OVER。
        notices.Add((584,new PacketWriter(5).U8(0).I32(GuideSeconds-elapsed).Bytes()));
        if(failureDeaths!=null)notices.Add((StateOpcode,GuideFailureState(progress.Phase)));
        else if(opening||resuming||changed&&progress.Phase==1)
        {
            var state=RunningState();
            state[1]=progress.Phase;
            notices.Add((StateOpcode,state));
        }
        notices.Add((SanityOpcode,GuideSanity(actor,progress.Sanity,progress.SanityLimit)));
        if(opening)notices.Add((1615,CurrentGuideBinding(false,leader.Name)));
        if(opening||includeStatus)notices.Add((1330,GuideStatus()));
        return notices;
    }

    private static byte[] OzmaBoard(uint current,byte phase,bool fork,bool terror,byte tower,bool finished,uint entrance)
    {
        // 奥兹玛统一按编号排序。仅从已完成地下城推导明确的地图联动，不替未上报的支线首领记击杀。
        ReadOnlySpan<uint> first=[
            100000593,100000594,100000595,100000596,100000598,100000599,100000600,100000601,
            100000603,100000604,100000605,100000606,GuideEntrance,GuideTerror,AlternateEntrance,TimedDungeon];
        ReadOnlySpan<uint> second=[100000608,100000609,100000611,100000612,GuideThrone];
        var dungeons=phase==0?first:second;
        var board=new PacketWriter(6+5*dungeons.Length).U8(phase).U8((byte)dungeons.Length);
        bool valid=current==0;
        foreach(uint dungeon in dungeons)
        {
            byte state=dungeon switch
            {
                100000593 or 100000594 or 100000595 when entrance==GuideEntrance=>BoardOpen,
                100000604 or 100000605 or 100000606 when entrance==AlternateEntrance=>BoardOpen,
                100000596 when entrance==GuideEntrance&&fork=>BoardCleared,
                100000603 when entrance==AlternateEntrance&&fork=>BoardCleared,
                GuideEntrance or AlternateEntrance when dungeon==entrance=>fork?BoardCleared:BoardOpen,
                100000598 or 100000599 or 100000600=>fork?BoardOpen:BoardHidden,
                100000601=>terror?BoardCleared:BoardHidden,
                GuideTerror=>terror?BoardCleared:fork?BoardOpen:BoardHidden,
                TimedDungeon=>tower,
                GuideThrone=>finished?BoardCleared:BoardOpen,
                _=>BoardHidden
            };
            if(dungeon==current&&state==BoardOpen&&dungeon is GuideEntrance or AlternateEntrance or GuideTerror or TimedDungeon or GuideThrone)
                valid=true;
            board.U32(dungeon).U8(state);
        }
        if(!valid)throw new ProtocolException("Current dungeon is not open on the Ozma guide board");
        return board.U32(current).Bytes();
    }

    public static (uint Symbol,uint Damage) ReadRaidDamage(ReadOnlySpan<byte> body)
    {
        if(body.Length==9&&body[8]==0)
        {
            var reader=new PacketReader(body);
            uint key=reader.U32(),value=reader.U32();
            if(key is >=234 and <=236&&value<=10000)return (key,value);
            if(key is >=250 and <=252 or 257&&value==1)return (key,value);
        }
        return ReadSirocoDamage(body);
    }

    public static byte[] OzmaThroneSymbols(LocalOzmaProgress p)
        =>new PacketWriter(49).U8(6).U32(234).U32(p.ThroneDamage[0]).U32(235).U32(p.ThroneDamage[1])
            .U32(236).U32(p.ThroneDamage[2]).U32(240).U32(p.Cleared.Contains(100000608)?1u:0u)
            .U32(242).U32(p.Deathless?1u:0u).U32(302).I32(p.PatternHp).Bytes();

    private static byte[] OzmaSymbols(byte phase,bool fork,bool terror,bool alternate=false,LocalOzmaProgress? normal=null)
    {
        // 本版 ozma.etc.symbol 的 100 个符号。107、129 是开场初始化和路线类型。
        var normalCleared=normal?.Cleared;
        bool hard1=normalCleared?.Contains(100000595)==true;
        bool hard2=normalCleared?.Contains(100000600)==true;
        bool hard3=normalCleared?.Contains(100000606)==true;
        bool khazanLocked=phase==0&&normalCleared?.Contains(100000598)==false;
        // N570 只公布全团上限，刻印加成随个人 N2066 下发。
        bool sanityBuff=normalCleared?.Contains(100000593)==true;
        ReadOnlySpan<(int First,int Last)> ranges=[
            (51,71),(102,107),(121,126),(129,129),(140,140),(201,223),(227,242),(245,264),(300,305)];
        var symbols=new PacketWriter(801).U8(100);
        foreach(var (first,last) in ranges)
            for(int id=first;id<=last;id++)
                symbols.I32(id).I32(id switch
                {
                    107=>1,
                    129 when normal==null&&!alternate=>1,
                    201 when normal!=null=>(hard1?1:0)+(hard2?1:0)+(hard3?1:0),
                    207 or 215 when khazanLocked=>1,
                    208 when normal!=null&&phase==0=>100,
                    211 or 221 when hard1=>1,
                    212 or 222 when hard2=>1,
                    213 or 223 when hard3=>1,
                    214 when sanityBuff=>1,
                    216 when normal!=null&&phase==1=>normal.Pattern==0?1:0,
                    227 when normal?.Timer==11=>1,
                    228 when normal is {GardenUntil:>0}=>1,
                    229 when normal!=null=>normal.Parties,
                    230 when normal?.Started==true=>1,
                    >=231 and <=233 when normal!=null=>(normal.Rooms>>(id-231))&1,
                    >=234 and <=236 when normal!=null&&phase==1=>(int)normal.ThroneDamage[id-234],
                    237 or 303 when normal!=null&&phase==1=>normal.InitialHp,
                    240 when normalCleared?.Contains(100000608)==true=>1,
                    242 when normal?.Deathless==true=>1,
                    >=246 and <=248 or 255 when normal?.Pattern==id=>1,
                    249 when normal?.Pattern==249=>normal.EmblemSquad,
                    >=250 and <=252 when normal!=null=>(normal.Emblems>>(id-250))&1,
                    253 or 254 or 258 or 259 when normal?.Result==id=>1,
                    256 when normal?.Timer==26=>normal.Remaining,
                    300 when normal!=null=>normal.Pattern,
                    301 when normal?.Timer==25=>normal.Remaining,
                    302 when normal!=null&&phase==1=>normal.PatternHp,
                    304 when normal is {Timer:>21}=>normal.Timer,
                    305 when normal!=null=>sanityBuff?130:100,
                    51 when fork&&!alternate=>1, // 100000596 DGN HP
                    53 when fork&&alternate=>1, // 100000603 DGN HP
                    105 when terror=>1, // 1PHASE SUCCESS
                    106 or 239 when phase==1=>1, // 2PHASE INIT / OZMA 1PHASE
                    237 or 302 or 303 when phase==1=>10000, // OZMA HP / PATTERN HP / PATTERN MAX HP
                    _=>0
                });
        return symbols.Bytes();
    }
}
