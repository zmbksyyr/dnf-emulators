namespace DNF115CN.Game.Protocol;

public sealed class Cn115DazzlementOptions
{
	public int DisconnectSeconds { get; set; } = 300;

	public byte ReservedState { get; set; }

	public uint ReservedValue { get; set; }
}
