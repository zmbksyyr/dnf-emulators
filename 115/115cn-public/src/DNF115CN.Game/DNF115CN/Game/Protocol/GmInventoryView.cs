using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed record GmInventoryView(long AccountId, long CharacterId, long Gold, int Expansion, IReadOnlyList<GmInventoryRow> Rows, IReadOnlyList<GmSharedMaterial> Shared);
