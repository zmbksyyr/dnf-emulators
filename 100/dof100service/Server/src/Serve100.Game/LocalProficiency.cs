using System.Collections.Immutable;

namespace Serve100.Game;

// The native save has a single lifetime counter. Its high-water mark feeds the
// account and the overflow feeds the capsule. Neither is a character XP bar.
public readonly record struct LocalExperienceBalance(ulong Character,ulong Proficiency)
{
    public const ulong Level100Threshold=5_317_313_722UL;

    public static LocalExperienceBalance From(byte level,ulong total)
    {
        if(level!=LocalProgressionRules.MaximumLevel||total<=Level100Threshold)return new(total,0);
        return new(Level100Threshold,total-Level100Threshold);
    }
}

public readonly record struct LocalProficiency(uint Level,ulong Experience);
public interface ILocalProficiencyCatalog
{
    LocalProficiency Project(ulong experience);
}

// Each row is the cost of advancing from the preceding level, starting at 0.
public sealed class LocalProficiencyTable : ILocalProficiencyCatalog
{
    private readonly ImmutableArray<ulong> _ends;
    public LocalProficiencyTable(ImmutableArray<ulong> costs)
    {
        if(costs.IsDefaultOrEmpty||costs.Length>4096)throw new InvalidDataException("Invalid proficiency level count");
        var ends=ImmutableArray.CreateBuilder<ulong>(costs.Length);
        ulong total=0;
        foreach(ulong cost in costs)
        {
            if(cost==0||cost>ulong.MaxValue-total)throw new InvalidDataException("Invalid proficiency experience threshold");
            ends.Add(total+=cost);
        }
        _ends=ends.MoveToImmutable();
    }
    public LocalProficiency Project(ulong experience)
    {
        int index=_ends.BinarySearch(experience);
        int level=index<0?~index:index+1;
        return new((uint)level,level==_ends.Length?0:experience-(level==0?0:_ends[level-1]));
    }
}
