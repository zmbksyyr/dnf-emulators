using System.Buffers.Binary;

namespace Serve100.Game;

public static class LocalMiningUpgrades
{
    // event/universal/aiolitemining.evt [factory] and [unit]. The resource
    // lists the price for entering each level, including the free initial row.
    private static readonly (int Capacity,int Units,int Cost)[] Factories=
    [
        (2880,4,0),(3600,5,500),(4320,6,1000),(10080,7,5000),(11520,8,5000),
        (19440,9,10000),(21600,10,10000),(31680,11,30000),(34560,12,30000),
        (46800,13,50000),(50400,14,50000),(64800,15,100000),(69120,16,100000),
        (85680,17,150000),(90720,18,150000),(109440,19,200000),(115200,20,200000),
        (136080,21,300000),(142560,22,300000),(165600,23,500000),(172800,24,500000)
    ];
    private static readonly int[] UnitCosts=[0,100,200,300,400,1000,2000,3200,4400];
    public static int Capacity(int level)=>Factories[level].Capacity;
    internal static int Units(int level)=>Factories[level].Units;

    public static bool TryUpgrade(LocalMiningState state,uint kind,int area,int unit)
    {
        if(area<0||area>=state.UnlockedAreas||area>=10)return false;
        int level=state.FactoryLevels[area];
        int maxLevel=(area+1)*2; // [area] factory limits 2, 4, ... 20.
        if(level<0||level>maxLevel)return false;
        if(kind==3)
        {
            if(level==maxLevel)return false;
            int cost=Factories[level+1].Cost;
            if(state.TotalOre<cost)return false;
            state.TotalOre-=cost;
            state.FactoryLevels[area]=level+1;
            return true;
        }
        if(kind!=4||unit<0||unit>=Factories[level].Units)return false;
        var robots=state.UnitLevels[area];
        int next=robots[unit]+1;
        if(next>=UnitCosts.Length||state.TotalOre<UnitCosts[next])return false;
        state.TotalOre-=UnitCosts[next];
        robots[unit]=(byte)next;
        return true;
    }

    public static void Project(LocalMiningState state,byte[] body)
    {
        // N1981 has ten contiguous areas. N1982 carries one of the same rows.
        var timers=state.TimerRows();
        for(int i=0;i<10;i++)
        {
            var area=body.AsSpan(16+72*i,72);
            area.Clear();
            area[1]=(byte)i;
            if(i>=state.UnlockedAreas)continue;
            area[0]=1;
            area[2]=checked((byte)state.FactoryLevels[i]);
            BinaryPrimitives.WriteSingleLittleEndian(area[3..],(float)state.StoredAt(i));
            timers.AsSpan(6*i,6).CopyTo(area[7..]);
            state.UnitLevels[i].AsSpan(0,35).CopyTo(area[13..]);
            for(int slot=0;slot<3;slot++)
            {
                int expiry=state.BuffEnds[i][slot];
                if(expiry<=state.LastSettled)continue;
                BinaryPrimitives.WriteInt32LittleEndian(area[(48+8*slot)..],slot+1);
                BinaryPrimitives.WriteInt32LittleEndian(area[(52+8*slot)..],expiry);
            }
        }
    }
}
