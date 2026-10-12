namespace Serve100.Game;

public sealed record LocalDungeonCardRewardPlan(string Policy,string ResourceHash,uint Gold);

public interface ILocalDungeonCardRewardCatalog
{
    string Hash { get; }
    LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weightedKills);
}
