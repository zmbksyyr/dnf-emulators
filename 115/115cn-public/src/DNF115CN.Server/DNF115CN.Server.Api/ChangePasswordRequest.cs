namespace DNF115CN.Server.Api;

public sealed record ChangePasswordRequest(string Account, string Password, string NewPassword);
