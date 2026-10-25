using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalDungeonCardRewardPlan(string Policy,string ResourceHash,uint Gold,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<LocalDungeonPaidCardItemReward> Items=default);

public interface ILocalDungeonCardRewardCatalog
{
    string Hash { get; }
    LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weightedKills);
    LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weightedKills,byte rankPoint)=>Plan(run,weightedKills);
}

public sealed record LocalDungeonPaidCardItemReward(LocalItemTemplate Template,LocalItemAttributes Attributes,
    ImmutableArray<byte> Raw119,ImmutableArray<byte> Detail)
{
    // Null preserves the serialized identity of existing equipment-only receipts.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public uint? StackCount { get; init; }
    [JsonIgnore] public uint Count=>StackCount??1;
}
public sealed record LocalDungeonPaidCardRewardPlan(string Policy,string ResourceHash,uint Cost,uint Gold,
    ImmutableArray<LocalDungeonPaidCardItemReward> Items,string? UnavailableReason=null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Surprise { get; init; }
}
public interface ILocalDungeonPaidCardRewardCatalog
{
    string Hash { get; }
    LocalDungeonPaidCardRewardPlan Plan(LocalDungeonState run,uint weightedKills);
}
