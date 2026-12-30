namespace DNF115CN.Server.Configuration;

public sealed class ChannelEntryConfig
{
	public int ChannelNo { get; set; } = 11;

	public string WireName { get; set; } = string.Empty;

	public int MaxUsers { get; set; } = 600;

	public int CurrentUsers { get; set; }

	public int GamePort { get; set; } = 10011;
}
