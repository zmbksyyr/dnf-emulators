using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalDungeonClearExperienceCatalog
{
    LocalDungeonClearExperienceRate ClearExperience { get; }
}
public sealed record LocalDungeonClearExperienceRate(string ResourceHash,decimal Multiplier);
public sealed record LocalDungeonClearExperienceProof(string Policy,LocalDungeonClearExperienceRate Rate,ulong Before,ulong After);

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
    public static void Validate(LocalDungeonSettlementReceiptResult result,LocalDungeonState run)
    {
        if(result.ClearExperience is not {} proof)
        {
            if(result.ClearExperienceAward!=0)throw new InvalidDataException("Clear experience lacks a permanent policy proof");
            return; // Legacy zero-award receipts stay zero, including on replay.
        }
        if(run.Definition is not {} definition||!Eligible(definition)||result.OculusReward is not null
            ||proof.Policy!=Policy||proof.After<proof.Before
            ||proof.After-proof.Before!=result.ClearExperienceAward
            ||Award(result.MonsterExperienceTotals,proof.Rate,proof.Before)!=result.ClearExperienceAward)
            throw new InvalidDataException("Frozen clear experience conflicts with its source or restrictions");
    }
}
