using DNF115CN.Game.Protocol;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Server.Configuration;

public sealed class GameConfig
{
	public Cn115BootstrapOptions Bootstrap { get; set; } = new Cn115BootstrapOptions();

	public Cn110ActivityReliefConfigR1700 ActivityRelief { get; set; } = new Cn110ActivityReliefConfigR1700();

	public MichaelaHardRulesOptions MichaelaHardRules { get; set; } = new MichaelaHardRulesOptions();

	public RaidSquadFriendlyOptions RaidSquadFriendly { get; set; } = new RaidSquadFriendlyOptions();

	public ulong Cn115PlatformAckValue { get; set; } = 1uL;

	public uint Cn115Field5 { get; set; } = 46241u;

	public uint Cn115UdpPort1 { get; set; } = 2311u;

	public uint Cn115UdpPort2 { get; set; } = 2312u;

	public FirstPacketMode FirstPacket { get; set; }

	public string FirstPacketHexFile { get; set; } = string.Empty;

	public string KeyBlobPath { get; set; } = "us110_channelinfo_key_blob.bin";

	public int WriteGapMs { get; set; } = 0;

	public int IdleTimeoutSeconds { get; set; } = 120;
}
