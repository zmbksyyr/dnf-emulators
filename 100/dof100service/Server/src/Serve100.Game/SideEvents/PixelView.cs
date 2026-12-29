// Adapted from DNF100CN-Perfect fe7b0a06 / FreshRoot / Activities03.
namespace Serve100.Game;

public sealed partial class LocalSideEvents
{
    // 37.9.13.0 N1940 RVA 00793F40 reads 0x34ec bytes.
    private void PublishPixel03()
    {
        var state=_state;
        var now=_now;
        var clock=_view;
        long wake=0;
        var town=CurrentPixelTrips03(state.Town601,clock);
        var log=state.Pixel.PixelAt(FestivalDay(now),town);
        var data=new byte[0x34ec];
        void Put(int at,int value) => BitConverter.GetBytes(value).CopyTo(data,at);
        void Coord(int at,int value) => BitConverter.GetBytes((short)value).CopyTo(data,at);
        data[0]=1;
        Put(8,log.PixelCoins);
        int count=0;
        foreach (var h in town.Homes.Take(300))
        {
            int p=0x10+12*count++;
            Put(p,h.Id);
            Coord(p+4,h.X);
            Coord(p+6,h.Y);
            data[p+8]=(byte)h.Level;
        }
        Put(0xc,count);
        count=0;
        // 每个职业一个独立的 80 字节记录。解锁条件取 character appearance info。
        foreach (int id in Enumerable.Range(10000,16).Where(town.Unlocked))
        {
            int p=0xe24+80*count++;
            var hero=town.Hero(id,now.ToUnixTimeSeconds());
            Put(p,id);
            Put(p+4,hero.Level);
            Put(p+8,hero.Xp);
            Put(p+12,hero.Energy);
            Put(p+28,hero.Route);
            Put(p+32,hero.Life);
            if (hero.RestUntil>0)
            {
                Put(p+44,hero.RestRoom);
                if (wake==0 || hero.RestUntil<wake) wake=hero.RestUntil;
            }
            for (int i=0;i<4;i++)
            {
                Put(p+48+i*4,hero.Gear[i]);
                Put(p+64+i*4,hero.Points[i]);
            }
        }
        Put(0xe20,count);
        count=0;
        var displayed=town.Bag.Where(x=>x.Value>0).OrderBy(x=>x.Key).Take(1000).ToArray();
        foreach (var pair in displayed)
        {
            int p=0x1328+8*count++;
            Put(p,pair.Key);
            Put(p+4,pair.Value);
        }
        Put(0x1324,count);
        WritePixelGuests03(clock.Market,data,town,now.ToUnixTimeSeconds());
        foreach (var q in SideEventCatalog.PixelBosses)
        {
            bool waiting=town.UnclaimedBossWins.TryGetValue(q.Monster,out int countDue) && countDue>0;
            bool today=(log.PixelBossMask.GetValueOrDefault()&(1<<q.Mission))!=0;
            if (!waiting && !today) continue;
            Put(0x33fc+8*q.Mission,1);
            Put(0x3400+8*q.Mission,waiting ? 0 : 1);
        }
        foreach (var q in SideEventCatalog.SideQuests.Where(q=>q.Event==601))
        {
            int p=(q.Daily?0x343c:0x345c)+8*q.Id;
            Put(p,log.Value(q));
            Put(p+4,((q.Daily?log.DailyClaims:log.OnceClaims)&(1UL<<q.Id))==0?0:1);
        }
        Emit(1940,data);
        clock.PendingPixel=false;
        clock.PixelDisplayedGear=displayed.Where(i=>SideEventCatalog.PixelGear03.ContainsKey(i.Key))
            .Select(i=>(i.Key,i.Value)).ToArray();
        // 以已保存的休息截止时间为准。重新进城只恢复计时，不重新发起休息或计入每日登录。
        clock.PixelWake=wake;
        clock.PixelDay=log.Day;
    }

    // map_main.evt 一行 52 格，40 行。主厅、教堂、告示和两个未开放区各有占地。
    private static bool PixelLand03(House[] homes,int x,int y,int w,int h)
    {
        if (!PixelGround03(x,y,w,h)) return false;
        foreach (var item in homes)
        {
            var spec=PixelStructure03(item.Id);
            var (width,height)=item.Id switch
            {
                29005=>(5,15),29006=>(12,15),_=>(spec?.W??1,spec?.H??1)
            };
            if (x<item.X+width && item.X<x+w && y<item.Y+height && item.Y<y+h) return false;
        }
        return true;
    }

    private bool MovePixel03(long rev,int id,int x,int y) =>
        InPixelTown(rev,(town,log,day)=>
        {
            var spec=PixelStructure03(id);
            if (id>=29000 || spec==null || town.Level(id)==0 ||
                !PixelLand03(town.Homes.Where(h=>h.Id!=id).ToArray(),x,y,spec.W,spec.H)) return null;
            var homes=town.Homes.Select(h=>h.Id==id ? h with {X=x,Y=y}:h).ToArray();
            return new(town with {Homes=homes},log,[]);
        });


}
