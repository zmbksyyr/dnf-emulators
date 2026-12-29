namespace DNF115CN.Game.Protocol;

public sealed class Cn115PartyWireOptions
{
	public string InfoHex { get; set; } = new string('0', 108);

	public string MemberHex { get; set; } = new string('0', 62);

	public string TailHex { get; set; } = new string('0', 42);

	public ushort FailureCode { get; set; } = 19;

	public string InvitationProfileHex { get; set; } = new string('0', 42);

	public byte InvitationScene { get; set; } = 2;

	public int InvitationSeconds { get; set; } = 30;

	public bool PeerRelayEnabled { get; set; }

	public int PeerRelayFirstPort { get; set; } = 7300;

	public int PeerRelayPortCount { get; set; } = 64;
}
