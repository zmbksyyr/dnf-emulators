using System;

namespace DNF115CN.Persistence;

public sealed record ActivityStateGrant(int Event, string Edition, Func<string?, string?> Update);
