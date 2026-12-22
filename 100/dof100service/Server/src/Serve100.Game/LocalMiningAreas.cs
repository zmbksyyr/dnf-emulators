using System.Buffers.Binary;

namespace Serve100.Game;

public sealed partial class LocalMiningState
{
    // event/universal/aiolitemining.evt [area], [unit], [buff].
    private static readonly int[] AreaCost=[0,4000,15000,37000,72000,122000,191000,282000,397000,540000];
    private static readonly uint[] SpecialCount=[1,2,2,3,3,1,2,2,3,3];
    private static readonly int[] UnitRate=[10,12,14,17,20,24,30,35,42];
    private static readonly (int Duration,int Percent,int Cost)[] Buffs=[(600,5,25),(1800,10,500),(3600,20,5000)];
    private const int SpecialInterval=1080,SpecialLimit=5;

    public int UnlockedAreas {get;set;}=1;
    // Keep the original Stored value for existing saves. Areas 1..9 have
    // independent warehouses and their own factory capacity.
    public double[] OtherStored {get;set;}=new double[9];
    public int[][] BuffEnds {get;set;}=Enumerable.Range(0,10).Select(_=>new int[3]).ToArray();
    public byte[] SpecialClaimed {get;set;}=new byte[10];
    public byte[] SpecialReady {get;set;}=new byte[10];
    public int[] SpecialDue {get;set;}=new int[10];

    internal double StoredAt(int index)=>index==0?Stored:OtherStored[index-1];
    private void SetStored(int index,double amount)
    {
        if(index==0)Stored=amount;
        else OtherStored[index-1]=amount;
    }
    private void RequireArea(int index)
    {
        if(index<0||index>=UnlockedAreas||index>=10)throw new InvalidDataException("矿区尚未解锁");
    }
    public void SettleAreas(long seconds,bool newDay)
    {
        if(UnlockedAreas is <1 or >10)throw new InvalidDataException("矿区数量异常");
        long from=LastSettled==0?seconds:Math.Min(LastSettled,seconds);
        // The day begins at 06:00 UTC+8. Overnight production keeps running,
        // but special drops from earlier days do not consume today's quota.
        long dayStart=(seconds+7200)/86400*86400-7200;
        for(int area=0;area<UnlockedAreas;area++)
        {
            int level=FactoryLevels[area];
            if(level<0||level>2*(area+1))throw new InvalidDataException("矿区工厂等级异常");
            int rate=0;
            for(int robot=0;robot<LocalMiningUpgrades.Units(level);robot++)
            {
                int rank=UnitLevels[area][robot];
                if(rank>=UnitRate.Length)throw new InvalidDataException("采矿机器人等级异常");
                rate+=UnitRate[rank];
            }
            double effectiveSeconds=seconds-from;
            for(int slot=0;slot<Buffs.Length;slot++)
            {
                int end=BuffEnds[area][slot];
                if(end>from)effectiveSeconds+=(Math.Min(seconds,end)-from)*Buffs[slot].Percent/100d;
                if(end<=seconds)BuffEnds[area][slot]=0;
            }
            SetStored(area,Math.Min(LocalMiningUpgrades.Capacity(level),StoredAt(area)+effectiveSeconds*rate/100d));
            if(newDay)
            {
                SpecialClaimed[area]=SpecialReady[area]=0;
                SpecialDue[area]=0;
            }
            int remaining=SpecialLimit-SpecialClaimed[area]-SpecialReady[area];
            if(remaining<=0){SpecialDue[area]=0;continue;}
            long due=SpecialDue[area];
            if(due==0)due=Math.Max(from,dayStart)+SpecialInterval;
            if(due<=seconds)
            {
                int produced=(int)Math.Min(remaining,1+(seconds-due)/SpecialInterval);
                SpecialReady[area]+=(byte)produced;
                remaining-=produced;
                due+=produced*SpecialInterval;
            }
            SpecialDue[area]=remaining>0?checked((int)due):0;
        }
    }
    public int CollectOre(int index)
    {
        RequireArea(index);
        double stored=StoredAt(index);
        int amount=(int)stored;
        if(amount<1)throw new InvalidDataException("矿区暂时没有可领取的矿石");
        SetStored(index,stored-amount);
        return amount;
    }
    public void UnlockArea(int index)
    {
        if(index!=UnlockedAreas||index>=AreaCost.Length||index<1)
            throw new InvalidDataException("请按顺序解锁下一个矿区");
        int cost=AreaCost[index];
        if(TotalOre<cost)throw new InvalidDataException("矿石不足，无法解锁矿区");
        SpecialDue[index]=checked((int)(LastSettled+SpecialInterval));
        TotalOre-=cost;
        UnlockedAreas++;
    }
    public void BuyBuff(int index,int buffId)
    {
        RequireArea(index);
        if(buffId<1||buffId>Buffs.Length)throw new InvalidDataException("未知采矿增益");
        var buff=Buffs[buffId-1];
        if(BuffEnds[index][buffId-1]>LastSettled)throw new InvalidDataException("该矿区增益仍在生效");
        if(TotalOre<buff.Cost)throw new InvalidDataException("矿石不足，无法购买增益");
        BuffEnds[index][buffId-1]=checked((int)(LastSettled+buff.Duration));
        TotalOre-=buff.Cost;
    }
    public (uint Template,uint Count) ClaimSpecial(int index)
    {
        RequireArea(index);
        if(SpecialReady[index]==0||SpecialClaimed[index]>=SpecialLimit)
            throw new InvalidDataException("矿区暂时没有可领取的特产");
        SpecialReady[index]--;
        SpecialClaimed[index]++;
        return (index<5?490023731u:490023732u,SpecialCount[index]);
    }
    /// <summary>动作 10：一次收取所有矿区的晶炭和特产。</summary>
    private (uint Template,uint Count)[] CollectAll()
    {
        int ore=0,specials=0;
        var rewards=new List<(uint Template,uint Count)>();
        for(int area=0;area<UnlockedAreas;area++)
        {
            if(StoredAt(area)>=1)ore=checked(ore+CollectOre(area));
            for(;SpecialReady[area]>0&&SpecialClaimed[area]<SpecialLimit;specials++)rewards.Add(ClaimSpecial(area));
        }
        if(ore==0&&specials==0)throw new InvalidDataException("矿区暂时没有可领取的晶炭或特产");
        TotalOre=checked(TotalOre+ore);
        if(ore>0)Progress[2]=Math.Min(Targets[2],Progress[2]+1);
        Progress[3]=Math.Min(Targets[3],Progress[3]+specials);
        return rewards.GroupBy(row=>row.Template).Select(g=>(g.Key,(uint)g.Sum(row=>row.Count))).ToArray();
    }
    public byte[] TimerRows()
    {
        var result=new byte[60];
        for(int i=0;i<UnlockedAreas;i++)
        {
            result[6*i]=SpecialClaimed[i];
            result[6*i+1]=SpecialReady[i];
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(6*i+2),SpecialDue[i]);
        }
        return result;
    }
}
