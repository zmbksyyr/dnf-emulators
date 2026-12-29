using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed record ExplorerCollectionGroup(uint Id, IReadOnlyList<uint> Items, int Required, IReadOnlyList<ExplorerCollectionReward> Rewards, bool NoConversion, bool CompressedDisplay);
