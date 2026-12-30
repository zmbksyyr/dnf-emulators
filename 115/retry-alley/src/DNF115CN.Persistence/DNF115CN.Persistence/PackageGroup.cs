using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record PackageGroup(string Source, int GroupIndex, IReadOnlyList<PackageMember> Members);
