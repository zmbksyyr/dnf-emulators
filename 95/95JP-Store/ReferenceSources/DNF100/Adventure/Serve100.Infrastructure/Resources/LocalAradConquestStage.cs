using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalAradConquestStage(int DungeonId, int DurationSeconds, int SceneType, ImmutableArray<int> Fields);
