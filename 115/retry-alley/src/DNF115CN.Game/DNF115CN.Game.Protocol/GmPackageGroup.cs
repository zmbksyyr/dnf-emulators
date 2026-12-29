using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed record GmPackageGroup(string Source, int GroupIndex, string Jobs, int Deliverable, IReadOnlyList<GmPackageMember> Members);
