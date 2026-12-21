using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

// The death freezes values, not a bag slot or UID. The latter are allocated by C43.
public sealed record LocalWeiyangGround(uint Template,byte First,byte Second,byte Value)
{
    public byte List=>Template==400410182?(byte)47:(byte)48;
    public bool Accepts(ushort slot)=>List==47?slot is >=100 and <200:slot<100;
    public bool Valid=>List==47?First is >=63 and <=75 or 127 or 128&&Second==0&&Value is >=1 and <=10
        :Template is 490015200 or 490015207&&First!=0&&Second!=0&&First!=Second&&Value==0;

    public LocalWeiyangRow Grant(ImmutableArray<LocalWeiyangRow> rows)
    {
        ushort slot=List==47?(ushort)100:(ushort)0;
        while(Accepts(slot)&&rows.Any(r=>r.List==List&&r.Slot==slot))slot++;
        if(!Valid||!Accepts(slot))throw new InvalidDataException("Invalid or full Weiyang inventory");
        var core=new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(core,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),Template);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),List==47?50000u:1u);
        core[128]=First;core[129]=Second;core[132]=Value;
        return new(List,slot,Template,Guid.NewGuid().ToString("N"),core.ToImmutableArray(),"dungeon");
    }
}

public sealed record LocalWeiyangOptionGroup(int Weight,ImmutableArray<(byte Id,int Weight)> Options);
public sealed record LocalWeiyangDropTable(string Hash,int CommonGreen,int BossGreen,int Bamboo,int Moon,
    ImmutableArray<LocalWeiyangOptionGroup> Compass)
{
    private static int Draw(Random random,IEnumerable<int> weights)
    {
        int roll=random.Next(weights.Sum()),index=0;
        foreach(int weight in weights)
        {
            if(roll<weight)return index;
            roll-=weight;index++;
        }
        throw new InvalidDataException("Empty Weiyang option pool");
    }

    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,LocalDungeonRoom room,ushort actor,
        LocalDungeonMonster monster,LocalAssetsSnapshot assets)
    {
        if(run.Gate!=LocalWeiyangRules.Gate||run.PartyMemberCount!=1
            ||run.Definition is not {Id:400000187 or 400000189 or 400000194 or 400000199 or 400000204,
                Difficulty:1,DisableDrops:true,UsesOrdinaryMonsterDrops:false} definition
            ||!assets.Receipts.TryGetValue($"weiyang-entry:{run.RunId:N}",out var paid)
            ||paid.Result!="admitted"||paid.Revision<=0||paid.Revision>assets.Revision)
            throw new InvalidDataException("Missing first-floor Weiyang admission");
        bool boss=room.X==definition.BossX&&room.Y==definition.BossY&&monster is {Type:3,BlocksRoom:true,Dummy:false};
        if(!boss&&(monster.Type!=0||!LocalWeiyangRules.CommonMonsters(definition.Id).Contains(monster.Code)))return [];
        // 本地抽取标尺；按 PVF 原权重保留未接入品种的空位，不把其份额转给已支持的三种。
        // 同一次入场的同一个生成物在事务回滚后重试也得到同一选择。
        var random=new Random(unchecked((int)(run.Seed^(uint)actor*0x9E3779B9u)));
        var items=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        if(random.Next(100000)<(boss?BossGreen:CommonGreen))
        {
            int id=random.Next(15);
            items.Add(new(0){Weiyang=new(400410182,(byte)(id<13?63+id:114+id),0,(byte)random.Next(1,11))});
        }
        if(boss)
        {
            int ticket=random.Next(100000);
            if(ticket<Bamboo+Moon)
            {
                byte Option(LocalWeiyangOptionGroup group)=>group.Options[Draw(random,group.Options.Select(o=>o.Weight))].Id;
                int first=Draw(random,Compass.Select(g=>g.Weight));
                int second=Draw(random,Compass.Select((g,i)=>i==first?0:g.Weight));
                items.Add(new(0){Weiyang=new(ticket<Bamboo?490015200u:490015207u,Option(Compass[first]),Option(Compass[second]),0)});
            }
        }
        return items.ToImmutable();
    }
}
