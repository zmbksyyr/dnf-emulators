using DNF115CN.Game.Accounts;

namespace DNF115CN.Server.Configuration;

public sealed class LoginConfig
{
	public bool AutoRegister { get; set; } = true;

	public TokenMode TokenMode { get; set; }

	public string FixedToken { get; set; } = "de509f65e9ccaae621cb7278fc2b8e6c";

	public int SessionTtlMinutes { get; set; } = 60;

	public int LoginTicketTtlSeconds { get; set; } = 120;

	public bool AllowLegacyJwt { get; set; }

	public int LogicalSessionIdleMinutes { get; set; } = 10;
}
