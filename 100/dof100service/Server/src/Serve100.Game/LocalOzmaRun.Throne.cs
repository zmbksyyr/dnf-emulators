using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// 时间均相对二阶段开始。Squads 和 Rooms 分别按小队号和王座编号占位。
public sealed record LocalOzmaThrone
{
    public bool Started {get;init;}
    public bool Support {get;init;}
    public uint InitialHp {get;init;}=10000;
    public byte Squads {get;init;}
    public byte Rooms {get;init;}
    public byte Timer {get;init;}
    public int Due {get;init;}
    public int Result {get;init;}
    public int Remaining {get;init;}
    public byte Emblems {get;init;}
    public byte EmblemSquad {get;init;}
    // 仅供本轮多人反击使用，进程时间戳不随团本存档。
    [JsonIgnore] public ImmutableDictionary<ushort,long> CounterTimes {get;init;}=ImmutableDictionary<ushort,long>.Empty;
    public int Pattern=>Timer switch {22=>246,23=>247,24=>248,25=>249,26=>255,_=>0};
}

public sealed partial record LocalOzmaRun
{
    public const int GardenCooldown=120,GardenDuration=300;
    public int GardenAt {get;init;}=-1;
    public bool GardenBuff {get;init;}
    public LocalOzmaThrone Battle {get;init;}=new();

    // 选图和前置房不能开庭院。从领主房进入内心世界时仍占用原王座。
    public static bool OccupiesThrone(LocalDungeonState? run)=>
        run is {Gate:LocalOzmaGuide.Gate,DungeonCleared:false,Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready,
            Definition:{} map,Room:{} room}&&IsThrone(map.Id)
            &&(map.IsBossRoom(room)||run.OzmaEgoOrigin==(map.BossX,map.BossY));

    internal LocalOzmaRun ClearSupport(uint id,int elapsed)=>id switch
    {
        100000609=>this with {GardenAt=elapsed,GardenBuff=true},
        100000608 when Battle.Squads!=0&&Battle.Pattern==0=>EndPattern(0,elapsed+60),
        _=>this
    };

    // ozma.etc 组 2。内心图仍占用王座，最后一队撤出才结转本轮伤害并开启 11 号计时。
    public LocalOzmaRun AdvanceThrone(int elapsed,byte squads,byte rooms,bool solo)
    {
        if(!Normal||Phase!=1||Finished||elapsed<0||elapsed>=Limit)return this;
        if(GardenBuff&&elapsed-GardenAt>=GardenDuration)
            return (this with {GardenBuff=false}).AdvanceThrone(elapsed,squads,rooms,solo);
        var b=Battle;
        if(b.Squads!=0&&squads==0)
        {
            var saved=new LocalOzmaThrone {Started=true,Support=b.Support,InitialHp=PatternHp};
            if(saved.InitialHp<10000)saved=saved with {Timer=11,Due=elapsed+5};
            return this with {ThroneDamage=[0,0,0],Battle=saved};
        }
        if(b.Timer==11&&elapsed>=b.Due)
        {
            int steps=1+(elapsed-b.Due)/5;
            uint hp=Math.Min(10000,b.InitialHp+(uint)steps*100);
            b=b with {InitialHp=hp,Timer=hp==10000?(byte)0:(byte)11,Due=hp==10000?0:b.Due+5*steps};
        }
        if(squads==0)return b==Battle?this:this with {Battle=b};
        if(b.Squads==0)b=b with {Started=true,Timer=21,Due=elapsed+60};
        if(b.Squads!=squads||b.Rooms!=rooms)b=b with {Squads=squads,Rooms=rooms};
        var current=b==Battle?this:this with {Battle=b};
        if(elapsed<b.Due)return current;
        bool second=Cleared.Contains(100000608);
        if(b.Timer!=21)return current.EndPattern(b.Timer switch {25=>254,26=>259,_=>0},elapsed+(second?90:60));
        (byte timer,int duration) next=(second,current.PatternHp) switch
        {
            (false,>8000)=>(22,40),
            (false,>4000)=>(23,34),
            // 6000 正好落在两段重叠处。典藏 1.7 单人取 248，台湾多人取 249。
            (true,>6000)=>(25,35),
            (true,6000) when !solo=>(25,35),
            (true,>4000)=>(24,45),
            (true,>2000)=>(25,35),
            (true,>500)=>(26,30),
            _=>default
        };
        if(next.timer==0)return current;
        // 2p_emblem_start.act 以 249 == raidPartyIndex() 决定是否开始。
        // 只在机制开启时抽取一支实际在场的小队，后续脉冲和各人战况板使用同一份结果。
        byte emblemSquad=0;
        if(next.timer==25)
        {
            var eligible=Enumerable.Range(1,3).Where(s=>(squads&(1<<(s-1)))!=0).ToArray();
            if(eligible.Length==0)return current;
            emblemSquad=(byte)eligible[Random.Shared.Next(eligible.Length)];
        }
        // 典藏 1.7 单人反击 5 次。普通团按本版 HARDMODE CLEAR COUNT 取 30/35/40/45。
        int count=next.timer switch
        {
            25=>1,
            26=>solo?5:30+5*Cleared.Count(id=>id is 100000595 or 100000600 or 100000606),
            _=>0
        };
        return current with {Battle=b with {Timer=next.timer,Due=elapsed+next.duration,Result=0,
            EmblemSquad=emblemSquad,Emblems=0,Remaining=count}};
    }

    private LocalOzmaRun EndPattern(int result,int due)=>this with
    {
        Battle=Battle with {Timer=21,Due=due,Result=result,Remaining=0,EmblemSquad=0,CounterTimes=Battle.CounterTimes.Clear(),
            Emblems=result is 253 or 254?Battle.Emblems:(byte)0}
    };

    private LocalOzmaRun? ReportPattern(int squad,uint symbol,uint value,int elapsed,ushort actor,long? counterMs)
    {
        byte bit=(byte)(1<<(squad-1));
        var b=Battle;
        if(value!=1||elapsed>=b.Due||b.Remaining<=0||(b.Squads&bit)==0)return null;
        if(b.Timer==25&&symbol==249+squad&&b.EmblemSquad==squad&&(b.Emblems&bit)==0)
            b=b with {Emblems=(byte)(b.Emblems|bit)};
        else if(b.Timer!=26||symbol!=257)return null;
        else if(counterMs is {} now)
        {
            if(b.CounterTimes.TryGetValue(actor,out long last)&&now-last<300)return null;
            b=b with {CounterTimes=b.CounterTimes.SetItem(actor,now)};
        }
        var next=this with {Battle=b with {Remaining=b.Remaining-1}};
        return b.Remaining==1?next.EndPattern(b.Timer==25?253:258,elapsed+90):next;
    }
}
