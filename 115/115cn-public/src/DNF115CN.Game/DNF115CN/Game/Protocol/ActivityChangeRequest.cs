namespace DNF115CN.Game.Protocol;

public sealed record ActivityChangeRequest(ActivityChange[] Changes, string? Reason = null);
