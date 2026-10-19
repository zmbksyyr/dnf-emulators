using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalDungeonCardRewardPlan(string Policy,string ResourceHash,uint Gold);

public interface ILocalDungeonCardRewardCatalog
{
    string Hash { get; }
    LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weightedKills);
}

public sealed record LocalDungeonPaidCardItemReward(LocalItemTemplate Template,LocalItemAttributes Attributes,
    ImmutableArray<byte> Raw119,ImmutableArray<byte> Detail);
public sealed record LocalDungeonPaidCardRewardPlan(string Policy,string ResourceHash,uint Cost,uint Gold,
    ImmutableArray<LocalDungeonPaidCardItemReward> Items,string? UnavailableReason=null);
public interface ILocalDungeonPaidCardRewardCatalog
{
    string Hash { get; }
    LocalDungeonPaidCardRewardPlan Plan(LocalDungeonState run,uint weightedKills);
}
