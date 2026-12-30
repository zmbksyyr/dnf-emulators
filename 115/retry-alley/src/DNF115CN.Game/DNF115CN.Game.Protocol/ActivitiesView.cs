using System;

namespace DNF115CN.Game.Protocol;

public sealed record ActivitiesView(Guid Revision, long ServerTime, string? Fingerprint, bool CatalogReady, uint PermanentEndsAt, ushort[] FixedDefaults, ushort[] ActiveIds, ActivityView[] Activities);
