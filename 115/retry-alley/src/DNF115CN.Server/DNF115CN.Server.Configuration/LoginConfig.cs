using DNF115CN.Game.Accounts;

namespace DNF115CN.Server.Configuration;

public sealed class LoginConfig
{
	public bool AutoRegister { get; set; } = true;

	public TokenMode TokenMode { get; set; }

	public string FixedToken { get; set; } = System.Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

	public int SessionTtlMinutes { get; set; } = 60;

	public int LogicalSessionIdleMinutes { get; set; } = 10;
}
