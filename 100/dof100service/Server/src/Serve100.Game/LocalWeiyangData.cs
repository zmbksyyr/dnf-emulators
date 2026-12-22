using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalWeiyangWeighted(uint Item,int Weight);
public sealed record LocalWeiyangOddRow(byte Id,int Minimum,int Maximum,int Weight);
public sealed record LocalWeiyangOptionGroup(int Weight,ImmutableArray<(byte Id,int Weight)> Options);
public sealed record LocalWeiyangIndependentDrop(int Chance,int Copies,ImmutableArray<LocalWeiyangWeighted> Pool);
public sealed record LocalWeiyangFloor(ImmutableArray<ImmutableArray<LocalWeiyangWeighted>> Common,
    ImmutableArray<ImmutableArray<LocalWeiyangWeighted>> Follower,ImmutableArray<ImmutableArray<LocalWeiyangWeighted>> Villain,
    ImmutableArray<ImmutableArray<LocalWeiyangWeighted>> Boss,ImmutableArray<LocalWeiyangWeighted> Tickets,
    ImmutableArray<LocalWeiyangOddRow> Real,ImmutableArray<LocalWeiyangOddRow> Red,ImmutableArray<LocalWeiyangOddRow> Green,
    ImmutableArray<LocalWeiyangOddRow> Blue,ImmutableArray<LocalWeiyangOptionGroup> Compass);

/// <summary>droptable/optiondata/independent_drop 里未央用到的全部行，按阶存放。</summary>
public sealed record LocalWeiyangData(string Hash,ImmutableArray<LocalWeiyangFloor> Floors,
    ImmutableDictionary<uint,ImmutableArray<LocalWeiyangIndependentDrop>> Independent)
{
    public LocalWeiyangFloor Floor(int floor)=>Floors[Math.Clamp(floor,1,LocalWeiyangTicket.Floors)-1];

    internal static int Draw(Random random,IReadOnlyList<int> weights)
    {
        int total=weights.Sum();
        if(total<=0)throw new InvalidDataException("Empty Weiyang option pool");
        int roll=random.Next(total);
        for(int i=0;i<weights.Count;i++)if((roll-=weights[i])<0)return i;
        throw new InvalidDataException("Empty Weiyang option pool");
    }

    /// <summary>按票的阶数抽词条，同一组词条不会出现两次。</summary>
    public ulong CreateCompass(uint template,Random random)
    {
        var ticket=LocalWeiyangTicket.Find(template)??throw new InvalidDataException("Unknown compass");
        var groups=Floor(ticket.Floor).Compass.ToList();
        ulong options=0;
        for(int i=0;i<ticket.OptionCount;i++)
        {
            int at=Draw(random,groups.Select(g=>g.Weight).ToArray());
            options|=(ulong)Pick(random,groups[at])<<(8*i);
            groups.RemoveAt(at);
        }
        return options;
    }
    internal static byte Pick(Random random,LocalWeiyangOptionGroup group)
        =>group.Options[Draw(random,group.Options.Select(o=>o.Weight).ToArray())].Id;

    /// <summary>辟邪玉、玉荣的词条编号和数值，各占 4 字节。</summary>
    public (ulong Options,ulong Values) CreateOdd(uint template,int floor,Random random)
    {
        var mounts=LocalWeiyangOdd.Pools(template);
        if(mounts.IsEmpty)throw new InvalidDataException("Unknown Weiyang odd");
        var rows=Floor(floor);
        ulong options=0,values=0;
        var used=new HashSet<byte>();
        for(int i=0;i<mounts.Length;i++)
        {
            var pool=(mounts[i] switch {'R'=>rows.Red,'G'=>rows.Green,'B'=>rows.Blue,_=>rows.Real}).Where(r=>!used.Contains(r.Id)).ToArray();
            var row=pool[Draw(random,pool.Select(r=>r.Weight).ToArray())];
            used.Add(row.Id);
            int value;
            do value=random.Next(row.Minimum,row.Maximum+1);while(value==0);
            options|=(ulong)row.Id<<(8*i);
            values|=(ulong)unchecked((byte)value)<<(8*i);
        }
        return (options,values);
    }
}

public sealed record LocalWeiyangRoute(ImmutableArray<LocalDungeonDefinition> Mazes,ImmutableArray<int> Weights,
    ImmutableArray<uint> Common,ImmutableArray<uint> Follower,ImmutableHashSet<(byte X,byte Y)> Altars);
