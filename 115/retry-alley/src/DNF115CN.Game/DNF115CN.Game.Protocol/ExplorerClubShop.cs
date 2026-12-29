using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed record ExplorerClubShop(byte Index, uint Maximum, uint ExperiencePerPoint, uint PointsPerStep, bool ResetPoints, IReadOnlyDictionary<uint, ExplorerClubOffer> Offers);
