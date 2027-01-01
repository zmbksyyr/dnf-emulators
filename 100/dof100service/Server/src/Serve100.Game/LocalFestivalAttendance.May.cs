using System.Collections.Immutable;
using System.Numerics;

namespace Serve100.Game;

// GameServer.PandaMatch。时间由连接采集，客户端不能提交耗时或分数。
public sealed record LocalPandaMove(int Action,long Elapsed,int FaceA=0,int PosA=0,int FaceB=0,int PosB=0);
public sealed record LocalPandaRound(Guid Owner,ushort Actor,Guid Id,ImmutableArray<int> Faces,
    ImmutableArray<int> Abilities,int Seen=0,int Extra=0);
public sealed record LocalPandaBook(int Day=0,int Proper=0,bool Spent=false,bool Reset=false,int Score=0,LocalPandaRound? Round=null)
{
    public bool Valid=>Day>=0&&Proper is >=0 and <=5&&Score is >=0 and <=6
        &&(Round is null||Spent&&Round.Faces.Length==12&&Round.Abilities.Length==12
            &&Round.Seen is >=0 and <=4095&&BitOperations.PopCount((uint)Round.Seen)==Score*2);
}

public static partial class LocalFestivalAttendanceRules
{
    // DanjinAndFlower.Pvf.cs:21–22。八格一组，重复四组。
    private static readonly (uint Item,uint Count)[] Flowers=[(490025771,1),(490025774,1),(490025778,2),(490025779,2),
        (490025780,1),(490025781,1),(490025785,1),(490025786,1)];
    private static readonly uint[] Bouquets=[490025787,490025788,490025791,490025792];
    // Activities03/GameServer.MayShops.cs。两种币均存账号材料栏，价格与账号限购由 STK 读取。
    public static readonly ImmutableArray<uint> PandaOffers=[490026240,490026249,490026233,490026239,490026253,490026250,490026251,490026252];
    public static IEnumerable<uint> MayTemplates=>Flowers.Select(r=>r.Item).Concat(Bouquets).Concat([490022924u,490026238u]).Concat(PandaOffers);
    public static bool BouquetAvailable(LocalFestivalAttendanceState state,int index)=>
        (uint)index<4&&state.FlowerCount>=(index+1)*8&&(state.BouquetMask&(1<<index))==0;
    public static LocalFestivalAttendanceState Recommended(LocalFestivalAttendanceState state,int count,DateTimeOffset now)
    {
        long at=now.ToUnixTimeSeconds();
        if(LocalFestivalCalendar.Active(2208,at))state=state.Clear(count);
        if(LocalFestivalCalendar.Active(2370,at)&&state.FlowerCount<32&&state.FlowerDay<state.Day)
            state=state with {FlowerProper=Math.Min(2,state.FlowerProper+count)};
        if(LocalFestivalCalendar.Active(2637,at))
        {
            var book=state.Panda.Day<state.Day?new LocalPandaBook(state.Day):state.Panda;
            state=state with {Panda=book with {Proper=Math.Min(5,book.Proper+count)}};
        }
        return state;
    }

    public static LocalFestivalClaim MatchPanda(LocalFestivalAttendanceState state,LocalPandaMove move,Guid owner,ushort actor)
    {
        var p=state.Panda;
        if(p.Day<state.Day&&(move.Action is 1 or 4||p.Round is null))p=new(state.Day);
        var round=p.Round;
        if(round!=null&&(round.Owner!=owner||round.Actor!=actor))
        {
            if(move.Action!=4)throw new InvalidDataException("Panda round belongs to another login");
            p=p with {Round=null};
            round=null;
        }
        var awards=ImmutableArray.CreateBuilder<LocalFestivalPrize>();
        void Award(LocalPandaRound hand,int pairs)
        {
            if(pairs>0)awards.Add(new($"panda:{hand.Id:N}:coin",490026238,(uint)Math.Min(3,pairs)));
            if(pairs>3)awards.Add(new($"panda:{hand.Id:N}:bamboo",490026239,(uint)(pairs-3)));
        }
        const int reveal=12*440+360;
        switch(move.Action)
        {
            case 1 when !p.Spent&&round==null:
                int[] pool=Enumerable.Range(1,14).ToArray();
                Random.Shared.Shuffle(pool);
                int[] cards=pool.Take(6).SelectMany(f=>new[]{f,f}).ToArray();
                Random.Shared.Shuffle(cards);
                int special=pool[Random.Shared.Next(6)],effect=Random.Shared.Next(1,6);
                p=p with {Spent=true,Score=0,Round=new(owner,actor,Guid.NewGuid(),[..cards],[..cards.Select(f=>f==special?effect:0)])};
                break;
            case 2 when round!=null&&move.Elapsed>=reveal&&move.Elapsed<reveal+30000+round.Extra:
                int a=move.PosA,b=move.PosB;
                if((uint)a>=12||(uint)b>=12||a==b||move.FaceA!=move.FaceB||round.Faces[a]!=move.FaceA||round.Faces[b]!=move.FaceB)
                    throw new InvalidDataException("Panda cards do not match");
                int both=(1<<a)|(1<<b);
                if((round.Seen&both)!=0)throw new InvalidDataException("Panda pair already matched");
                int seen=round.Seen|both;
                p=p with {Score=p.Score+1,Round=round with {Seen=seen,Extra=round.Extra+(round.Abilities[b]==3&&seen!=4095?5000:0)}};
                if(p.Score==6)Award(round,p.Score);
                break;
            case 3 when round!=null&&(p.Score==6||move.Elapsed>=reveal+30000+round.Extra):
                if(p.Score<6)Award(round,p.Score);
                p=p with {Round=null,Score=p.Score};
                break;
            case 4 when p.Spent&&!p.Reset&&p.Proper>=5&&round==null:
                p=p with {Spent=false,Reset=true,Score=0};
                break;
            case 5 when round!=null:
                p=p with {Round=null,Score=p.Score==6?6:0};
                break;
            default:throw new InvalidDataException("Panda round is not available");
        }
        if(p.Day<state.Day&&p.Round==null)p=new(state.Day,Score:p.Score);
        return new(state,state with {Panda=p},awards.ToImmutable());
    }
}
