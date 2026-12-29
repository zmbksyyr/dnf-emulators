namespace Serve100.Game;

// 普通单人实扣门票后才创建。两座魔塔共用援军队列，时限相对开战，和心跳次数无关。
public sealed record LocalPreyTowers(ushort Owner)
{
    public int West {get;init;}=180;
    public int East {get;init;}=180;
    public int Pending {get;init;}
    public int Encounters {get;init;}
    public int Intercepts {get;init;}
    public Guid Visit {get;init;}
    public uint Defence {get;init;}
    public Guid LastIntercept {get;init;}

    internal LocalPreyTowers Advance(int elapsed)
    {
        int Due(int next)=>elapsed<next?0:1+(elapsed-next)/180;
        int west=Due(West),east=Due(East);
        return west+east==0?this:this with {West=West+180*west,East=East+180*east,Pending=Pending+west+east};
    }

    // 只在本次入图事务成功时发布。撤退/断线已占一次遭遇，凭据只能在原副本结算。
    public static LocalRaidState? Enter(LocalRaidState raid,ushort actor,int party,uint id,Guid visit,int elapsed)
    {
        if(raid is not {ValidClassic:true,Classic:{Prey:true,Single:false,Phase:1,Towers:{} towers} field}
            ||party!=1||actor!=towers.Owner||raid.PaidEntry!=field.Ticket||visit==Guid.Empty||visit==raid.LastRun
            ||visit==towers.Visit||id is <4988 or >4990||!field.Cleared.Contains(id)||!field.Available(elapsed).Contains(id))
            return null;
        var due=towers.Advance(elapsed);
        if(due.Pending<=0)return null;
        return raid with {Classic=field with {Towers=due with
            {Pending=due.Pending-1,Encounters=due.Encounters+1,Visit=visit,Defence=id}}};
    }
}
