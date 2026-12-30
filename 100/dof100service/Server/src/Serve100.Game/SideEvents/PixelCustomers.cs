// Adapted from DNF100CN-Perfect fe7b0a06 / FreshRoot / Activities03.
namespace Serve100.Game;

public sealed partial class LocalSideEvents
{
    // 来客只在当前连接的原生活动城镇中行走。库存与金币是长期状态，随成交一起保存。
    internal sealed record PixelVisitor03(int Profile,int Number,int Hunger,int Joy,int Money,long Since,
        long LastSale=0,int LastHouse=0)
    {
        private int Elapsed(long now) => (int)Math.Clamp(now-Since,0,100000);
        private bool GoneAfter(int seconds) => Hunger-seconds<=0 || Joy-seconds<=0 || Money<=0;
        private PixelVisitor03 Age(long now,int seconds) =>
            this with {Hunger=Hunger-seconds,Joy=Joy-seconds,Since=Math.Max(Since,now)};

        public PixelVisitor03 Age(long now) => Age(now,Elapsed(now));
        public bool Gone => GoneAfter(0);

        // 留店的来客仍从上次成交时刻计时。只有离店通知需要本轮衰减后的记录。
        public PixelVisitor03? DepartingAt(long now)
        {
            int seconds=Elapsed(now);
            return GoneAfter(seconds) ? Age(now,seconds) : null;
        }
        public void Write(byte[] data,int offset)
        {
            BitConverter.GetBytes(Profile).CopyTo(data,offset);
            BitConverter.GetBytes(Number).CopyTo(data,offset+4);
            BitConverter.GetBytes(Math.Max(Hunger,0)).CopyTo(data,offset+8);
            BitConverter.GetBytes(Math.Max(Joy,0)).CopyTo(data,offset+12);
            BitConverter.GetBytes(Math.Max(Money,0)).CopyTo(data,offset+16);
        }
    }

    internal sealed class PixelMarket03
    {
        public int NextNumber;
        public long NextVisitor;
        public int Maximum;
        public Dictionary<int,PixelVisitor03> Guests { get; }=new();
    }

    private static void WritePixelGuests03(PixelMarket03 market,byte[] data,Village town,long now)
    {
        int level=town.Level(29000);
        var caps=SideEventCatalog.PixelCustomerCaps03;
        market.Maximum=level>=1 && level<=caps.Length ? Math.Min(20,caps[level-1]):0;
        int n=0;
        foreach (var v in market.Guests.Values)
        {
            var current=v.Age(now);
            if (!current.Gone && n<market.Maximum) current.Write(data,0x326c+20*n++);
        }
        BitConverter.GetBytes(n).CopyTo(data,0x3268);
    }

    private static PixelVisitor03 SpawnPixelVisitor03(PixelMarket03 market,long now)
    {
        // create customer info 每种 13 项。采用表中权重及初始数值范围，不接受玩家指定金额。
        var table=SideEventCatalog.PixelVisitors03;
        int total=0;
        for (int i=0;i<table.Length;i+=13) total+=table[i+1];
        int roll=Random.Shared.Next(total), at=0;
        while (at+13<table.Length && (roll-=table[at+1])>=0) at+=13;
        int Range(int start) => Random.Shared.Next(table[at+start],table[at+start+1]+1);
        return new(table[at],checked(++market.NextNumber),Range(5),Range(9),Range(2),now);
    }

    private void SendVisitor03(PixelVisitor03 guest,int action)
    {
        byte[] data=new byte[24];
        BitConverter.GetBytes(action).CopyTo(data,0);
        guest.Write(data,4);
        Emit(1941,data);
    }

    private void TickPixelMarket03(View clock,long now)
    {
        var market=clock.Market;
        if (market.NextVisitor==0 || market.NextVisitor>now) return;
        // 使用原表 10 秒间隔。延迟或重新登录不补客，也没有离线成交。
        market.NextVisitor=now+10;
        foreach (var prior in market.Guests.Values.ToArray())
        {
            if (prior.DepartingAt(now) is not {} guest) continue;
            market.Guests.Remove(guest.Number);
            SendVisitor03(guest,2);
        }
        if (market.Guests.Count>=market.Maximum) return;
        var newcomer=SpawnPixelVisitor03(market,now);
        market.Guests.Add(newcomer.Number,newcomer);
        SendVisitor03(newcomer,1);
    }

    // 有效来访与实际买到商品分开。原窗按第四个整数是否为正选择成交或空手离开的动作。
    private int? SellPixelProduct03(long rev,
        PixelMarket03 market,int number,int building)
    {
        long now=_now.ToUnixTimeSeconds();
        if (!market.Guests.TryGetValue(number,out var saved)) return null;
        var guest=saved.Age(now);
        if (guest.Gone || guest.LastSale>=now && guest.LastHouse==building) return null;
        bool empty=false;
        PixelVisitor03? next=null;
        bool ok=InPixelTown(rev,(town,log,day)=>
        {
            if (market.Guests.GetValueOrDefault(number)!=saved) return null;
            int level=town.Level(building);
            int script=PixelBuildingScript03(building);
            // 来客在能买得起的在售商品中挑选，不把制作队列和药剂当作可售库存。
            var choices=SideEventCatalog.Products.Where(q=>q.House==script && q.Level<=level &&
                town.Bag.GetValueOrDefault(q.Item)>0 &&
                SideEventCatalog.PixelSales03.TryGetValue(q.Item,out var x) && x.Cost<=guest.Money).ToArray();
            if (choices.Length==0)
            {
                empty=level>0 && SideEventCatalog.Products.Any(q=>q.House==script && q.Level<=level);
                return null;
            }
            int item=choices[Random.Shared.Next(choices.Length)].Item;
            var sale=SideEventCatalog.PixelSales03[item];
            if (sale.Cost<=0 || log.PixelCoins>int.MaxValue-sale.Cost) return null;
            var bag=new Dictionary<int,int>(town.Bag);
            if (--bag[item]==0) bag.Remove(item);
            next=guest with {Hunger=guest.Hunger+sale.Hunger,Joy=guest.Joy+sale.Joy,
                Money=guest.Money-sale.Cost,LastSale=now,LastHouse=building};
            return new(town with {Bag=bag},log with {PixelCoins=log.PixelCoins+sale.Cost},[]);
        });
        if (empty) return 0; // 没有可买商品，不扣库存和来客余额，也不计成交和每日进度。
        if (!ok || next==null) return null;
        if (next.Gone) market.Guests.Remove(number);
        else market.Guests[number]=next;
        SendVisitor03(next,next.Gone ? 2:0);
        return guest.Money-next.Money;
    }

}
