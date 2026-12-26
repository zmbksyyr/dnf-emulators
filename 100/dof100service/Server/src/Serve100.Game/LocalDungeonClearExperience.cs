using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalDungeonClearExperienceCatalog
{
    LocalDungeonClearExperienceRate ClearExperience { get; }
    int EventMultiplier=>1;
    LocalDungeonRankExperienceRate? RankExperience=>null;
}
public sealed record LocalDungeonClearExperienceRate(string ResourceHash,decimal Multiplier);
public sealed record LocalClearGrowthProof(uint Item,int EventMultiplier)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalClearGrowthBonus? Bonus {get;init;}
}
public sealed record LocalDungeonClearExperienceProof(string Policy,LocalDungeonClearExperienceRate Rate,ulong Before,ulong After)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonRankExperienceRate? Rank {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint JoannItem {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalClearGrowthProof? Growth {get;init;}
}
public sealed record LocalDungeonRankExperienceRate(string ResourceHash,ImmutableArray<byte> Grades,ImmutableArray<decimal> Rates);

public sealed record LocalDungeonProficiencyKills(ImmutableArray<ulong> Totals,ImmutableDictionary<uint,ulong> Named)
{
    public static LocalDungeonProficiencyKills Empty {get;}=new([0,0,0,0],ImmutableDictionary<uint,ulong>.Empty);
    public LocalDungeonProficiencyKills Add(int kind,ulong amount,uint? code)=>new(
        Totals.SetItem(kind,checked(Totals[kind]+amount)),
        code is {} id?Named.SetItem(id,checked(Named.GetValueOrDefault(id)+amount)):Named);
}

public readonly record struct LocalDungeonCharacterAwards(ImmutableArray<uint> Kills,uint Clear,uint Rank,
    ImmutableArray<LocalDungeonNamedExperience>? Named)
{
    // N35 displays ordinary XP only. Never change the persisted death or settlement receipts:
    // their totals drive proficiency, adventure EXP, capsule accrual and replay validation.
    public static LocalDungeonCharacterAwards From(LocalDungeonState run,LocalDungeonSettlementReceiptResult reward,byte level)
    {
        if(level<LocalProgressionRules.MaximumLevel)return new(reward.MonsterExperienceTotals,reward.ClearExperienceAward,
            reward.RankExperienceAward,reward.NamedExperience);
        if(run.RewardLevel==LocalProgressionRules.MaximumLevel)return new([0,0,0,0],0,0,null);
        var kills=reward.MonsterExperienceTotals;
        var named=reward.NamedExperience;
        if(run.ProficiencyKills is {} excess)
        {
            static uint Subtract(uint amount,ulong overflow)=>overflow>=amount?0:amount-(uint)overflow;
            kills=kills.Select((amount,kind)=>Subtract(amount,excess.Totals[kind])).ToImmutableArray();
            named=named?.Select(row=>row with {Experience=Subtract(row.Experience,excess.Named.GetValueOrDefault(row.Code))})
                .Where(row=>row.Experience!=0).ToImmutableArray();
        }
        uint clear=reward.ClearExperienceAward,rank=reward.RankExperienceAward;
        if(reward.ClearExperience is {} proof)
        {
            ulong room=LocalExperienceBalance.Level100Threshold-Math.Min(LocalExperienceBalance.Level100Threshold,proof.Before);
            clear=(uint)Math.Min(room,clear);
            rank=(uint)Math.Min(room-clear,rank);
        }
        return new(kills,clear,rank,named);
    }
}

public static class LocalDungeonClearExperienceRules
{
    // Explicit local policy: committed kill EXP is the base. Its level, dungeon
    // and event multipliers have already been applied; never apply them twice.
    public const string Policy="CommittedMonsterTotalClear/v1";
    public static bool Eligible(LocalDungeonDefinition definition)=>!definition.DisableExperience
        &&!definition.DisableClearReward&&definition.UsesOrdinaryRewards;
    public static uint Award(ImmutableArray<uint> totals,LocalDungeonClearExperienceRate rate,ulong before)
    {
        if(totals.IsDefault||totals.Length!=4||rate is null||rate.ResourceHash is not {Length:64}
            ||rate.ResourceHash.Any(c=>!Uri.IsHexDigit(c))||rate.Multiplier<0||rate.Multiplier>1000)
            throw new InvalidDataException("Invalid clear experience source");
        decimal sum=totals.Aggregate(0m,(n,value)=>n+value);
        uint amount=(uint)Math.Min(uint.MaxValue,decimal.Truncate(sum*rate.Multiplier));
        return (uint)Math.Min(amount,ulong.MaxValue-before);
    }
    public static void ValidateRank(LocalDungeonRankExperienceRate rate)
    {
        if(rate.ResourceHash is not {Length:64}||rate.ResourceHash.Any(c=>!Uri.IsHexDigit(c))
            ||rate.Grades.IsDefault||rate.Grades.Length!=8||rate.Rates.IsDefault||rate.Rates.Length!=5
            ||rate.Grades.Any(n=>n>100)||rate.Grades.Zip(rate.Grades.Skip(1)).Any(p=>p.First<=p.Second)
            ||rate.Rates.Any(n=>n<0||n>1000))throw new InvalidDataException("Invalid rank experience resources");
    }
    public static uint RankAward(uint basis,byte score,LocalDungeonRankExperienceRate rate,ulong before)
    {
        ValidateRank(rate);if(score>100)throw new InvalidDataException("Rank percentage exceeds100");
        if(basis>ulong.MaxValue-before)throw new InvalidDataException("Clear basis exceeds remaining experience space");
        int index=-1;for(int i=0;i<5;i++)if(score>=rate.Grades[i]){index=4-i;break;}
        if(index<0)return 0;
        uint award=(uint)Math.Min(uint.MaxValue-basis,decimal.Truncate(basis*rate.Rates[index]));
        return (uint)Math.Min(award,ulong.MaxValue-before-basis);
    }
    // The potion doubles the clear component, never the independent rank
    // component or monster EXP. Do not spend a charge at an experience cap.
    public static uint WithJoann(uint basis,uint rank,ulong before)
    {
        ulong room=Math.Min((ulong)uint.MaxValue,ulong.MaxValue-before);
        if(room<(ulong)basis+rank)throw new InvalidDataException("Clear and rank award exceed available experience");
        return (uint)Math.Min(room-rank,2UL*basis);
    }
    // Monster totals already include the event. Non-stacking variants keep the higher
    // multiplier. Only old pass-potion saves and receipts lack a frozen bonus.
    public static uint WithGrowth(uint basis,uint rank,ulong before,LocalClearGrowthProof growth)
    {
        if(growth.EventMultiplier is <1 or >100)throw new InvalidDataException("Invalid clear EXP event rate");
        var bonus=growth.Bonus??(growth.Item switch
        {
            490709711=>new LocalClearGrowthBonus(100,true),
            490709717=>new LocalClearGrowthBonus(200,false),
            _=>throw new InvalidDataException("Unknown clear EXP potion")
        });
        if(bonus.Percent==0)throw new InvalidDataException("Invalid clear EXP bonus");
        ulong divisor=bonus.StackWithEvent?100UL:100UL*(uint)growth.EventMultiplier;
        ulong boosted=Math.Max(basis,(ulong)((UInt128)basis*(100UL+bonus.Percent)/divisor));
        ulong room=Math.Min((ulong)uint.MaxValue,ulong.MaxValue-before);
        if(room<(ulong)basis+rank)throw new InvalidDataException("Clear and rank award exceed available experience");
        return (uint)Math.Min(room-rank,boosted);
    }
    public static void Validate(LocalDungeonSettlementReceiptResult result,LocalDungeonState run)
    {
        if(result.ClearExperience is not {} proof)
        {
            if(result.ClearExperienceAward!=0||result.RankExperienceAward!=0)throw new InvalidDataException("Clear experience lacks a permanent policy proof");
            return; // Legacy zero-award receipts stay zero, including on replay.
        }
        if(run.Definition is not {} definition||!Eligible(definition)||result.OculusReward is not null
            ||proof.Policy!=Policy||proof.After<proof.Before
            ||proof.After-proof.Before!=(ulong)result.ClearExperienceAward+result.RankExperienceAward)
            throw new InvalidDataException("Frozen clear experience conflicts with its source or restrictions");
        uint basis=Award(result.MonsterExperienceTotals,proof.Rate,proof.Before);
        uint rank=proof.Rank is {} rate?RankAward(basis,result.RankPoint,rate,proof.Before):0;
        if(proof.Growth is {} growth)
        {
            if(proof.JoannItem!=0)throw new InvalidDataException("Conflicting clear EXP potions");
            basis=WithGrowth(basis,rank,proof.Before,growth);
        }
        if(proof.JoannItem!=0)
        {
            if(!LocalLostLandEffects.Experience(proof.JoannItem)||!LocalLostLandShop.WithinLevel(proof.JoannItem,definition.BasisLevel)
                ||result.ClearExperienceAward<=basis)throw new InvalidDataException("Clear lacks a matching Joann potion bonus");
            basis=WithJoann(basis,rank,proof.Before);
        }
        if(result.ClearExperienceAward!=basis)throw new InvalidDataException("Clear experience differs from the committed source");
        if(rank!=result.RankExperienceAward)throw new InvalidDataException("Rank experience differs from its frozen resources and score");
    }
}
