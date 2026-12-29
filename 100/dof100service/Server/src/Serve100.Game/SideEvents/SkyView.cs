// Adapted from DNF100CN-Perfect fe7b0a06 / FreshRoot / Activities03.
namespace Serve100.Game;

public sealed partial class LocalSideEvents
{
    // N2072 对应原生 68 字节航行数据、140 字节船坞、1024 字节货舱、
    // 64 条 15 字节任务和地图记录。船的长期编号不直接用作船坞数组下标。
    private static byte[] SkyPacket03(Fleet f,SideLog log,int market)
    {
        byte[] data=new byte[0x2139];
        void Put(int p,int n)=> BitConverter.GetBytes(n).CopyTo(data,p);
        void Point(int p,int map,int cell)
        {
            var m=SideEventCatalog.AirRegions[map-1];
            // 和原窗过图动作一样，海域及图内单元均先横后纵。只在收发时转换，存档继续用原海图号。
            Put(p,m.Column); Put(p+4,m.Row);
            Put(p+8,cell%35); Put(p+12,cell/35);
        }
        Put(0,market);
        Put(4,f.Destination>0?2:f.Port>0?1:0);
        Put(8,f.Home);
        Put(12,f.Destination>0?f.Destination:f.Home);
        Point(0x10,f.Map,f.Cell);
        BitConverter.GetBytes(f.ArriveAt).CopyTo(data,0x20);
        Put(0x28,f.Formations);
        Put(0x2c,f.Silver);
        Put(0x30,f.Capacity);
        Put(0x38,f.Endurance);
        Put(0x3c,f.Power);
        Put(0x40,f.Hold);
        for (int n=0;n<5;n++)
            Put(0x44+4*n,n<f.Using.Length?Array.FindIndex(f.Ships,ship=>ship.Number==f.Using[n]):-1);
        for (int n=0;n<10;n++)
        {
            int off=0x58+12*n;
            if (n>=f.Ships.Length) {Put(off,-1);continue;}
            var ship=f.Ships[n];
            Put(off,ship.Model);
            Put(off+4,ship.Level-1);
            data[off+8]=(byte)(f.Using.Contains(ship.Number)?1:0);
        }
        int index=0;
        foreach (int item in f.HoldItems) Put(0xd0+4*index++,item);
        index=0;
        foreach (var rule in SideEventCatalog.SideQuests.Where(r=>r.Event==2557))
        {
            int off=0x4d0+15*index++,count=log.Value(rule);
            Put(off,rule.Id);
            Put(off+4,count);
            data[off+13]=(byte)(count>=rule.Goal?1:0);
            if (rule.City>0 ? log.Cities.Contains(rule.City) :
                ((rule.Daily?log.DailyClaims:log.OnceClaims)&(1UL<<rule.Id))!=0) data[off+14]=1;
        }
        index=0;
        foreach (var port in SideEventCatalog.Ports)
        {
            int off=0x890+index++*6;
            Put(off,port.Id);
            if (f.Visited.Contains(port.Id)) data[off+4]=1;
            if (log.Cities.Contains(port.Id)) data[off+5]=1;
        }
        index=0;
        foreach (int key in f.Collected.Take(300))
        {
            int map=key/1000,cell=key%1000,off=0x8c0+20*index++;
            Point(off,map,cell);
            Put(off+16,SideEventCatalog.AirObject(map,cell));
        }
        index=0;
        foreach (int sight in log.FoundSights.Take(8)) Put(0x2030+4*index++,sight);
        index=0;
        foreach (int key in f.BoxSites.Take(10))
        {
            int off=0x2050+17*index++;
            Point(off,key/1000,key%1000);
            if (f.DailyBoxes.Contains(key)) data[off+16]=1;
        }
        index=0;
        foreach (int key in f.TreasureSites.Take(3))
        {
            int off=0x20fa+21*index++;
            int item=SideEventCatalog.AirObject(key/1000,key%1000);
            Point(off,key/1000,key%1000);
            if (f.Treasures.Contains(item)) data[off+16]=1;
            Put(off+17,item);
        }
        return data;
    }

    // 原生回调先读活动号、动作号和结果码。成功码为零，不得把商品号或坐标原样当成结果码。
    // 只在同一笔船队变更提交成功后发出它算出的回执。失败不显示尚未入账的数值。
    private sealed class AirReply03(int action)
    {
        public int Action=action;
        public int[] Values=[];
        public string? Trade;
        public string Unavailable="交易未完成。请核对货舱和当前港口后重试。";
        public byte[] Payload(bool committed)
        {
            int[] fields=committed ? [2557,Action,0,..Values] : [2557,Action,0];
            var data=new byte[fields.Length*4];
            Buffer.BlockCopy(fields,0,data,0,data.Length);
            return data;
        }
    }


    // 首次进入、换角、开新的一天和客户端需要重新同步时发全表。
    // 其他操作中的通知共用同一个 68 字节船队头，不能从多个交易中拼接余额、任务或物品。
    private void SendSkyChanges03(View clock,
        byte[] current,bool full)
    {
        const int head=0x44,ships=0x44,cargo=0xd0,tasks=0x4d0,world=0x890;
        var prior=clock.SkyView;
        if (full || prior==null || prior.Length!=current.Length ||
            BitConverter.ToInt32(prior,0)!=BitConverter.ToInt32(current,0) ||
            // 切换靠港、手动出航和自动航行状态时重建场景。仅刷余额不会移出海面。
            BitConverter.ToInt32(prior,4)!=BitConverter.ToInt32(current,4))
        {
            Emit(2072,current);
            clock.SkyView=current;
            return;
        }
        bool Changed(int begin,int end) =>
            !current.AsSpan(begin,end-begin).SequenceEqual(prior.AsSpan(begin,end-begin));
        byte[] Part(int begin,int end,bool hold=false)
        {
            var section=new byte[head+end-begin+(hold?tasks-cargo:0)];
            Buffer.BlockCopy(current,0,section,0,head);
            Buffer.BlockCopy(current,begin,section,head,end-begin);
            if (hold) Buffer.BlockCopy(current,cargo,section,head+end-begin,tasks-cargo);
            return section;
        }
        bool dock=Changed(ships,cargo), goods=Changed(cargo,tasks);
        bool mission=Changed(tasks,world), map=Changed(world,current.Length);
        if (dock) Emit(2073,Part(ships,cargo));
        // 地图通知尾部已带货舱。战败失货时只发一份最新货舱。
        if (map)
            Emit(2076,Part(world,current.Length,true));
        else if (goods || !dock && !mission && Changed(0,head))
            Emit(2075,Part(cargo,tasks));
        if (mission) Emit(2074,Part(tasks,world));
        clock.SkyView=current;
    }

}
