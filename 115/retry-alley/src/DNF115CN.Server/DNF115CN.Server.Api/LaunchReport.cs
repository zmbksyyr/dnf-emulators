namespace DNF115CN.Server.Api;

public sealed record LaunchReport(string? Account, string? Token, uint? Pid, string Event, int? ExitCode, string? Detail);
