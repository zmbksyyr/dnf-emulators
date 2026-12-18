using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalAradConquestZone(int Id, ImmutableArray<LocalAradConquestStage> Stages, int MaxPlayDungeon);
