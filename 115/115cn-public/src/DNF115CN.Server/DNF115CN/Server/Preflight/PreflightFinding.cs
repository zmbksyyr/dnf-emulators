namespace DNF115CN.Server.Preflight;

public sealed record PreflightFinding(PreflightSeverity Severity, string Item, string Message);
