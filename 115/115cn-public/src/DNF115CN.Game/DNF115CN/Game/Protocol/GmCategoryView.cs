using System.Collections.Generic;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record GmCategoryView(IReadOnlyList<ItemIndexCategory> Categories, IReadOnlyList<GmRarityOption> Rarities, IReadOnlyList<ItemIndexJob> Jobs, int Total, int ResolvedNames);
